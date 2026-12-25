using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class SportsTeam
{
    public int Id { get; set; }
    public string Code { get; set; }
    public string Name { get; set; }
    public string English { get; set; }
    public override string ToString() { return Name; }
}

internal sealed class SportsOptions
{
    internal bool NbaEnabled=true, FootballEnabled=true;
    internal int NbaTeam=6, FootballTeam=360;

    internal static SportsOptions Load(string settings)
    {
        var options=new SportsOptions();
        try
        {
            if (!File.Exists(settings)) return options;
            foreach(var line in File.ReadLines(settings))
            {
                int id;
                if(line=="NbaEnabled=False")options.NbaEnabled=false;
                if(line=="FootballEnabled=False")options.FootballEnabled=false;
                if(line.StartsWith("NbaTeam=",StringComparison.Ordinal)&&Int32.TryParse(line.Substring(8),out id)&&id>0)options.NbaTeam=id;
                if(line.StartsWith("FootballTeam=",StringComparison.Ordinal)&&Int32.TryParse(line.Substring(13),out id)&&id>0)options.FootballTeam=id;
            }
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        return options;
    }

    internal string SettingsText()
    {
        return (NbaEnabled?"":"NbaEnabled=False\r\n")+(FootballEnabled?"":"FootballEnabled=False\r\n")+
            (NbaTeam==6?"":"NbaTeam="+NbaTeam.ToString(CultureInfo.InvariantCulture)+"\r\n")+
            (FootballTeam==360?"":"FootballTeam="+FootballTeam.ToString(CultureInfo.InvariantCulture)+"\r\n");
    }
}

internal sealed class SportsRosterData
{
    public SportsTeam[] Nba { get; set; }
    public SportsTeam[] Football { get; set; }
}

internal sealed class SportsRoster
{
    private static readonly SportsTeam[] NbaSeed=Seed(false,
        "ATL:1 BOS:2 BKN:17 CHA:30 CHI:4 CLE:5 DAL:6 DEN:7 DET:8 GS:9 HOU:10 IND:11 LAC:12 LAL:13 MEM:29 MIA:14 MIL:15 MIN:16 NO:3 NY:18 OKC:25 ORL:19 PHI:20 PHX:21 POR:22 SAC:23 SA:24 TOR:28 UTAH:26 WSH:27",
        "Atlanta Hawks|Boston Celtics|Brooklyn Nets|Charlotte Hornets|Chicago Bulls|Cleveland Cavaliers|Dallas Mavericks|Denver Nuggets|Detroit Pistons|Golden State Warriors|Houston Rockets|Indiana Pacers|LA Clippers|Los Angeles Lakers|Memphis Grizzlies|Miami Heat|Milwaukee Bucks|Minnesota Timberwolves|New Orleans Pelicans|New York Knicks|Oklahoma City Thunder|Orlando Magic|Philadelphia 76ers|Phoenix Suns|Portland Trail Blazers|Sacramento Kings|San Antonio Spurs|Toronto Raptors|Utah Jazz|Washington Wizards");
    private static readonly SportsTeam[] FootballSeed=Seed(true,
        "ARS:359 AVL:362 BHA:331 BOU:349 BRE:337 CHE:363 COV:388 CRY:384 EVE:368 FUL:370 HUL:306 IPS:373 LEE:357 LIV:364 MAN:360 MNC:382 NEW:361 NFO:393 SUN:366 TOT:367",
        "Arsenal|Aston Villa|Brighton & Hove Albion|AFC Bournemouth|Brentford|Chelsea|Coventry City|Crystal Palace|Everton|Fulham|Hull City|Ipswich Town|Leeds United|Liverpool|Manchester United|Manchester City|Newcastle United|Nottingham Forest|Sunderland|Tottenham Hotspur");
    private readonly string path;
    private SportsRosterData cached;

    internal SportsRoster(string path)
    {
        this.path=path;
        try
        {
            if(File.Exists(path)&&new FileInfo(path).Length<=262144)
            {
                var value=new JavaScriptSerializer().Deserialize<SportsRosterData>(File.ReadAllText(path));
                if(value!=null&&Complete(value.Nba,30)&&Complete(value.Football,20))cached=value;
            }
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(ArgumentException) { }
        catch(InvalidOperationException) { }
    }

    private static SportsTeam[] Seed(bool football,string items,string english)
    {
        var teams=new List<SportsTeam>();
        var names=english.Split('|');
        foreach(var item in items.Split(' '))
        {
            var fields=item.Split(':');
            string name=names[teams.Count];
            teams.Add(new SportsTeam {Code=fields[0],Id=Int32.Parse(fields[1],CultureInfo.InvariantCulture),
                Name=football?PremierLeagueReader.TeamLabel(fields[0],name):NbaTeamNames.Label(fields[0],name),English=name});
        }
        return teams.ToArray();
    }

    private static bool Complete(SportsTeam[] teams,int minimum)
    {
        if(teams==null||teams.Length<minimum||teams.Length>80)return false;
        var ids=new HashSet<int>();
        var codes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var team in teams)
        {
            if(team==null||team.Id<=0||String.IsNullOrWhiteSpace(team.Code)||team.Code.Length>8||
                String.IsNullOrWhiteSpace(team.Name)||!ids.Add(team.Id)||!codes.Add(team.Code))return false;
            foreach(char ch in team.Code)if((ch<'A'||ch>'Z')&&(ch<'0'||ch>'9'))return false;
        }
        return true;
    }

    internal SportsTeam[] Teams(bool football)
    { return cached==null?(football?FootballSeed:NbaSeed):(football?cached.Football:cached.Nba); }

    internal SportsTeam Find(bool football,int id)
    {
        return Array.Find(Teams(football),team=>team.Id==id) ??
            Array.Find(football?FootballSeed:NbaSeed,team=>team.Id==id);
    }

    internal SportsTeam Preferred(bool football,int id)
    { return Find(football,id) ?? Find(football,football?360:6) ?? Teams(football)[0]; }

    internal static SportsRosterData Download()
    {
        var result=new SportsRosterData {
            Nba=EspnLeagueFeed.ParseTeams(EspnLeagueFeed.Download(NbaReader.Source+"teams?limit=100"),false),
            Football=EspnLeagueFeed.ParseTeams(EspnLeagueFeed.Download(PremierLeagueReader.Source+"teams"),true)
        };
        if(!Complete(result.Nba,30)||!Complete(result.Football,20))throw new InvalidDataException("球队名单不完整");
        return result;
    }

    internal void Use(SportsRosterData value)
    {
        string temp=path+".new";
        try
        {
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(value),Encoding.UTF8);
            if(File.Exists(path))File.Replace(temp,path,null);
            else File.Move(temp,path);
            cached=value;
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }

    internal static bool Matches(SportsTeam team,bool football,string search)
    {
        search=(search??"").Trim();
        if(search.Length==0)return true;
        string code=football?search.Equals("MUN",StringComparison.OrdinalIgnoreCase)?"MAN":search.Equals("MCI",StringComparison.OrdinalIgnoreCase)?"MNC":search:NbaTeamNames.Normalize(search);
        return team.Name.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0 ||
            team.Code.IndexOf(code,StringComparison.OrdinalIgnoreCase)>=0 ||
            (team.English??"").IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0 ||
            (football&&((team.Code=="MAN"&&search=="曼彻斯特联")||(team.Code=="MNC"&&search=="曼彻斯特城")));
    }
}

internal sealed class SportsSettingsDialog : Form
{
    private sealed class LeagueChoice
    {
        private readonly SportsRoster roster;
        private readonly bool football;
        private readonly TextBox search;
        private readonly ComboBox teams;
        private readonly Label count;
        private int selected;
        private bool filling;
        internal readonly CheckBox Enabled;

        internal LeagueChoice(Form owner,SportsRoster roster,bool football,int y,bool enabled,int id)
        {
            this.roster=roster;this.football=football;
            string title=football?"英超":"NBA";
            selected=roster.Preferred(football,id).Id;
            Enabled=new CheckBox {Text=title,Checked=enabled,AutoSize=true,Location=new Point(19,y+4)};
            count=new Label {Bounds=new Rectangle(20,y+32,77,23),ForeColor=owner.ForeColor};
            search=new TextBox {Bounds=new Rectangle(103,y,137,26),AccessibleName=title+" 搜索球队"};
            teams=new ComboBox {Bounds=new Rectangle(252,y,227,26),DropDownStyle=ComboBoxStyle.DropDownList,
                AccessibleName=title+" 球队",MaxDropDownItems=10};
            owner.Controls.AddRange(new Control[] {Enabled,count,search,teams});
            Enabled.CheckedChanged+=delegate{UpdateEnabled();};
            search.TextChanged+=delegate{Fill();};
            teams.SelectedIndexChanged+=delegate
            {
                var team=teams.SelectedItem as SportsTeam;
                if(!filling&&team!=null)selected=team.Id;
            };
            Fill();
        }

        internal int Team { get { return selected; } }

        internal void Fill()
        {
            filling=true;
            try
            {
                teams.Items.Clear();
                var list=roster.Teams(football);
                var results=new List<SportsTeam>(Array.FindAll(list,team=>SportsRoster.Matches(team,football,search.Text)));
                var prior=roster.Find(football,selected);
                if(prior!=null&&!Array.Exists(list,team=>team.Id==selected)&&SportsRoster.Matches(prior,football,search.Text))
                    results.Add(prior);
                results.Sort((a,b)=>String.Compare(a.Name,b.Name,StringComparison.CurrentCulture));
                foreach(var team in results)
                {
                    int index=teams.Items.Add(team);
                    if(team.Id==selected)teams.SelectedIndex=index;
                }
                count.Text=String.IsNullOrWhiteSpace(search.Text)?list.Length+" 支":results.Count+" / "+list.Length+" 支";
                UpdateEnabled();
                if(teams.Items.Count==0) count.Text="未找到球队";
            }
            finally { filling=false; }
        }

        private void UpdateEnabled()
        { search.Enabled=Enabled.Checked;teams.Enabled=Enabled.Checked&&teams.Items.Count>0; }
    }

    private readonly Font body=Typography.Dialog(10);
    private readonly LeagueChoice nba,football;
    internal SportsOptions Result { get; private set; }

    internal SportsSettingsDialog(SportsRoster roster,SportsOptions options,bool dark)
    {
        Text="赛事设置";AccessibleName=Text;Font=body;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(500,238);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);
        ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        Controls.Add(new Label {Text="勾选联赛，再按队名或代码搜索球队。",Bounds=new Rectangle(20,14,456,27)});
        nba=new LeagueChoice(this,roster,false,50,options.NbaEnabled,options.NbaTeam);
        football=new LeagueChoice(this,roster,true,105,options.FootballEnabled,options.FootballTeam);
        var rosterStatus=new Label {Bounds=new Rectangle(20,157,458,28),ForeColor=VisualStyle.SecondaryText(dark)};
        var refresh=new Button {Text="更新球队名单",Bounds=new Rectangle(20,193,130,30)};
        var apply=new Button {Text="应用",Bounds=new Rectangle(296,193,84,30)};
        var cancel=new Button {Text="取消",Bounds=new Rectangle(395,193,84,30),DialogResult=DialogResult.Cancel};
        refresh.Click+=delegate
        {
            refresh.Enabled=false;rosterStatus.Text="正在更新球队名单…";
            var worker=new BackgroundWorker();
            worker.DoWork+=delegate(object sender,DoWorkEventArgs e){e.Result=SportsRoster.Download();};
            worker.RunWorkerCompleted+=delegate(object sender,RunWorkerCompletedEventArgs e)
            {
                worker.Dispose();
                if(IsDisposed||Disposing)return;
                refresh.Enabled=true;
                if(e.Error!=null){rosterStatus.Text="更新失败，仍可选用本地名单。";return;}
                try
                {
                    roster.Use((SportsRosterData)e.Result);
                    nba.Fill();football.Fill();rosterStatus.Text="球队名单已更新。";
                }
                catch(IOException){rosterStatus.Text="球队名单保存失败。";}
                catch(UnauthorizedAccessException){rosterStatus.Text="球队名单保存失败。";}
            };
            worker.RunWorkerAsync();
        };
        apply.Click+=delegate
        {
            Result=new SportsOptions {NbaEnabled=nba.Enabled.Checked,FootballEnabled=football.Enabled.Checked,
                NbaTeam=nba.Team,FootballTeam=football.Team};
            DialogResult=DialogResult.OK;
        };
        Controls.AddRange(new Control[] {rosterStatus,refresh,apply,cancel});
        AcceptButton=apply;CancelButton=cancel;
    }

    protected override void Dispose(bool disposing)
    { base.Dispose(disposing);if(disposing)body.Dispose(); }
}
