using System;
using System.Drawing;
using System.Collections.Generic;
using System.Drawing.Drawing2D;
using System.Globalization;

internal sealed class WeekResetEvent
{
    public long From,Observed,At,PeriodStart;
    public bool Scheduled,Suspected;
    internal bool Valid(long observed)
    {return From>0 && From<Observed && Observed==observed && At>=From && At<=Observed && (PeriodStart==0 || (PeriodStart>=From && PeriodStart<=Observed));}
    internal bool UncertainDay {get {return !Scheduled && WeeklyView.DayStart(From)!=WeeklyView.DayStart(Observed);}}
    internal bool SameRecord(WeekResetEvent other)
    {return other!=null && From==other.From && Observed==other.Observed && At==other.At && PeriodStart==other.PeriodStart && Scheduled==other.Scheduled && Suspected==other.Suspected;}
    internal bool Dotted {get {return UncertainDay || Suspected;}}
    internal string MarkerMeaning
    {get {return UncertainDay && Suspected?"虚线：日期、事件均待确认":Suspected?"虚线：事件待确认":UncertainDay?"虚线：日期待确认":"实线：日期可归属";}}
    internal static WeekResetEvent Detect(UsagePoint a,UsagePoint b)
    {
        if(a==null || b==null || a.Time<=0 || b.Time<=a.Time || !a.Week.HasValue || !b.Week.HasValue ||
            Double.IsNaN(a.Week.Value) || Double.IsNaN(b.Week.Value) ||
            a.Week.Value<0 || a.Week.Value>100 || b.Week.Value<0 || b.Week.Value>100)return null;
        bool changed=a.WeekReset>0 && b.WeekReset>a.WeekReset+5;
        bool rose=b.Week.Value>a.Week.Value+.01;
        bool crossed=a.WeekReset>a.Time && a.WeekReset<=b.Time;
        bool restored=!changed && a.Week.Value<99 && b.Week.Value>=99.5 && rose;
        if(!(changed && (rose || crossed)) && !restored)return null;
        long nominal=b.WeekReset-604800;
        bool scheduled=changed && crossed && Math.Abs(nominal-a.WeekReset)<=5 && WeeklyView.DayStart(nominal)==WeeklyView.DayStart(a.WeekReset);
        var result=new WeekResetEvent {From=a.Time,Observed=b.Time,At=scheduled?a.WeekReset:b.Time,
            Scheduled=scheduled,Suspected=restored};
        if(nominal>=a.Time && nominal<=b.Time)result.PeriodStart=nominal;
        return result;
    }
    internal bool BelongsTo(long day)
    {return UncertainDay?From<day+86400 && Observed>=day:At>=day && At<day+86400;}
    private string Clock(long at,bool full)
    {return DockDrawing.BeijingTime(at).ToString(full?"M/d HH:mm:ss":"HH:mm:ss",CultureInfo.InvariantCulture);}
    internal string[] ObservationLines()
    {
        string first=Scheduled?"计划时刻 "+Clock(At,true):
            Suspected?"额度恢复，周期未变（事件待确认）":
            PeriodStart>0?"周期起点(推算) "+Clock(PeriodStart,true):
            "首次发现 "+Clock(Observed,true);
        bool full=WeeklyView.DayStart(From)!=WeeklyView.DayStart(Observed);
        string second=(UncertainDay?"日期待确认 · ":"")+"观测区间 "+Clock(From,full)+" — "+Clock(Observed,full);
        return new string[]{first,second};
    }
    internal string[] Lines(int index,int total)
    {
        string[] observation=ObservationLines();
        string prefix="重置"+(total>1?" "+(index+1)+"/"+total:"");
        observation[0]=prefix+(Suspected?"待确认":"")+" · "+observation[0];return observation;
    }
}
internal sealed class WeeklyDay
{
    internal long Start,End;
    internal double? Used,Tokens;
    internal ObservationCoverage Coverage;
    internal string QuotaLabel {get{return Used.HasValue?Used.Value.ToString("0.#",CultureInfo.InvariantCulture)+"%"+(Coverage.Complete?"":"*"):"--";}}
    internal readonly List<WeekResetEvent> Resets=new List<WeekResetEvent>();
}
internal sealed class WeeklyView
{
    internal readonly WeeklyDay[] Days=new WeeklyDay[7];
    internal readonly List<WeekResetEvent> ResetRecords=new List<WeekResetEvent>();
    internal long CycleStart,CycleEnd,AsOf;
    internal double? CycleUsed,CycleDailyUsed,CycleTokens,CycleDailyTokens,ObservedUsed,ObservedTokens;
    internal double CycleDays;
    internal static long DayStart(long now)
    {return (now+8*3600)/86400*86400-8*3600;}
    internal static double? CoveredTokens(TokenSnapshot tokens,long start,long end)
    {
        if(tokens==null)return null;
        end=Math.Min(end,tokens.CoveredUntil);
        return end<=start?null:tokens.SumCovered(start,end);
    }
    internal static WeeklyView Create(UsageHistory history,TokenSnapshot tokens,UsageSnapshot snapshot,long now)
    {
        var view=new WeeklyView();
        long first=DayStart(now)-6*86400;
        double observed=0;bool any=false;
        for(int i=0;i<7;i++)
        {
            long start=first+i*86400,end=Math.Min(start+86400,now);
            ObservationCoverage coverage=ObservationCoverage.Read(history,true,start,end);
            double? used=coverage.Used;
            view.Days[i]=new WeeklyDay {Start=start,End=start+86400,Used=used,
                Coverage=coverage,Tokens=CoveredTokens(tokens,start,Math.Min(start+86400,now+1))};
            if(used.HasValue){observed+=used.Value;any=true;}
        }
        for(int i=0;i<history.Points.Count;i++)
        {
            UsagePoint point=history.Points[i];
            if(point.Time>now)continue;
            WeekResetEvent reset=point.WeekResetEvent;
            if(reset==null || !reset.Valid(point.Time))reset=i>0?WeekResetEvent.Detect(history.Points[i-1],point):null;
            if(reset==null)continue;
            bool visible=false;
            foreach(WeeklyDay day in view.Days)if(reset.BelongsTo(day.Start))
            {
                visible=true;
                if(!day.Resets.Exists(delegate(WeekResetEvent other){return reset.SameRecord(other);}))day.Resets.Add(reset);
            }
            if(visible&&!view.ResetRecords.Exists(delegate(WeekResetEvent other){return reset.SameRecord(other);}))view.ResetRecords.Add(reset);
        }
        view.ResetRecords.Sort(delegate(WeekResetEvent a,WeekResetEvent b){int order=a.Observed.CompareTo(b.Observed);return order!=0?order:a.From.CompareTo(b.From);});
        view.ObservedUsed=any?(double?)observed:null;
        view.ObservedTokens=CoveredTokens(tokens,first,now+1);
        UsageWindow window=snapshot==null?null:snapshot.Weekly;
        long at=snapshot==null?0:snapshot.QueriedAt;
        if(window==null || at<=0)
        {
            for(int i=history.Points.Count-1;i>=0;i--)
            {
                UsagePoint point=history.Points[i];
                if(point.Time>now || !point.Week.HasValue)continue;
                window=new UsageWindow {RemainingPercent=point.Week.Value,ResetsAt=point.WeekReset,WindowDurationMins=10080};
                at=point.Time;break;
            }
        }
        if(window!=null && at>0 && at<=now+60 && window.ResetsAt.HasValue &&
            window.RemainingPercent>=0 && window.RemainingPercent<=100 &&
            !Double.IsNaN(window.RemainingPercent))
        {
            long duration=(window.WindowDurationMins>0?window.WindowDurationMins:10080)*60L;
            long end=window.ResetsAt.Value,start=end-duration;
            // Use the quota snapshot's own timestamp, so cached daily averages do not drift.
            if(duration>0 && duration<=7*86400 && start<=at && end>at)
            {
                view.CycleStart=start;view.CycleEnd=end;view.AsOf=at;
                view.CycleUsed=100-window.RemainingPercent;
                view.CycleDays=Math.Max(1,(at-start)/86400.0);
                view.CycleDailyUsed=view.CycleUsed.Value/view.CycleDays;
                view.CycleTokens=CoveredTokens(tokens,start,at+1);
                if(view.CycleTokens.HasValue)view.CycleDailyTokens=view.CycleTokens.Value/view.CycleDays;
            }
        }
        return view;
    }
    internal List<string> ResetLines(int index)
    {
        var lines=new List<string>();
        if(index<0 || index>=7)return lines;
        List<WeekResetEvent> events=Days[index].Resets;
        for(int i=0;i<events.Count;i++)lines.AddRange(events[i].Lines(i,events.Count));
        return lines;
    }
    internal WeekResetEvent SelectedReset(int day,int offset)
    {
        if(day<0 || day>=Days.Length || Days[day].Resets.Count==0)return null;
        return Days[day].Resets[Math.Max(0,Math.Min(Days[day].Resets.Count-1,offset/2))];
    }
    internal int RecordNumber(WeekResetEvent reset)
    {return ResetRecords.FindIndex(delegate(WeekResetEvent other){return reset!=null&&reset.SameRecord(other);})+1;}
    internal bool RelatedDay(int day,WeekResetEvent reset)
    {return reset!=null&&day>=0&&day<Days.Length&&Days[day].Resets.Exists(delegate(WeekResetEvent other){return reset.SameRecord(other);});}
    internal static string CandidateDates(WeekResetEvent reset)
    {
        if(reset==null)return "";
        string from=DockDrawing.BeijingTime(reset.From).ToString("M/d",CultureInfo.InvariantCulture);
        string to=DockDrawing.BeijingTime(reset.Observed).ToString("M/d",CultureInfo.InvariantCulture);
        return from==to?from:from+"—"+to;
    }
    internal string ResetTitle(int day,int offset)
    {
        WeekResetEvent reset=SelectedReset(day,offset);
        if(day<0)return "重置标记 · 实线日期可归属 / 虚线待确认";
        if(reset==null)return "当天未观测到重置 · 不代表一定未发生";
        string paging=Days[day].Resets.Count>1?" · "+(Math.Max(0,Math.Min(Days[day].Resets.Count-1,offset/2))+1)+"/"+Days[day].Resets.Count+" 滚轮切换":"";
        return "记录"+RecordNumber(reset)+" · "+reset.MarkerMeaning+paging;
    }
    internal string ResetLink(int day,int offset)
    {
        WeekResetEvent reset=SelectedReset(day,offset);if(reset==null)return "";
        if(reset.UncertainDay)return "同一条观测记录 · "+CandidateDates(reset)+"为候选日期";
        if(reset.Suspected)return "额度恢复但周期未变 · 尚不能确认发生重置";
        if(reset.Scheduled)return "按计划日期归属 · 实际到账时刻仍以观测为界";
        return "日期可归属 · 具体时刻仍在观测区间内";
    }
    internal string Caption()
    {
        if(CycleStart<=0)return "近7天按日 · 仅已观测消耗，未记录时段留空";
        return "本轮 "+DockDrawing.BeijingTime(CycleStart).ToString("M/d",CultureInfo.InvariantCulture)+
            " — "+DockDrawing.BeijingTime(CycleEnd).ToString("M/d HH:mm",CultureInfo.InvariantCulture)+" 重置";
    }
    internal string Detail(int index)
    {
        if(index<0 || index>=7)return Caption();
        WeeklyDay day=Days[index];
        return DockDrawing.BeijingTime(day.Start).ToString("M/d",CultureInfo.InvariantCulture)+" · "+
            (day.Used.HasValue?(day.Coverage.Complete?"额度已覆盖 · ":"额度部分记录 · ")+day.Used.Value.ToString("0.#",CultureInfo.InvariantCulture)+"% 已观测":"额度未记录")+
            " · "+TokenSnapshot.Compact(day.Tokens)+" Token";
    }
}
internal static class WeeklyDrawing
{
    internal static int ExpandedHeight(UsageHistory history,int highlighted)
    {
        if(highlighted<0||highlighted>=7)return 448;
        return WeeklyView.Create(history,null,null,UsageHistory.Now()).ResetLines(highlighted).Count>0?504:463;
    }
    internal static bool CoverageAt(PointF point,int highlighted)
    {return WidgetLayout.CoverageAt(point,highlighted);}
    internal static int BarAt(PointF point)
    {
        return WidgetLayout.WeeklyColumn(point);
    }
    internal static int MarkerKinds(WeeklyDay day)
    {
        int kinds=0;
        foreach(WeekResetEvent reset in day.Resets)kinds|=reset.Dotted?2:1;
        return kinds;
    }
    private static Color Alpha(Color color,float value)
    {return Color.FromArgb((int)(255*value),color);}
    private static void Center(Graphics g,string text,Font font,Brush brush,RectangleF bounds)
    {
        using(var format=new StringFormat(StringFormat.GenericTypographic) {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.NoClip})
        {
            float measured=g.MeasureString(text,font,PointF.Empty,format).Width;
            GraphicsState state=g.Save();
            g.TranslateTransform(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
            g.ScaleTransform(measured>0?Math.Min(1,(bounds.Width-4)/measured):1,1);
            g.DrawString(text,font,brush,PointF.Empty,format);g.Restore(state);
        }
    }
    internal static void Paint(Graphics g,bool dark,UsageHistory history,TokenSnapshot tokens,UsageSnapshot snapshot,bool unavailable,int highlighted,long now,int resetOffset=0)
    {
        if(highlighted<0||highlighted>=7)highlighted=-1;
        WeeklyView view=WeeklyView.Create(history,tokens,snapshot,now);
        WeekResetEvent selectedReset=view.SelectedReset(highlighted,resetOffset);
        Color subtle=VisualStyle.SecondaryText(dark);
        Color accent=unavailable?subtle:VisualStyle.Highlight(dark);
        string[] names={"本轮已用",view.CycleUsed.HasValue && view.CycleDays<=1?"日均 · 按1天":"本轮日均","近7天观测"};
        double?[] values={view.CycleUsed,view.CycleDailyUsed,view.ObservedUsed};
        double?[] tokenValues={view.CycleTokens,view.CycleDailyTokens,view.ObservedTokens};
        using(Font body=Typography.Text(10.5f))
        using(SolidBrush muted=new SolidBrush(subtle))
        using(SolidBrush bright=new SolidBrush(accent))
        using(SolidBrush quiet=new SolidBrush(Alpha(subtle,.75f)))
        {
            for(int i=0;i<3;i++)
            {
                DashboardDrawing.UsageMetric(g,dark,i,unavailable,names[i],values[i],tokenValues[i],true);
            }
            string note="* 额度仅部分时段 · 下方为Token";
            if(tokens==null || tokens.Partial || !view.ObservedTokens.HasValue)note+=" · Token不全";
            if(tokens!=null && tokens.ReadAt>0 && (unavailable || !tokens.Available || now-tokens.ReadAt>300))
                note+=" · Token至"+DockDrawing.BeijingTime(tokens.ReadAt).ToString("M/d HH:mm",CultureInfo.InvariantCulture);
            if(PortablePreview.Active)note="柱高代表示例额度消耗";
            using(var small=Typography.Text(9))
                Center(g,note,small,muted,new RectangleF(20,274,360,14));
            float floor=343,pitch=360f/7;double maximum=1;
            foreach(WeeklyDay day in view.Days)if(day.Used.HasValue)maximum=Math.Max(maximum,day.Used.Value);
            using(var grid=new Pen(Alpha(subtle,.18f),1))g.DrawLine(grid,20,floor,380,floor);
            using(var guide=new Pen(Alpha(subtle,.08f),.7f))g.DrawLine(guide,20,floor-18,380,floor-18);
            for(int i=0;i<7;i++)
            {
                WeeklyDay day=view.Days[i];float x=20+i*pitch;
                bool related=view.RelatedDay(i,selectedReset);
                bool consumed=day.Used.HasValue && day.Used.Value>0;
                bool active=consumed && !unavailable;
                if(i==highlighted)using(var fill=new SolidBrush(Alpha(accent,.12f)))
                    using(var shape=Drawing.Rounded(new RectangleF(x+2,295,pitch-4,79),5))g.FillPath(fill,shape);
                float h=day.Used.HasValue?(float)(day.Used.Value/maximum*36):0;
                RectangleF bar=new RectangleF(x+(pitch-28)/2,floor-Math.Max(2,h),28,Math.Max(2,h));
                if(consumed)VisualStyle.Bar(g,bar,dark,true,unavailable);
                else if(day.Used.HasValue)using(var fill=new SolidBrush(Alpha(subtle,.35f)))g.FillRectangle(fill,bar);
                else if(day.Start<now)
                {
                    DockDrawing.MissingBar(g,subtle,bar.Left,floor,bar.Width);
                    h=16;
                }
                using(var number=active?Typography.Latin(12,true):Typography.Latin(9.5f))
                    Center(g,day.QuotaLabel,
                        number,consumed?bright:quiet,new RectangleF(x,floor-Math.Max(2,h)-17,pitch,15));
                if(!PortablePreview.Active)
                using(var tokenFont=active?Typography.Latin(10.5f,true):Typography.Latin(9))
                    Center(g,TokenSnapshot.Compact(day.Tokens),tokenFont,consumed?bright:quiet,new RectangleF(x,346,pitch,13));
                bool resetDay=day.Resets.Count>0;
                int markerKinds=MarkerKinds(day);
                if(related)
                {
                    Color linked=dark?Color.FromArgb(255,199,103):Color.FromArgb(163,96,15);
                    using(var fill=new SolidBrush(Alpha(linked,.15f)))
                    using(var shape=Drawing.Rounded(new RectangleF(x+1,360,pitch-2,15),3))g.FillPath(fill,shape);
                }
                using(var dateFont=active?Typography.Latin(11.5f,true):Typography.Latin(9.5f))
                    Center(g,DockDrawing.BeijingTime(day.Start).ToString("M/d",CultureInfo.InvariantCulture),
                        dateFont,consumed || resetDay?bright:quiet,new RectangleF(x,361,pitch-(markerKinds==3?22:resetDay?12:0),13));
                if(resetDay)
                {
                    Color mark=unavailable?subtle:dark?Color.FromArgb(255,199,103):Color.FromArgb(163,96,15);
                    if((markerKinds&1)!=0)PaintResetMarker(g,new RectangleF(x+pitch-(markerKinds==3?21:11),362,8,8),mark,false);
                    if((markerKinds&2)!=0)PaintResetMarker(g,new RectangleF(x+pitch-11,362,8,8),mark,true);
                }
            }
            int firstLinked=-1,lastLinked=-1;
            for(int i=0;i<7;i++)if(view.RelatedDay(i,selectedReset)){if(firstLinked<0)firstLinked=i;lastLinked=i;}
            if(lastLinked>firstLinked)
            {
                Color link=dark?Color.FromArgb(255,199,103):Color.FromArgb(163,96,15);
                float from=20+firstLinked*pitch+4,to=20+(lastLinked+1)*pitch-4;
                using(var pen=new Pen(Alpha(link,.8f),1))
                {g.DrawLine(pen,from,375,to,375);g.DrawLine(pen,from,373,from,375);g.DrawLine(pen,to,373,to,375);}
            }
            using(var footer=Typography.Text(9.5f))
                Center(g,highlighted>=0?view.Detail(highlighted):view.Caption(),footer,muted,new RectangleF(20,377,360,12));
            int extra=highlighted>=0?15:0;
            if(highlighted>=0)using(var coverageFont=Typography.Text(9.5f))Center(g,view.Days[highlighted].Coverage.Summary(),coverageFont,muted,new RectangleF(20,392,360,12));
            using(var line=new Pen(Alpha(subtle,.15f),.7f))g.DrawLine(line,20,390+extra,380,390+extra);
            string[] details=selectedReset==null?new string[0]:selectedReset.ObservationLines();
            using(var titleFont=Typography.Text(9.5f))
                Center(g,view.ResetTitle(highlighted,resetOffset),titleFont,muted,new RectangleF(20,392+extra,360,12));
            using(var detailFont=Typography.Text(9.5f))
            {
                if(details.Length>0)Center(g,view.ResetLink(highlighted,resetOffset),detailFont,bright,new RectangleF(20,405+extra,360,12));
                for(int i=0;i<details.Length;i++)
                    Center(g,details[i],detailFont,bright,new RectangleF(20,418+extra+i*13,360,12));
            }
        }
    }
    internal static void PaintResetMarker(Graphics g,RectangleF circle,Color color,bool dotted)
    {
        using(var pen=new Pen(color,1.3f))
        {
            if(dotted)pen.DashStyle=DashStyle.Dot;
            g.DrawArc(pen,circle,-65,280);
            g.DrawLine(pen,circle.Right-1,circle.Top,circle.Right-1,circle.Top+3);
            g.DrawLine(pen,circle.Right-1,circle.Top+3,circle.Right-4,circle.Top+2);
        }
    }
}
