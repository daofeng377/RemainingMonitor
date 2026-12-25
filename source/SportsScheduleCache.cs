using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class SportsScheduleCache
{
    private sealed class Record
    {
        public string Team { get; set; }
        public long ObservedUtc { get; set; }
        public MatchPair Games { get; set; }
    }

    private sealed class MatchPair
    {
        public Match Previous { get; set; }
        public Match Next { get; set; }
    }

    private sealed class Match
    {
        public string Id { get; set; }
        public string Home { get; set; }
        public string Away { get; set; }
        public string HomeName { get; set; }
        public string AwayName { get; set; }
        public string HomeScore { get; set; }
        public string AwayScore { get; set; }
        public string Status { get; set; }
        public bool TimeValid { get; set; }
        public long StartUtc { get; set; }

        internal static Match From(LeagueGame game)
        {
            if (game == null) return null;
            return new Match
            {
                Id = game.Id, Home = game.Home, Away = game.Away, HomeName = game.HomeName, AwayName = game.AwayName,
                HomeScore = game.HomeScore, AwayScore = game.AwayScore, Status = game.Status,
                TimeValid = game.TimeValid, StartUtc = game.Start.UtcDateTime.Ticks
            };
        }

        internal LeagueGame ToGame(SportsLeague league, string state)
        {
            var match = new LeagueGame
            {
                Id = Id, League = league, Home = Home, Away = Away, HomeName = HomeName, AwayName = AwayName,
                HomeScore = HomeScore, AwayScore = AwayScore, State = state, Status = Status,
                TimeValid = TimeValid, Start = new DateTimeOffset(StartUtc, TimeSpan.Zero)
            };
            return match.Start.Year >= 2000 && match.HasTrackedTeam && !String.IsNullOrEmpty(match.Opponent) &&
                match.Home != match.Away ? match : null;
        }
    }

    private readonly string file;
    private readonly SportsLeague league;
    private readonly Func<string,byte[]> logo;
    private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 16384 };
    private string savedGames;
    private DateTimeOffset savedTime;

    internal SportsScheduleCache(string file, SportsLeague league, Func<string,byte[]> logo)
    {
        this.file = file;
        this.league = league;
        this.logo = logo;
    }

    internal LeagueSnapshot Load(DateTimeOffset now)
    {
        try
        {
            if (new FileInfo(file).Length > serializer.MaxJsonLength) return null;
            var record = serializer.Deserialize<Record>(File.ReadAllText(file));
            if (record == null || record.Team != league.TrackedCode || record.Games == null) return null;
            var observed = new DateTimeOffset(record.ObservedUtc, TimeSpan.Zero);
            if (observed < now.AddDays(-7) || observed > now.AddMinutes(1)) return null;
            var previous = record.Games.Previous == null ? null : record.Games.Previous.ToGame(league, "post");
            if (previous != null && (!previous.IsFinal || previous.Start > now)) previous = null;
            var next = record.Games.Next == null ? null : record.Games.Next.ToGame(league, "pre");
            if (next != null && next.TimeValid && next.Start < now) next = null;
            savedTime = observed;
            savedGames = serializer.Serialize(record.Games);
            return new LeagueSnapshot
            {
                League = league, Updated = observed, Pending = true, Error = "等待重新获取",
                Today = previous, Previous = previous, Next = next, TrackedLogo = logo(league.TrackedCode),
                TodayOpponentLogo = previous == null ? null : logo(previous.Opponent),
                NextOpponentLogo = next == null ? null : logo(next.Opponent),
                PreviousOpponentLogo = previous == null ? null : logo(previous.Opponent)
            };
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (OverflowException) { return null; }
    }

    internal void Save(LeagueSnapshot snapshot)
    {
        if (snapshot == null || snapshot.Error != null || snapshot.Pending ||
            snapshot.League.TrackedCode != league.TrackedCode || snapshot.Updated.Year < 2000) return;
        var previous = snapshot.Previous ?? snapshot.Today;
        var next = snapshot.Next ?? snapshot.Today;
        var record = new Record
        {
            Team = league.TrackedCode, ObservedUtc = snapshot.Updated.UtcDateTime.Ticks,
            Games = new MatchPair
            {
                Previous = previous != null && previous.IsFinal ? Match.From(previous) : null,
                Next = next != null && next.State == "pre" ? Match.From(next) : null
            }
        };
        string temp = file + ".tmp";
        try
        {
            string games = serializer.Serialize(record.Games);
            if (games == savedGames && snapshot.Updated - savedTime < TimeSpan.FromHours(1)) return;
            File.WriteAllText(temp, serializer.Serialize(record), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
            savedTime = snapshot.Updated;
            savedGames = games;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
