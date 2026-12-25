using System;
using System.Collections.Generic;
using System.IO;

internal static class NbaTeamNames
{
    private static readonly Dictionary<string,string> Chinese = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
    {
        {"ATL","亚特兰大老鹰"}, {"BOS","波士顿凯尔特人"}, {"BKN","布鲁克林篮网"},
        {"CHA","夏洛特黄蜂"}, {"CHI","芝加哥公牛"}, {"CLE","克利夫兰骑士"},
        {"DAL","达拉斯独行侠"}, {"DEN","丹佛掘金"}, {"DET","底特律活塞"},
        {"GS","金州勇士"}, {"HOU","休斯敦火箭"}, {"IND","印第安纳步行者"},
        {"LAC","洛杉矶快船"}, {"LAL","洛杉矶湖人"}, {"MEM","孟菲斯灰熊"},
        {"MIA","迈阿密热火"}, {"MIL","密尔沃基雄鹿"}, {"MIN","明尼苏达森林狼"},
        {"NO","新奥尔良鹈鹕"}, {"NY","纽约尼克斯"}, {"OKC","俄克拉荷马城雷霆"},
        {"ORL","奥兰多魔术"}, {"PHI","费城76人"}, {"PHX","菲尼克斯太阳"},
        {"POR","波特兰开拓者"}, {"SAC","萨克拉门托国王"}, {"SA","圣安东尼奥马刺"},
        {"TOR","多伦多猛龙"}, {"UTAH","犹他爵士"}, {"WSH","华盛顿奇才"}
    };

    private static readonly Dictionary<string,string> Aliases = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
    {
        {"BRK","BKN"}, {"CHO","CHA"}, {"GSW","GS"}, {"NOP","NO"}, {"NYK","NY"},
        {"PHO","PHX"}, {"SAS","SA"}, {"UTA","UTAH"}, {"WAS","WSH"}
    };

    internal static IEnumerable<string> Codes { get { return Chinese.Keys; } }

    internal static string Normalize(string code)
    {
        if (String.IsNullOrWhiteSpace(code)) return "";
        string normalized;
        code = code.Trim().ToUpperInvariant();
        return Aliases.TryGetValue(code, out normalized) ? normalized : code;
    }

    internal static string Label(string code, string feedName)
    {
        if (String.IsNullOrWhiteSpace(code)) return feedName;
        string localized;
        return Chinese.TryGetValue(Normalize(code), out localized) ? localized : (String.IsNullOrWhiteSpace(feedName) ? code.Trim() : feedName);
    }
}

internal sealed class NbaReader
{
    internal const string Source = "https://site.api.espn.com/apis/site/v2/sports/basketball/nba/";
    private List<LeagueGame> schedule = new List<LeagueGame>();
    private DateTimeOffset nextSchedule = DateTimeOffset.MinValue;
    private readonly Random random = new Random();
    private string recommendedId, recommendedTeam;
    private readonly Dictionary<string,byte[]> logos = new Dictionary<string,byte[]>();
    private readonly SportsLeague league;
    private readonly string teamRoute;

    internal NbaReader(SportsTeam team=null)
    {
        league=SportsLeague.Nba.WithTeam(team);
        teamRoute="teams/"+(team==null?6:team.Id).ToString(System.Globalization.CultureInfo.InvariantCulture)+"/schedule";
    }

    internal static List<LeagueGame> Parse(string json) { return EspnLeagueFeed.Parse(json, SportsLeague.Nba); }
    internal LeagueSnapshot Read(DateTimeOffset now)
    {
        LeagueSnapshot snapshot = new LeagueSnapshot { Updated=now,League=league };
        DateTime bj = now.ToOffset(TimeSpan.FromHours(8)).Date;
        try
        {
            if (now >= nextSchedule)
            {
                List<LeagueGame> next = ReadGames(teamRoute+"?seasontype=1");
                next.AddRange(ReadGames(teamRoute+"?seasontype=2"));
                schedule=next; nextSchedule=now.AddHours(1);
            }
            DateTimeOffset beginning = new DateTimeOffset(bj,TimeSpan.FromHours(8));
            string dates=beginning.UtcDateTime.ToString("yyyyMMdd")+"-"+beginning.AddDays(1).UtcDateTime.ToString("yyyyMMdd");
            List<LeagueGame> scoreboard=ReadGames("scoreboard?dates="+beginning.UtcDateTime.ToString("yyyyMMdd")+"&limit=100");
            scoreboard.AddRange(ReadGames("scoreboard?dates="+beginning.AddDays(1).UtcDateTime.ToString("yyyyMMdd")+"&limit=100"));
            snapshot=Select(schedule,scoreboard,now,random,ref recommendedId,league);
            if (snapshot.Recommended != null)
            {
                if (recommendedTeam == null || (recommendedTeam != snapshot.Recommended.Home && recommendedTeam != snapshot.Recommended.Away))
                    recommendedTeam=random.Next(2)==0 ? snapshot.Recommended.Home : snapshot.Recommended.Away;
                snapshot.RecommendedTeam=recommendedTeam;
                snapshot.RecommendedLogo=Logo(recommendedTeam);
            }
        }
        catch (Exception ex)
        {
            snapshot.Error=ex.GetType().Name+": "+ex.Message;
            nextSchedule=DateTimeOffset.MinValue;
        }
        snapshot.TrackedLogo=Logo(league.TrackedCode);
        if(snapshot.Today!=null)snapshot.TodayOpponentLogo=Logo(snapshot.Today.Opponent);
        if(snapshot.Next!=null)snapshot.NextOpponentLogo=Logo(snapshot.Next.Opponent);
        if(snapshot.Previous!=null)snapshot.PreviousOpponentLogo=Logo(snapshot.Previous.Opponent);
        return snapshot;
    }
    private List<LeagueGame> ReadGames(string route)
    { return EspnLeagueFeed.Parse(EspnLeagueFeed.Download(Source+route),league); }

    internal static LeagueSnapshot Select(List<LeagueGame> schedule,List<LeagueGame> scoreboard,DateTimeOffset now,Random random,ref string recommendation,SportsLeague league=null)
    {
        LeagueSnapshot s=new LeagueSnapshot { Updated=now,League=league??SportsLeague.Nba };
        Dictionary<string,LeagueGame> merged=new Dictionary<string,LeagueGame>();
        foreach(LeagueGame g in schedule) if(g.HasTrackedTeam) merged[g.Id]=g;
        foreach(LeagueGame g in scoreboard) if(g.HasTrackedTeam)
        {
            LeagueGame previous;
            if(g.State=="post" && !g.HasFinalScore && merged.TryGetValue(g.Id,out previous) && previous.State=="post" && previous.HasFinalScore) continue;
            merged[g.Id]=g;
        }
        DateTime date=now.ToOffset(TimeSpan.FromHours(8)).Date;
        LeagueGame live=null,lastCompleted=null,pendingToday=null;
        foreach(LeagueGame g in merged.Values)
        {
            if(g.State=="in" && (live==null || g.Start>live.Start)) live=g;
            if(g.State=="post" && g.HasFinalScore && g.Start<=now && (lastCompleted==null || g.Start>lastCompleted.Start)) lastCompleted=g;
            if(g.State=="pre" && g.Beijing.Date==date && (pendingToday==null || g.Start<pendingToday.Start)) pendingToday=g;
        }
        // Keep the most recent real result across midnight, until a new game is live.
        s.Today=live ?? lastCompleted ?? pendingToday;
        s.Previous=lastCompleted;
        foreach(LeagueGame g in merged.Values)
            if(g.State=="pre" && (g.Start>=now || g.Beijing.Date==date) && (s.Today==null || g.Id!=s.Today.Id) && (s.Next==null || g.Start<s.Next.Start)) s.Next=g;
        if(!s.Active)
        {
            List<LeagueGame> games=new List<LeagueGame>();
            foreach(LeagueGame g in scoreboard) if(g.State=="in" && !g.HasTrackedTeam) games.Add(g);
            foreach(LeagueGame g in games) if(g.Id==recommendation) s.Recommended=g;
            if(s.Recommended==null && games.Count>0) s.Recommended=games[random.Next(games.Count)];
        }
        recommendation=s.Recommended==null ? null : s.Recommended.Id;
        return s;
    }
    internal byte[] Logo(string team)
    {
        team = NbaTeamNames.Normalize(team);
        byte[] data;
        if(logos.TryGetValue(team,out data)) return data;
        // Primary logos are packaged from the NBA team directory and work offline.
        string resource = "RemainingMonitor.NbaLogos." + team.ToLowerInvariant() + ".png";
        using (Stream source = typeof(NbaReader).Assembly.GetManifestResourceStream(resource))
        {
            if (source == null) return null;
            using (var buffer = new MemoryStream())
            {
                source.CopyTo(buffer);
                data = buffer.ToArray();
            }
        }
        logos[team] = data;
        return data;
    }
}
internal sealed class NbaDataSource : IDataSource<LeagueSnapshot>
{
    private readonly Func<DateTimeOffset, LeagueSnapshot> read;
    private readonly IncidentHistory incidents;
    private readonly SportsLeague league;
    private readonly SportsScheduleCache cache;

    internal NbaDataSource(IncidentHistory incidents, Func<DateTimeOffset, LeagueSnapshot> read = null,SportsTeam team=null,string cacheFile=null)
    {
        this.incidents = incidents;
        this.read = read ?? new NbaReader(team).Read;
        league=SportsLeague.Nba.WithTeam(team);
        if(cacheFile!=null)cache=new SportsScheduleCache(cacheFile,league,new NbaReader(team).Logo);
    }

    internal LeagueSnapshot LoadRecent() { return cache==null?null:cache.Load(DateTimeOffset.UtcNow); }

    private readonly MatchRefresh cadence=new MatchRefresh();
    public SourceRead<LeagueSnapshot> Read(DateTimeOffset now)
    {
        LeagueSnapshot snapshot = read(now);
        int seconds = cadence.After(snapshot,now);
        return new SourceRead<LeagueSnapshot>(snapshot, snapshot.Error, seconds);
    }

    public LeagueSnapshot Retain(LeagueSnapshot previous, string error, bool pending)
    {
        return LeagueSnapshot.Recent(previous, error, pending,league);
    }

    internal void Record(LeagueSnapshot current, string error, DateTime now)
    {
        EspnLeagueFeed.Record(current, error, now, incidents, IncidentKind.NbaRead, "nba-status.txt");
        if(cache!=null&&error==null)cache.Save(current);
    }
}

