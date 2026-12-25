using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using System.Web.Script.Serialization;

internal enum AlertGroup { Master,Quota,Battery,Sport,Quiet,Sound }

internal sealed class AlertNote
{
    internal AlertGroup Group;
    internal string Key,Title,Detail,Short,GameId;
    internal int Severity;
    internal long Until,Start;
    internal bool Weekly,Football,Final;
    internal PeripheralGlyph Glyph;
    internal byte[] Logo;
    internal Color Ink
    {
        get { return Severity>=3?Color.FromArgb(255,118,126):Severity==2?Color.FromArgb(255,192,105):
            Group==AlertGroup.Sport?Color.FromArgb(114,197,255):Color.FromArgb(98,223,191); }
    }
}

// Persistent values contain only selection flags, device hashes, event IDs and thresholds.
internal sealed class AlertHub
{
    private readonly string file;
    private Dictionary<string,string> state=new Dictionary<string,string>();
    internal readonly Dictionary<string,AlertNote> Queue=new Dictionary<string,AlertNote>();
    private readonly Dictionary<string,long> riskSamples=new Dictionary<string,long>();
    private bool dirty;
    private long nextSave;
    internal AlertHub(string file)
    {
        this.file=file;
        if(file==null)return;
        try
        {
            if(File.Exists(file)&&new FileInfo(file).Length<65536)
                state=new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(file))??state;
        }
        catch(Exception){state=new Dictionary<string,string>();}
    }
    private string Get(string key){string s;return state.TryGetValue(key,out s)?s:null;}
    private long Number(string key){long n;return long.TryParse(Get(key),out n)?n:0;}
    private void Put(string key,string value)
    {
        if(Get(key)==value)return;
        state[key]=value;dirty=true;
    }
    internal void Flush(long now)
    {
        if(!dirty||file==null||now<nextSave)return;
        try
        {
            string temp=file+".tmp";
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(state));
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
            dirty=false;
        }
        catch(IOException){nextSave=now+60;}
        catch(UnauthorizedAccessException){nextSave=now+60;}
    }
    internal bool Enabled(AlertGroup group)
    {
        string setting=Get("option."+group);
        return setting==null?group!=AlertGroup.Sound:setting=="1";
    }
    internal bool Allows(AlertGroup group){return Enabled(AlertGroup.Master)&&Enabled(group);}
    internal void Toggle(AlertGroup group,bool enabled)
    {
        Put("option."+group,enabled?"1":"0");
        if(!enabled)
        {
            foreach(var n in new List<AlertNote>(Queue.Values))if(!Allows(n.Group))Queue.Remove(n.Key);
            if(!Allows(AlertGroup.Quota))riskSamples.Clear();
        }
        Flush(UsageHistory.Now());
    }
    internal void Battery(string key,string label,int level,bool charging,PeripheralGlyph glyph,string life,long now)
    {
        if(!Allows(AlertGroup.Battery)||level<0||level>100)return;
        string id="bat."+key;
        long previous=Number(id);
        // A confirmed charging session arms one full-charge notice, including a final unplugged reading.
        bool full=level==100 && previous==-1;
        long band=level==100?0:charging?-1:level<=10?2:level<=20?1:0;
        if(previous==2&&band==1)band=2;
        Put(id,band.ToString());
        if(!full&&band<=0){if(level!=100||!Queue.ContainsKey(id)||Queue[id].Severity!=1)Queue.Remove(id);return;}
        if(!full&&previous==band&&!Queue.ContainsKey(id))return;
        string pct=level+"%";
        Queue[id]=new AlertNote{Group=AlertGroup.Battery,Key=id,Glyph=glyph,Until=now+600,
            Severity=full?1:level<=10?3:2,Title=label+(full?" · 充电完成":" · 剩余 "+pct),
            Short=label+" "+pct,Detail=full?"电量已达 100%":life.Length>0?life+"，建议充电":"电量偏低，建议充电"};
    }
    internal void Quota(UsageWindow window,bool week,long sample,long now,long predicted)
    {
        string key=week?"quota.7":"quota.5";
        if(!Allows(AlertGroup.Quota)||window==null||sample<now-360||sample>now+60||
            window.RemainingPercent<0||window.RemainingPercent>100||double.IsNaN(window.RemainingPercent))
        {riskSamples.Remove(key);Queue.Remove(key);return;}
        long reset=window.ResetsAt.GetValueOrDefault();
        if(reset>0&&(reset<=now||reset>now+(week?604800:18000)+60)){Queue.Remove(key);riskSamples.Remove(key);return;}
        long last=Number(key+".reset");
        bool fresh=last>0&&sample>=last&&reset>last;
        if(reset>0)Put(key+".reset",reset.ToString());
        if(fresh){Put(key,"0");riskSamples.Remove(key);Queue.Remove(key);}
        double level=window.RemainingPercent;
        string name=week?"7 天":"5 小时";
        int band=level<=5?3:level<=10?2:0;
        if(band==0&&predicted>now&&predicted<=now+1800&&predicted<reset)
        {
            long earlier;
            if(riskSamples.TryGetValue(key,out earlier)&&sample>earlier&&sample-earlier<=360)band=1;
            riskSamples[key]=sample;
        }
        else riskSamples.Remove(key);
        if(!fresh&&reset==0&&level>20)Put(key,"0");
        if(band==0&&!fresh){Queue.Remove(key);return;}
        if(band>0&&Number(key)>=band&&(!Queue.ContainsKey(key)||Number(key)>band))return;
        Put(key,band.ToString());
        string remaining="剩余 "+window.PercentText();
        Queue[key]=new AlertNote{Group=AlertGroup.Quota,Key=key,Weekly=week,Severity=band==0?1:band==3?3:2,
            Until=Math.Min(now+360,reset>0?reset:long.MaxValue),
            Title="Codex · "+name+"额度"+(band==0?"已重置":remaining),
            Short=name+"额度"+(band==0?"已重置":remaining),
            Detail=band==0?"新周期"+remaining:band==1?"按当前速度，约 "+Math.Ceiling((predicted-now)/60.0)+" 分钟后降至 5%":
                reset>0?"预计 "+DockDrawing.BeijingTime(reset).ToString(week?"M/d HH:mm":"HH:mm")+" 重置":"建议先保存当前工作"};
    }
    internal void Match(LeagueSnapshot snapshot,long now)
    {
        if(!Allows(AlertGroup.Sport)||snapshot==null||snapshot.Error!=null||snapshot.Pending)return;
        bool football=snapshot.League.IsFootball;
        string league=football?"football.":"nba.";
        foreach(var game in new[]{snapshot.Today,snapshot.Next,snapshot.Previous})
        {
            if(game==null||!game.HasTrackedTeam||!game.TimeValid)continue;
            long start=game.Start.ToUnixTimeSeconds();
            string id=game.League.TrackedCode+"."+(String.IsNullOrEmpty(game.Id)?start.ToString():game.Id);
            string key=league+id;
            string slot=league+game.League.TrackedCode;
            if(game.State=="in")
            {
                Put(slot+".live",id);
                AlertNote pending;
                if(Queue.TryGetValue(key,out pending)&&!pending.Final)
                { pending.Detail="比赛已开始";pending.Short=game.League.TrackedName+"比赛已开始";pending.Start=0; }
                continue;
            }
            bool final=game.IsFinal;
            if(!final&&(game.State!="pre"||start<=now||start>now+600))continue;
            if(final&&(start>now||now-start>28800||game.TrackedOutcome==MatchOutcome.Unknown))continue;
            string marker=slot+(final?".end.":".pre.")+id;
            if(Get(marker)!=null)continue;
            Put(marker,now.ToString());
            if(final&&Get(slot+".live")!=id&&Get(slot+".pre."+id)==null)continue;
            string team=game.League.TrackedName;
            string result=game.TrackedOutcome==MatchOutcome.Win?"获胜":game.TrackedOutcome==MatchOutcome.Draw?"战平":"落败";
            Queue[key]=new AlertNote{Group=AlertGroup.Sport,Key=key,Severity=1,GameId=id,Football=football,Final=final,
                Start=final?0:start,Until=final?now+1200:start+600,Logo=snapshot.TrackedLogo,
                Title=team+(final?"  "+game.TrackedScore+"  ":"  vs  ")+game.TeamLabel(game.Opponent),
                Short=team+(final?" "+game.TrackedScore: "即将开赛"),
                Detail=final?"全场结束 · "+team+result:"北京时间 "+game.Beijing.ToString("HH:mm")+" 开赛"};
        }
    }
    internal void Prune(long now)
    {
        foreach(string k in new List<string>(state.Keys))
            if((k.Contains(".end.")||k.Contains(".pre."))&&Number(k)<now-7*86400){state.Remove(k);dirty=true;}
    }
}
internal sealed class SmartAlertTip : Form
{
    private readonly Timer pulse=new Timer{Interval=100};
    private readonly System.Diagnostics.Stopwatch elapsed=new System.Diagnostics.Stopwatch();
    private readonly float zoom;
    private readonly bool night;
    private readonly int duration;
    private readonly Action<bool> finish;
    private readonly AlertNote first;
    private readonly string heading,body;
    private long last,spent;
    private bool paused;
    internal SmartAlertTip(List<AlertNote> notes,float scale,bool dark,Rectangle anchor,Rectangle area,Action<bool> done)
    {
        first=notes[0];night=dark;finish=done;
        zoom=Math.Max(.1f,Math.Min(scale,Math.Min(area.Width/366f,area.Height/88f)));
        duration=first.Severity>=2?8000:5000;
        heading=notes.Count==1?first.Title:"有 "+notes.Count+" 条提醒";
        body=notes.Count==1?first.Detail:notes[0].Short+"  ·  "+notes[1].Short+(notes.Count>2?" 等":"");
        Text=heading;AccessibleName=heading+"，"+body;
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;Cursor=Cursors.Hand;
        BackColor=night?Color.FromArgb(27,38,57):Color.FromArgb(248,251,255);
        ClientSize=new Size((int)(366*zoom),(int)(88*zoom));
        using(var path=Drawing.Rounded(new RectangleF(0,0,Width,Height),14*zoom))Region=new Region(path);
        Place(anchor,area);pulse.Tick+=Step;
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.ExStyle|=0x08000000;return cp;}}
    internal void Place(Rectangle anchor,Rectangle area)
    {
        int gap=(int)Math.Ceiling(8*zoom);
        int x=anchor.Right-Width,y=anchor.Bottom+gap;
        if(anchor.Height>anchor.Width&&(anchor.Left-Width-gap>=area.Left||anchor.Right+Width+gap<=area.Right))
        {x=anchor.Left-Width-gap>=area.Left?anchor.Left-Width-gap:anchor.Right+gap;y=anchor.Top;}
        else if(y+Height>area.Bottom)
        {
            y=anchor.Top-Height-gap;
            if(y<area.Top){y=anchor.Top;x=anchor.Left-Width-gap>=area.Left?anchor.Left-Width-gap:anchor.Right+gap;}
        }
        Location=new Point(Math.Max(area.Left,Math.Min(x,area.Right-Width)),Math.Max(area.Top,Math.Min(y,area.Bottom-Height)));
    }
    protected override void OnShown(EventArgs e){base.OnShown(e);elapsed.Start();pulse.Start();}
    private void Step(object sender,EventArgs args)
    {
        long now=elapsed.ElapsedMilliseconds;
        if(!paused)spent+=now-last;
        last=now;
        if(spent>=duration){pulse.Stop();finish(false);return;}
        if(!paused)Invalidate(new Rectangle(0,(int)(73*zoom),Width,Height));
    }
    protected override void OnMouseEnter(EventArgs e){paused=true;base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){paused=false;base.OnMouseLeave(e);}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Left)finish(!(e.X>=330*zoom&&e.Y<=34*zoom));
    }
    protected override void Dispose(bool disposing){if(disposing)pulse.Dispose();base.Dispose(disposing);}
    private static void LabelLine(Graphics g,string text,RectangleF box,Color color,float size,bool bold)
    {
        using(var font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using(var ink=new SolidBrush(color))
        using(var style=new StringFormat{LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
            g.DrawString(text,font,ink,box,style);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.ScaleTransform(zoom,zoom);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color ink=first.Ink;
        if(!night)ink=Color.FromArgb(ink.R*55/100,ink.G*55/100,ink.B*55/100);
        Color fg=night?Color.FromArgb(226,234,246):Color.FromArgb(39,56,79);
        using(var p=Drawing.Rounded(new RectangleF(1,1,364,86),14))
        using(var pen=new Pen(Color.FromArgb(65,fg)))g.DrawPath(pen,p);
        using(var p=Drawing.Rounded(new RectangleF(14,16,42,42),13))
        using(var brush=new SolidBrush(Color.FromArgb(21,fg)))g.FillPath(brush,p);
        if(first.Group==AlertGroup.Quota)DockDrawing.Blossom(g,night,new RectangleF(16,18,38,38));
        else if(first.Group==AlertGroup.Sport)
        {
            if(first.Logo!=null)LeagueDrawing.DrawLogo(g,first.Logo,new RectangleF(17,19,36,36),ink,false);
            else LabelLine(g,first.Football?"英超":"NBA",new RectangleF(19,18,37,38),ink,13,true);
        }
        else
        {
            var glyph=first.Glyph;
            if(glyph==PeripheralGlyph.Unknown)LabelLine(g,"%",new RectangleF(25,17,31,40),ink,19,true);
            else {float h=glyph==PeripheralGlyph.Keyboard?14:glyph==PeripheralGlyph.Gamepad?16:23;
                PeripheralGlyphs.Paint(g,glyph,ink,35-PeripheralGlyphs.Width(glyph,h)/2,37-h/2,h);}
        }
        LabelLine(g,heading,new RectangleF(65,10,265,28),ink,16,true);
        LabelLine(g,body,new RectangleF(65,40,293,26),fg,14,false);
        using(var pen=new Pen(Color.FromArgb(165,fg),1.5f)){g.DrawLine(pen,340,15,349,24);g.DrawLine(pen,340,24,349,15);}
        using(var pen=new Pen(Color.FromArgb(48,fg),2))g.DrawLine(pen,17,77,349,77);
        using(var pen=new Pen(ink,2))g.DrawLine(pen,17,77,17+332*(1-spent/(float)duration),77);
    }
}

internal sealed partial class BatteryWidget
{
    private AlertHub alerts;
    private SmartAlertTip alertTip;
    private List<AlertNote> activeAlerts;
    private long groupUntil,matchCheck;
    private DateTime alertHoldUntil;
    private LeagueSnapshot lastFootball,lastBasket;
    private void SetupAlerts(bool live)
    {
        alerts=new AlertHub(live?PortablePreview.DataFile("smart-alerts.json"):null);
        alerts.Prune(UsageHistory.Now());
        var parent=new ToolStripMenuItem("消息提醒");
        menu.Items.Add(parent);
        string[] labels={"开启消息提醒","AI 额度","外设电量","体育赛事","全屏免打扰","提示音"};
        foreach(AlertGroup item in Enum.GetValues(typeof(AlertGroup)))
        {
            AlertGroup group=item;
            if(group==AlertGroup.Quota||group==AlertGroup.Quiet)parent.DropDownItems.Add(new ToolStripSeparator());
            var button=new ToolStripMenuItem(labels[(int)group]){CheckOnClick=true,Checked=alerts.Enabled(group)};
            button.Click+=delegate{
                alerts.Toggle(group,button.Checked);
                if(!button.Checked&&group<=AlertGroup.Sport)CloseAlert();
                matchCheck=0;
            };
            parent.DropDownItems.Add(button);
        }
    }
    private void ObserveBatteryAlert(DisplayItem item)
    {
        if(!alerts.Allows(AlertGroup.Battery)||!displayItems.Shows(item))return;
        bool mouse=item==DisplayItem.Battery;
        string key=mouse?BatteryLifeStore.MouseKey:displayItems.DeviceKey(item);
        PeripheralReading device=mouse?null:peripherals[key];
        if(!mouse&&!device.Live){alerts.Queue.Remove("bat."+key);return;}
        int? level=mouse?reading.Level:device.Battery;
        if(!level.HasValue)return;
        var glyph=mouse?PeripheralGlyph.Mouse:device.Headset?PeripheralGlyph.Headphones:displayItems.DeviceGlyph(item);
        string life="";
        if(level<=20)
        {
            var stats=batteryLife.Get(key);
            if(stats!=null&&stats.Level.HasValue)
            {
                var text=stats.Estimate(glyph==PeripheralGlyph.Mouse||glyph==PeripheralGlyph.Keyboard);
                if(text.Contains("约"))life=text.Split('\r')[0];
            }
        }
        string label=displayItems.HasAlias(item)?displayItems.Label(item):displayItems.ModelName(item);
        if(label.Length>14)label=new System.Globalization.StringInfo(label).LengthInTextElements>13?
            new System.Globalization.StringInfo(label).SubstringByTextElements(0,12)+"…":label;
        alerts.Battery(key,label,level.Value,mouse?reading.Charging:device.Charging,glyph,life,UsageHistory.Now());
        alerts.Flush(UsageHistory.Now());
    }
    private void ObserveQuotaAlerts(UsageSnapshot next)
    {
        if(alerts==null||!alerts.Allows(AlertGroup.Quota))return;
        long now=UsageHistory.Now();
        forecast=QuotaForecast.Create(history,next,displayItems.Shows(DisplayItem.FiveHour),displayItems.Shows(DisplayItem.Week),now);
        forecastSource=next;forecastSelection=displayItems;forecastMinute=now/60;
        alerts.Quota(next.FiveHour,false,next.QueriedAt,now,forecast.WeeklyRisk?0:forecast.Threshold);
        alerts.Quota(next.Weekly,true,next.QueriedAt,now,forecast.WeeklyRisk?forecast.Threshold:0);
        alerts.Flush(now);
    }
    private bool CurrentAlert(AlertNote n,long now)
    {
        if(!alerts.Allows(n.Group)||!widgetVisible||n.Until<=now)return false;
        if(n.Group==AlertGroup.Quota)
            return WatchQuota&&!UsageUnavailable()&&displayItems.Shows(n.Weekly?DisplayItem.Week:DisplayItem.FiveHour);
        if(n.Group==AlertGroup.Battery)
        {
            if(n.Key=="bat."+BatteryLifeStore.MouseKey)return WatchMouse&&!BatteryUnavailable();
            foreach(var key in displayItems.VisibleDeviceKeys)
                if(n.Key=="bat."+key)return peripherals[key].Live;
            return false;
        }
        LeagueSnapshot s=n.Football&&SportsLeague.Dual?FootballSports:sports;
        if(!WatchSports||s==null||s.Error!=null||s.Pending)return false;
        foreach(var game in new[]{s.Today,s.Next,s.Previous})
        {
            if(game==null||game.League.TrackedCode+"."+(String.IsNullOrEmpty(game.Id)?game.Start.ToUnixTimeSeconds().ToString():game.Id)!=n.GameId)continue;
            if(n.Final)return game.IsFinal;
            if(game.State=="in")return true;
            return game.State=="pre"&&n.Start>now&&n.Start==game.Start.ToUnixTimeSeconds();
        }
        return false;
    }
    private void CloseAlert()
    {
        var tip=alertTip;alertTip=null;activeAlerts=null;
        if(tip!=null)tip.Dispose();
    }
    private void AlertTick()
    {
        if(alerts==null||!pollingEnabled||IsDisposed||Disposing||!IsHandleCreated||versionRollbackPid!=0)return;
        long now=UsageHistory.Now();
        if(WatchSports&&alerts.Allows(AlertGroup.Sport)&&!suspended&&
            (now>=matchCheck||matchCheck-now>10||lastBasket!=sports||lastFootball!=FootballSports))
        {
            lastBasket=sports;lastFootball=FootballSports;matchCheck=now+10;
            if(sportsSource.Enabled)alerts.Match(sports,now);
            if(footballSportsSource!=null&&footballSportsSource.Enabled)alerts.Match(FootballSports,now);
        }
        alerts.Flush(now);
        if(alertTip==null&&alerts.Queue.Count==0){groupUntil=0;return;}
        bool quiet=suspended||sessionLocked||!Visible||fullscreenHidden||settingsOpen||dataStatusOpen||
            dragging||dragCandidate||CalendarOpen||StripMenuOpen||StripSorting||discoveryTip!=null||
            menu.Visible||trayMenu.Visible||refreshPromptOpen||closePromptOpen||
            (alerts.Enabled(AlertGroup.Quiet)&&FullscreenVisibility.ForegroundCoversWidget(Handle));
        if(alertTip!=null)
        {
            if(quiet||activeAlerts.Exists(n=>!CurrentAlert(n,now)||alerts.Queue.ContainsKey(n.Key)))CloseAlert();
            else {alertTip.Place(Bounds,Screen.FromControl(this).WorkingArea);return;}
        }
        if(quiet){groupUntil=0;return;}
        if(groupUntil==0){groupUntil=now+1;return;}
        if(now<groupUntil&&groupUntil-now<=1)return;
        groupUntil=0;
        var notes=new List<AlertNote>();
        foreach(var n in alerts.Queue.Values)
        {
            if(!CurrentAlert(n,now))continue;
            if(n.Start>now)n.Detail="北京时间 "+DockDrawing.BeijingTime(n.Start).ToString("HH:mm")+" 开赛，还有 "+((n.Start-now+59)/60)+" 分钟";
            notes.Add(n);
        }
        alerts.Queue.Clear();
        if(notes.Count==0)return;
        notes.Sort((a,b)=>b.Severity.CompareTo(a.Severity));
        var main=notes[0];activeAlerts=notes;
        alertTip=new SmartAlertTip(notes,scale,dark,Bounds,Screen.FromControl(this).WorkingArea,delegate(bool open){
            CloseAlert();
            if(!open||!CurrentAlert(main,UsageHistory.Now()))return;
            alertHoldUntil=DateTime.UtcNow.AddSeconds(4);
            SetDockLayout(true);
            if(main.Group==AlertGroup.Quota)OpenQuotaHistory(main.Weekly);
            if(main.Group==AlertGroup.Sport&&SportsLeague.Dual)
                sportsDetail=main.Football?FootballSports.League:sports.League;
            if(main.Group==AlertGroup.Battery)hoveredFrame=WidgetLayout.BatteryFrame;
            RenderWidget();
        });
        alertTip.TopMost=TopMost;
        alertTip.Show(this);
        if(alerts.Enabled(AlertGroup.Sound))System.Media.SystemSounds.Asterisk.Play();
    }
}

