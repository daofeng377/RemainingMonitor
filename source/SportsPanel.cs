using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal struct SportsStripStatus
{
    internal int LiveCount;
    internal bool Interrupted;
    internal string Hint
    {
        get
        {
            if (LiveCount==0) return Interrupted?"赛况更新中断":"";
            return LiveCount+" 场进行中"+(Interrupted?" · 部分赛况更新中断":"");
        }
    }

    internal static SportsStripStatus Read(LeagueSnapshot nba,LeagueSnapshot football,bool offline,DateTimeOffset now)
    {
        var status=new SportsStripStatus();
        if (offline) { status.Interrupted=true;return status; }
        status.Include(nba,now);
        status.Include(football,now);
        return status;
    }

    private void Include(LeagueSnapshot snapshot,DateTimeOffset now)
    {
        if (snapshot==null || snapshot.Pending) return;
        // Match the dashboard's followed game. Recommended games are not additional subscriptions.
        bool live=SportsRow.Lead(snapshot).Live;
        double age=(now-snapshot.Updated).TotalSeconds;
        // Same grace as the health check: two refresh intervals plus 30 seconds.
        if (snapshot.Error!=null || age < -60 || age>(live?90:630))
        {
            Interrupted=true;
            return;
        }
        if (live) LiveCount++;
    }
}

internal sealed class SportsRow
{
    internal LeagueSnapshot Snapshot;
    internal LeagueGame Game;
    internal byte[] OpponentLogo;
    internal bool Live { get { return !Snapshot.Pending && Snapshot.Error == null && Game != null && Game.State == "in"; } }
    internal bool Dated { get { return Game != null && Game.State == "pre" && Game.TimeValid; } }

    internal static List<SportsRow> Overview(params LeagueSnapshot[] snapshots)
    {
        var rows = new List<SportsRow>(snapshots.Length);
        foreach (var snapshot in snapshots) rows.Add(Lead(snapshot));
        rows.Sort(delegate(SportsRow a, SportsRow b)
        {
            int priority = b.Live.CompareTo(a.Live);
            if (priority == 0) priority = b.Dated.CompareTo(a.Dated);
            if (priority == 0 && (a.Live || a.Dated)) priority = a.Game.Start.CompareTo(b.Game.Start);
            return priority == 0 ? String.CompareOrdinal(a.Snapshot.League.Name, b.Snapshot.League.Name) : priority;
        });
        return rows;
    }

    internal static List<SportsRow> KeepOrder(List<SportsRow> ordered,List<SportsRow> previous)
    {
        var stable=new List<SportsRow>(ordered.Count);
        foreach(var old in previous)
        {
            var current=ordered.Find(row=>row.Snapshot.League.Name==old.Snapshot.League.Name&&
                row.Snapshot.League.TrackedCode==old.Snapshot.League.TrackedCode);
            if(current!=null&&!stable.Contains(current))stable.Add(current);
        }
        foreach(var row in ordered)if(!stable.Contains(row))stable.Add(row);
        return stable;
    }

    internal static SportsRow Lead(LeagueSnapshot snapshot)
    {
        var today=snapshot.Today;
        var game=snapshot.Next??today;
        if(today!=null&&snapshot.Error==null&&today.State=="in")game=today;
        else if(today!=null&&today.State=="pre"&&today.TimeValid&&game!=null&&game.State!="in"&&
            (game.State!="pre"||!game.TimeValid||today.Start<game.Start))game=today;
        return new SportsRow { Snapshot = snapshot, Game = game, OpponentLogo = game == snapshot.Next ? snapshot.NextOpponentLogo : snapshot.TodayOpponentLogo };
    }

    internal static List<SportsRow> Detail(LeagueSnapshot snapshot)
    {
        var top = Lead(snapshot);
        var previous = snapshot.Previous ?? (snapshot.Today != null && snapshot.Today.State == "post" ? snapshot.Today : null);
        if (top.Game == previous) top = new SportsRow { Snapshot = snapshot };
        return new List<SportsRow> { top, new SportsRow { Snapshot = snapshot, Game = previous, OpponentLogo = snapshot.PreviousOpponentLogo ?? snapshot.TodayOpponentLogo } };
    }

    internal string Hint
    {
        get
        {
            if (Game == null) return Snapshot.League.TrackedName + " · " + EmptyLabel(false);
            var label=Snapshot.League.TeamLabel(Snapshot.League.TrackedCode, null) + " × " + Game.TeamLabel(Game.Opponent);
            return Snapshot.Error==null?label:label+" · 最近记录";
        }
    }

    internal string EmptyLabel(bool past)
    {
        if(past)return "暂无赛果";
        if(Snapshot.Pending)return "获取中";
        if(Snapshot.Error!=null)return Snapshot.Error=="网络已断开"?"网络断开":"更新失败";
        return "暂无赛程";
    }
}

internal struct SportsListLayout
{
    internal const int VisibleRows = 2;
    internal readonly RectangleF Bounds, Track, Thumb;
    internal readonly int First, Maximum;

    internal SportsListLayout(RectangleF bounds, int count, int first)
    {
        Bounds = bounds;
        Maximum = Math.Max(0, count - VisibleRows);
        First = Math.Max(0, Math.Min(Maximum, first));
        Track = Maximum == 0 ? RectangleF.Empty : new RectangleF(bounds.Right-6, bounds.Top+1, 6, bounds.Height-2);
        float height = Maximum == 0 ? 0 : Math.Min(Track.Height, Math.Max(12, Track.Height * VisibleRows / count));
        Thumb = Maximum == 0 ? RectangleF.Empty :
            new RectangleF(Track.Left, Track.Top + (Track.Height-height)*First/Maximum, Track.Width, height);
    }

    internal RectangleF Row(int visible)
    {
        float height = Bounds.Height / VisibleRows;
        return new RectangleF(Bounds.Left, Bounds.Top+visible*height, Bounds.Width-(Maximum>0?10:0), height);
    }

    internal int At(float position)
    {
        if (Maximum == 0 || Track.Height == Thumb.Height) return 0;
        return Math.Max(0, Math.Min(Maximum, (int)Math.Round((position-Track.Top)*Maximum/(Track.Height-Thumb.Height))));
    }
}

internal sealed partial class BatteryWidget
{
    private readonly ScheduledDataSource<LeagueSnapshot> footballSportsSource;
    private SportsStripStatus sportsStrip;

    private bool UpdateSportsStrip(DateTime now)
    {
        if (!SportsShortcutAvailable) return false;
        var state=SportsStripStatus.Read(sportsSource.Enabled?sports:null,
            footballSportsSource.Enabled?FootballSports:null,
            networkUnavailable&&(sportsSource.Enabled||footballSportsSource.Enabled),now);
        if (state.LiveCount==sportsStrip.LiveCount && state.Interrupted==sportsStrip.Interrupted) return false;
        sportsStrip=state;
        return true;
    }
    private readonly SportsRoster sportsRoster;
    private SportsOptions sportsOptions;
    private List<SportsRow> shownSports = new List<SportsRow>();
    private List<SportsRow> overviewSports = new List<SportsRow>();
    private SportsListLayout sportsLayout;
    private SportsLeague sportsDetail;
    private int sportsFirst;
    private float sportsScrollGrab = float.NaN;

    private LeagueSnapshot FootballSports
    { get { return footballSportsSource == null ? null : footballSportsSource.Current; } }

    private string SportsCacheFile(bool football)
    {
        if(!pollingEnabled||PortablePreview.Active)return null;
        return PortablePreview.DataFile(football?"premier-league-schedule-cache.json":"nba-schedule-cache.json");
    }

    private LeagueSnapshot SportsWaiting(bool football)
    {
        var league=football?SportsLeague.PremierLeague:SportsLeague.Nba;
        var team=sportsRoster.Preferred(football,football?sportsOptions.FootballTeam:sportsOptions.NbaTeam);
        return new LeagueSnapshot { League=league.WithTeam(team), Pending=!networkUnavailable,
            Error=networkUnavailable?"网络已断开":null };
    }

    private void PaintSportsList(Graphics g, RectangleF bounds)
    {
        var nba = sports ?? SportsWaiting(false);
        var football = FootballSports ?? SportsWaiting(true);
        if(sportsDetail==null)
        {
            var active=new List<LeagueSnapshot>(2);
            if(sportsSource.Enabled)active.Add(nba);
            if(footballSportsSource.Enabled)active.Add(football);
            var ordered=SportsRow.Overview(active.ToArray());
            overviewSports=sportsFirst>0||!float.IsNaN(sportsScrollGrab)?SportsRow.KeepOrder(ordered,overviewSports):ordered;
            shownSports=overviewSports;
        }
        else shownSports=SportsRow.Detail(sportsDetail.IsFootball?football:nba);
        sportsLayout = new SportsListLayout(bounds,shownSports.Count,sportsDetail==null?sportsFirst:0);
        if (sportsDetail == null) sportsFirst = sportsLayout.First;
        sportsBadges.Clear();
        for (int i=0;i<SportsListLayout.VisibleRows && sportsLayout.First+i<shownSports.Count;i++)
            PaintSportsRow(g,shownSports[sportsLayout.First+i],sportsLayout.Row(i),sportsLayout.First+i,dark,sportsDetail!=null,sportsBadges);
        if(shownSports.Count==0)
        {
            using(var font=Typography.Text(9))
            using(var brush=new SolidBrush(VisualStyle.SecondaryText(dark)))
                g.DrawString("赛事已关闭",font,brush,new PointF(bounds.Left+2,bounds.Top+6));
        }

        if (!sportsLayout.Track.IsEmpty)
        {
            using(var track = new SolidBrush(dark?Color.FromArgb(60,77,100):Color.FromArgb(216,226,238)))
            using(var thumb = new SolidBrush(dark?Color.FromArgb(141,165,194):Color.FromArgb(99,126,158)))
            {
                g.FillRectangle(track,sportsLayout.Track);
                g.FillRectangle(thumb,sportsLayout.Thumb);
            }
        }
    }

    internal static void PaintSportsRow(Graphics g,SportsRow row,RectangleF bounds,int index,bool dark,
        bool details=false,List<WidgetTarget> targets=null)
    {
        Color ink = row.Live ? (dark?Color.FromArgb(111,231,196):Color.FromArgb(8,107,76)) :
            (dark?Color.FromArgb(160,169,181):Color.FromArgb(89,100,114));
        bool score = row.Game != null && (row.Live || row.Game.State=="post") && row.Game.HasFinalScore;
        bool timed=row.Game!=null&&row.Game.TimeValid&&(row.Dated||row.Game.State=="in");
        string value = score ? row.Game.TrackedScore : timed ? row.Game.Beijing.ToString("HH:mm") :
            row.Game==null ? row.EmptyLabel(details&&index>0) : row.Game.State=="pre" ? "时间待定" : "最近记录";
        string context = row.Live && row.Game != null ? LeagueDrawing.GameClock(row.Game) :
            row.Game != null && row.Game.TimeValid ? row.Game.Beijing.ToString("M/d")+(row.Snapshot.Error!=null?" 最近":row.Dated?" 北京":" 上场") : "";
        using(var main=Typography.Text(8.2f))
        using(var small=Typography.Text(9.5f))
        using(var number=Typography.Number(13))
        using(var brush=new SolidBrush(ink))
        using(var align=new StringFormat {FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
        {
            // The back control occupies the same reserved gutter in both views.
            // Narrow rows (a scrollbar) spend the gap first, never the crest size.
            float right=bounds.Right-2,width=67,numberLeft=right-width;
            float start=bounds.Left+13, gap=Math.Max(6,Math.Min(16,numberLeft-start-46-3));
            var crest=new RectangleF(start,bounds.Top+(bounds.Height-23)/2,23,23);
            if (details)
            {
                var back = new RectangleF(bounds.Left,bounds.Top,13,bounds.Height);
                if (index==0) DockDrawing.ChartLabel(g,"‹",number,brush,back);
                if(targets!=null)targets.Add(new WidgetTarget { Action=WidgetAction.SportsBack, Bounds=back, Hint="返回赛事列表" });
            }
            LeagueDrawing.DrawLogo(g,row.Snapshot.TrackedLogo,crest,ink,!row.Live);
            if(row.Game!=null)
            {
                var opponent=new RectangleF(crest.Right+gap,crest.Top,23,23);
                DockDrawing.ChartLabel(g,"×",small,brush,new RectangleF(crest.Right,crest.Top,gap,23));
                LeagueDrawing.DrawLogo(g,row.OpponentLogo,opponent,ink,!row.Live);
                if(targets!=null)
                {
                    var action=details?WidgetAction.None:WidgetAction.SportsDetail;
                    targets.Add(new WidgetTarget { Action=action,Index=index,Bounds=crest,Hint=row.Snapshot.League.TeamLabel(row.Snapshot.League.TrackedCode,null),ShowTooltip=true });
                    targets.Add(new WidgetTarget { Action=action,Index=index,Bounds=opponent,Hint=row.Game.TeamLabel(row.Game.Opponent),ShowTooltip=true });
                }
            }
            else if(!details && numberLeft>crest.Right+4)
                g.DrawString(row.Snapshot.League.TrackedName,main,brush,new RectangleF(crest.Right+3,bounds.Top+6,numberLeft-crest.Right-3,15),align);
            if(!details && targets!=null)targets.Add(new WidgetTarget { Action=WidgetAction.SportsDetail, Bounds=bounds, Index=index, Hint=row.Hint });
            align.Alignment=StringAlignment.Far;
            g.DrawString(value,score||timed?number:small,brush,new RectangleF(numberLeft,bounds.Top,width,17),align);
            Drawing.PaintFitValue(g,context,small,brush,new RectangleF(numberLeft,bounds.Top+15,width,12),StringAlignment.Far,StringAlignment.Center);
        }
    }

    private bool SportsPanelContains(PointF point)
    { return SportsLeague.Dual && (!dockEnabled || dockExpanded) && displayItems.Shows(DisplayItem.Nba) && sportsLayout.Bounds.Contains(point); }

    private bool ScrollSports(MouseEventArgs e)
    {
        if (!SportsPanelContains(WidgetLayout.Logical(e.Location,scale))) return false;
        if (sportsLayout.Maximum>0 && e.Delta!=0) MoveSportsScroll(sportsLayout.First+(e.Delta<0?1:-1));
        return true;
    }

    private bool BeginSportsScroll(PointF point)
    {
        if (!SportsPanelContains(point) || !sportsLayout.Track.Contains(point)) return false;
        sportsScrollGrab = sportsLayout.Thumb.Contains(point) ? point.Y-sportsLayout.Thumb.Top : sportsLayout.Thumb.Height/2;
        Capture=true;
        MoveSportsScroll(sportsLayout.At(point.Y-sportsScrollGrab));
        return true;
    }

    private void MoveSportsScroll(int first)
    {
        first=Math.Max(0,Math.Min(sportsLayout.Maximum,first));
        if (first==sportsFirst) return;
        sportsFirst=first;
        ClearHoverTarget();
        RenderWidget();
    }

    private bool SportsShortcutAvailable
    { get { return SportsLeague.Dual&&!PortablePreview.Active; } }

    private bool SportsShortcutAt(Point point)
    {
        if(!SportsShortcutAvailable||!dockEnabled||dockExpanded||StripSorting||ShowStripRemoval||dragging)return false;
        int index=Array.IndexOf(displayItems.CompactItems,DisplayItem.Nba);
        return index>=0&&CompactLayout().Slot(index).Contains(WidgetLayout.Logical(point,scale));
    }

    private void OpenSportsSettings()
    {
        if(settingsOpen||dataStatusOpen)return;
        OpenSportsSettings(this);
    }

    private void OpenSportsSettings(IWin32Window owner)
    {
        if(!SportsShortcutAvailable||IsDisposed||Disposing)return;
        bool alreadyInSettings=settingsOpen;
        settingsOpen=true;
        dragCandidate=compactClickPending=false;
        UpdateHoverPolling();
        try
        {
            using(var dialog=new SportsSettingsDialog(sportsRoster,sportsOptions,dark))
                if(dialog.ShowDialog(owner)==DialogResult.OK&&!IsDisposed)
                    ApplySportsOptions(dialog.Result,owner);
        }
        finally
        {
            settingsOpen=alreadyInSettings;
            hoverSince=leaveSince=DateTime.MinValue;
            UpdateHoverPolling();
        }
    }

    private void ApplySportsOptions(SportsOptions next,IWin32Window owner)
    {
        var previous=sportsOptions;
        if(previous.SettingsText()==next.SettingsText())return;
        sportsOptions=next;
        SaveSettings();
        if(settingsError.Length>0)
        {
            sportsOptions=previous;
            MessageBox.Show(owner,settingsError,"赛事设置",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        if(previous.NbaEnabled!=next.NbaEnabled||previous.NbaTeam!=next.NbaTeam)
        {
            var provider=new NbaDataSource(incidentHistory,null,sportsRoster.Preferred(false,next.NbaTeam),SportsCacheFile(false));
            sportsSource.Configure(provider,next.NbaEnabled,WatchSports&&next.NbaEnabled?provider.LoadRecent():null,provider.Record);
        }
        if(previous.FootballEnabled!=next.FootballEnabled||previous.FootballTeam!=next.FootballTeam)
        {
            var provider=new PremierLeagueDataSource(incidentHistory,null,sportsRoster.Preferred(true,next.FootballTeam),SportsCacheFile(true));
            footballSportsSource.Configure(provider,next.FootballEnabled,WatchSports&&next.FootballEnabled?provider.LoadRecent():null,provider.Record);
        }
        sportsDetail=null;sportsFirst=0;overviewSports.Clear();
        if(pollingEnabled&&!suspended)sourceScheduler.Refresh(DateTime.UtcNow,false,networkUnavailable);
        ApplyAppearance();
    }
}
