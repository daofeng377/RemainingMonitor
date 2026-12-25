using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

internal sealed class PremierLeagueReader
{
    internal const string ResultsRoute = "teams/360/schedule";
    internal const string FixturesRoute = ResultsRoute + "?fixture=true";
    internal const string Source = "https://site.api.espn.com/apis/site/v2/sports/soccer/eng.1/";
    private static readonly Dictionary<string,string> ClubNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
    {
        {"ARS","阿森纳"}, {"AVL","阿斯顿维拉"}, {"BOU","伯恩茅斯"}, {"BRE","布伦特福德"},
        {"BHA","布莱顿"}, {"CHE","切尔西"}, {"COV","考文垂"}, {"CRY","水晶宫"}, {"EVE","埃弗顿"},
        {"FUL","富勒姆"}, {"HUL","赫尔城"}, {"IPS","伊普斯维奇"}, {"LEE","利兹联"}, {"LIV","利物浦"},
        {"MAN","曼联"}, {"MNC","曼城"}, {"NEW","纽卡斯尔联"}, {"NFO","诺丁汉森林"},
        {"SUN","桑德兰"}, {"TOT","托特纳姆热刺"}
    };

    private readonly Func<string, string> download;
    private readonly Dictionary<string,byte[]> logos = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string,LeagueGame> schedule = new Dictionary<string,LeagueGame>();
    private DateTimeOffset nextSchedule;
    private readonly SportsLeague league;
    private readonly string teamRoute;

    internal PremierLeagueReader(Func<string,string> download = null,SportsTeam team=null)
    {
        this.download = download ?? (route => EspnLeagueFeed.Download(Source + route));
        league=SportsLeague.PremierLeague.WithTeam(team);
        teamRoute=team==null?ResultsRoute:"teams/"+team.Id.ToString(CultureInfo.InvariantCulture)+"/schedule";
    }

    internal static string TeamLabel(string code, string feedName)
    {
        string name;
        return !String.IsNullOrEmpty(code) && ClubNames.TryGetValue(code, out name)
            ? name : String.IsNullOrWhiteSpace(feedName) ? code : feedName;
    }

    internal LeagueSnapshot Read(DateTimeOffset now)
    {
        if (now >= nextSchedule)
        {
            var updated = new Dictionary<string,LeagueGame>();
            Merge(updated, EspnLeagueFeed.Parse(download(teamRoute+"?fixture=true"), league));
            Merge(updated, EspnLeagueFeed.Parse(download(teamRoute), league));
            schedule = updated;
            nextSchedule = now.AddHours(1);
        }

        LeagueGame matchday = null;
        foreach (var game in schedule.Values)
        {
            if ((!IsUpcoming(game) && game.State != "in") || !game.TimeValid ||
                game.Start < now.AddHours(-4) || game.Start > now.AddMinutes(5)) continue;
            if (matchday == null || game.Start > matchday.Start) matchday = game;
        }
        if (matchday != null)
        {
            string day = matchday.Start.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            Merge(schedule, EspnLeagueFeed.Parse(download("scoreboard?dates=" + day), league));
        }

        LeagueGame live = null, previous = null, next = null;
        foreach (var game in schedule.Values)
        {
            if (game.State == "in" && game.Start >= now.AddHours(-4) && (live == null || game.Start > live.Start))
                live = game;
            if (game.IsFinal && game.Start <= now && (previous == null || game.Start > previous.Start))
                previous = game;
            if (IsUpcoming(game) && (game.Start >= now || !game.TimeValid || (matchday != null && game.Id == matchday.Id)) &&
                (next == null || Precedes(game, next))) next = game;
        }

        LeagueGame firstRow = live ?? previous;
        return new LeagueSnapshot
        {
            League = league,
            Updated = now,
            Today = firstRow,
            Next = next,
            Previous = previous,
            TrackedLogo = Logo(league.TrackedCode),
            TodayOpponentLogo = firstRow == null ? null : Logo(firstRow.Opponent),
            NextOpponentLogo = next == null ? null : Logo(next.Opponent),
            PreviousOpponentLogo = previous == null ? null : Logo(previous.Opponent)
        };
    }

    private static bool Precedes(LeagueGame candidate, LeagueGame current)
    {
        if (candidate.TimeValid != current.TimeValid) return candidate.TimeValid;
        return candidate.Start < current.Start;
    }

    private static bool IsUpcoming(LeagueGame game)
    {
        return game.State == "pre" && (String.IsNullOrEmpty(game.Status) || game.Status == "STATUS_SCHEDULED");
    }

    private static void Merge(Dictionary<string,LeagueGame> matches, List<LeagueGame> incoming)
    {
        foreach (var game in incoming)
        {
            if (!game.HasTrackedTeam || String.IsNullOrEmpty(game.Id)) continue;
            LeagueGame saved;
            if (matches.TryGetValue(game.Id, out saved) && (saved.IsFinal || saved.State == "in") && game.State == "pre") continue;
            if (saved != null && saved.IsFinal && game.State == "in") continue;
            matches[game.Id] = game;
        }
    }

    internal byte[] Logo(string code)
    {
        byte[] logo;
        if (logos.TryGetValue(code, out logo)) return logo;
        using (Stream stream = typeof(PremierLeagueReader).Assembly.GetManifestResourceStream(
            "RemainingMonitor.PremierLeagueLogos." + code.ToLowerInvariant() + ".png"))
        {
            if (stream == null) return null;
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                logo = buffer.ToArray();
            }
        }
        logos[code] = logo;
        return logo;
    }
}

internal sealed class PremierLeagueDataSource : IDataSource<LeagueSnapshot>
{
    private readonly Func<DateTimeOffset, LeagueSnapshot> read;
    private readonly IncidentHistory incidents;
    private readonly SportsLeague league;
    private readonly SportsScheduleCache cache;

    internal PremierLeagueDataSource(IncidentHistory incidents, Func<DateTimeOffset, LeagueSnapshot> read = null,SportsTeam team=null,string cacheFile=null)
    {
        this.incidents = incidents;
        this.read = read ?? new PremierLeagueReader(null,team).Read;
        league=SportsLeague.PremierLeague.WithTeam(team);
        if(cacheFile!=null)cache=new SportsScheduleCache(cacheFile,league,new PremierLeagueReader(null,team).Logo);
    }

    internal LeagueSnapshot LoadRecent() { return cache==null?null:cache.Load(DateTimeOffset.UtcNow); }

    private readonly MatchRefresh cadence=new MatchRefresh();
    public SourceRead<LeagueSnapshot> Read(DateTimeOffset now)
    {
        try
        {
            var result = read(now);
            int refreshAfter = cadence.After(result,now);
            return new SourceRead<LeagueSnapshot>(result, result.Error, refreshAfter);
        }
        catch (Exception error)
        {
            return new SourceRead<LeagueSnapshot>(null, error.GetType().Name + ": " + error.Message, 60);
        }
    }

    public LeagueSnapshot Retain(LeagueSnapshot previous, string error, bool pending)
    {
        return LeagueSnapshot.Recent(previous, error, pending, league);
    }

    internal void Record(LeagueSnapshot current, string error, DateTime now)
    {
        EspnLeagueFeed.Record(current, error, now, incidents, IncidentKind.PremierLeagueRead, "premier-league-status.txt");
        if(cache!=null&&error==null)cache.Save(current);
    }
}
