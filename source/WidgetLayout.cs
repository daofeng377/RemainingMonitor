using System;
using System.Drawing;

// One geometry for the running panel, settings preview, hover and mouse targets.
// Only adjacent periods share a row. Never move a user's intervening item.
internal sealed class SelectedPanelLayout
{
    internal readonly RectangleF Date, Details;
    internal readonly RectangleF[] Frames;
    // Panel indices of the physical slots. Their contents follow live battery order.
    internal readonly int[] PeripheralSlots;
    internal readonly int Height;
    internal readonly bool StandardTop;
    internal readonly bool CatLeft, CatMiddle;
    internal bool HasCat {get{return CatLeft || CatMiddle;}}
    internal bool InTop(DisplayItem item)
    {return StandardTop && (DisplayItems.PeripheralRow(item) || (SportsLeague.Dual && item==DisplayItem.Nba));}
    internal readonly bool HasQuota;
    internal readonly int FirstPeriod;
    internal SelectedPanelLayout(DisplayItem[] items)
    {
        Frames=new RectangleF[items.Length];
        FirstPeriod=Array.FindIndex(items,DisplayItems.IsCodexPeriod);
        HasQuota=FirstPeriod>=0;
        // Only monitored items own a panel cell.
        var devices=new System.Collections.Generic.List<int>();
        for(int k=0;k<items.Length;k++)if(DisplayItems.PeripheralRow(items[k]))devices.Add(k);
        CatLeft=SportsLeague.Dual && devices.Count==0;
        CatMiddle=(SportsLeague.Dual && Array.IndexOf(items,DisplayItem.Nba)<0) || (!SportsLeague.Dual && devices.Count>1);
        // A single device in the legacy inline-date layout keeps its labelled card.
        StandardTop=HasCat || devices.Count>1 || (SportsLeague.Dual && devices.Count==1 && items[devices[0]]!=DisplayItem.Battery) ||
            (SportsLeague.Dual && items.Length>=2 && items[0]==DisplayItem.Battery &&
            items[1]==DisplayItem.Nba && HasQuota);
        PeripheralSlots=StandardTop?devices.ToArray():new int[0];
        for(int k=0;k<PeripheralSlots.Length;k++)
            Frames[PeripheralSlots[k]]=PeripheralBounds(k,PeripheralSlots.Length);
        Date=StandardTop?WidgetLayout.DateBounds(true):WidgetLayout.SelectedDateFrame;
        int row=StandardTop?80:40, i=0;
        while(i<items.Length)
        {
            if(InTop(items[i]))
            {
                if(items[i]==DisplayItem.Nba)Frames[i]=WidgetLayout.ScheduleFrame;
                i++;
            }
            else if(DisplayItems.IsCodexPeriod(items[i]))
            {
                var box=new RectangleF(11,row,376,80);
                Frames[i++]=box;
                if(i<items.Length && DisplayItems.IsCodexPeriod(items[i]))Frames[i++]=box;
                row+=86;
            }
            else if(HasQuota && items[i]==DisplayItem.DeepSeek)
            {
                Frames[i++]=new RectangleF(11,row,376,33);
                row+=39;
            }
            else
            {
                int end=i+1;
                if(end<items.Length && !InTop(items[end]) && !DisplayItems.IsCodexPeriod(items[end]) &&
                    !(HasQuota && items[end]==DisplayItem.DeepSeek))end++;
                bool pair=end-i==2;
                Frames[i++]=new RectangleF(10,row,pair?186:380,60);
                if(pair)Frames[i++]=new RectangleF(204,row,186,60);
                row+=66;
            }
        }
        // A profile without Codex still needs an accessible status link outside the artwork.
        Height=row+(HasQuota?1:StandardTop?25:6);
        Details=!StandardTop?DisplayItems.DetailsLink:HasQuota?new RectangleF(310,Frames[FirstPeriod].Y+2,70,19):
            new RectangleF(298,row-2,88,19);
    }

    private static RectangleF PeripheralBounds(int slot,int count)
    {
        var card=WidgetLayout.BatteryFrame;
        if(count==1)return card;
        if(slot==0)return new RectangleF(card.X,card.Y,card.Width,41);
        float width=(card.Width-6)/(count-1);
        return new RectangleF(card.X+3+(slot-1)*width,card.Y+41,width,card.Height-41);
    }

    internal bool Joined(int i)
    { return i+1<Frames.Length && Frames[i]==Frames[i+1]; }
}

internal enum WidgetAction { None,ToggleHistory,DataStatus,Tokens,Hourly,Weekly,Codex,DeepSeek,Previous,Next,Metric,HourlyBar,WeeklyBar,Coverage,PeripheralDetails,StripManage,StripSort,StripRemove,SportsDetail,SportsBack,Calendar,QuotaHistory,Feedback,RetryQuotaSave }
internal struct WidgetTarget
{
    internal WidgetAction Action;
    internal RectangleF Bounds;
    internal int Index;
    internal string Hint;
    internal bool ShowTooltip;
    internal bool BatteryTip;
}
// Layout coordinates belong to the whole logical widget. The translated history
// renderer converts them once, while mouse input uses these bounds unchanged.
internal static class WidgetLayout
{
    internal const float HistoryOffset=40;
    internal static RectangleF HistoryLocal(RectangleF bounds){bounds.Offset(0,-HistoryOffset);return bounds;}
    private static RectangleF History(float x,float y,float width,float height){return new RectangleF(x,y+HistoryOffset,width,height);}
    internal static readonly RectangleF StatusLink = new RectangleF(310,82,70,19);
    internal const int SummaryHeight=38;
    internal static readonly RectangleF HistorySummary=new RectangleF(.5f,206.5f,399,SummaryHeight-1.5f);
    internal static readonly RectangleF HistoryTitle=History(6,172,82,29);
    internal static readonly RectangleF TokenLink=History(207,178,70,20);
    internal static readonly RectangleF SourceTrack=History(90,172,114,29);
    internal static RectangleF Source(bool deepSeek){return History(deepSeek?146:92,174,deepSeek?56:52,25);}
    internal static RectangleF Tab(bool weekly){return History(weekly?340:287,174,43,25);}
    internal static RectangleF Metric(int index){return History(14+index*124,207,120,66);}
    internal static RectangleF Navigation(bool previous){return History(previous?20:356,369,24,18);}
    // Logical coordinates shared by drawing, layer compositing, hover and click targets.
    internal static RectangleF Quota(bool right,bool single=false)
    {
        float middle=CodexFrame.X+CodexFrame.Width/2;
        return RectangleF.FromLTRB(!single&&right?middle+7:CodexFrame.Left+7,StatusLink.Bottom,
            single||right?CodexFrame.Right-7:middle-7,CodexFrame.Bottom-4);
    }
    internal static readonly RectangleF HourlyPlot=History(20,300,360,67);
    internal static readonly RectangleF WeeklyPlot=History(20,294,360,81);
    internal static readonly RectangleF Dates=History(20,361,360,14);
    internal static readonly RectangleF CoverageSummary=History(20,392,360,13);
    internal static readonly RectangleF Feedback=History(45,370,310,17);
    internal static readonly RectangleF BatteryFrame = new RectangleF(11, 6, 130, 68);
    internal static readonly RectangleF ScheduleFrame = new RectangleF(147, 6, 160, 68);
    internal static readonly RectangleF ScheduleContent = RectangleF.Inflate(ScheduleFrame, -6, -6);
    private static readonly RectangleF DateFrame = new RectangleF(313, 6, 74, 68);
    private static readonly RectangleF DateWithRecommendationFrame = new RectangleF(313, 6, 74, 48);
    internal static readonly RectangleF RecommendationFrame = new RectangleF(313, 59, 74, 15);
    internal static readonly RectangleF CodexFrame = new RectangleF(11, 80, 376, 80);
    internal static readonly RectangleF DeepSeekFrame = new RectangleF(11, 166, 376, 33);
    internal static readonly RectangleF SelectedDateFrame = new RectangleF(10, 6, 224, 28);
    private static readonly RectangleF[] ClassicWithoutRecommendation = { BatteryFrame, ScheduleFrame, DateFrame, CodexFrame, DeepSeekFrame };
    private static readonly RectangleF[] ClassicWithRecommendation = { BatteryFrame, ScheduleFrame, DateWithRecommendationFrame, RecommendationFrame, CodexFrame, DeepSeekFrame };

    internal static RectangleF[] ClassicFrames(bool recommendation)
    { return recommendation ? ClassicWithRecommendation : ClassicWithoutRecommendation; }

    internal static RectangleF DateBounds(bool classic, bool recommendation = false)
    { return !classic ? SelectedDateFrame : recommendation ? DateWithRecommendationFrame : DateFrame; }

    internal static RectangleF HistoryFrame(int height, int delta)
    { return new RectangleF(.5f, 206 + delta, 399, Math.Max(0, height - 207 - delta)); }

    internal static void PaintFrame(Graphics g, RectangleF bounds, RectangleF hovered, bool dark, float radius = 9)
    {
        bool active = !hovered.IsEmpty && hovered.Location == bounds.Location;
        Color tone = active?VisualStyle.Highlight(dark):VisualStyle.Edge(dark);
        using (var path = Drawing.Rounded(bounds, Math.Min(radius, bounds.Height / 2)))
        using (var edge = new Pen(Color.FromArgb(active ? 176 : 216, tone), active ? 1f : .8f))
            g.DrawPath(edge, path);
    }

    internal static PointF Logical(Point point,float scale){return new PointF(point.X/scale,point.Y/scale);}
    internal static int HourlyColumn(PointF p){return HourlyPlot.Contains(p)?(int)((p.X-HourlyPlot.X)/30):-1;}
    internal static int WeeklyColumn(PointF p){return WeeklyPlot.Contains(p)?(int)((p.X-WeeklyPlot.X)/(360f/7)):-1;}
    internal static bool CoverageAt(PointF p,int highlighted){return Dates.Contains(p)||(highlighted>=0&&highlighted<7&&CoverageSummary.Contains(p));}
    private static WidgetTarget Target(WidgetAction action,RectangleF bounds,string hint,int index=-1)
    {return new WidgetTarget {Action=action,Bounds=bounds,Hint=hint,Index=index};}

    internal static WidgetTarget QuotaHistoryTarget(RectangleF bounds,bool weekly)
    {return Target(WidgetAction.QuotaHistory,bounds,weekly?"查看 7 天额度记录":"查看 5 小时额度记录",weekly?1:0);}
    internal static WidgetTarget Hit(PointF p,bool weekly,bool deepSeek,int highlighted,bool collapsed=false)
    {
        if(collapsed && p.Y>=206)
            return HistorySummary.Contains(p)?Target(WidgetAction.ToggleHistory,HistorySummary,"展开消耗记录"):new WidgetTarget();
        if(HistoryTitle.Contains(p))return Target(WidgetAction.ToggleHistory,HistoryTitle,"收起消耗记录");
        if(StatusLink.Contains(p))return Target(WidgetAction.DataStatus,StatusLink,"查看数据状态、来源和更新时间");
        if(!deepSeek&&TokenLink.Contains(p))return Target(WidgetAction.Tokens,TokenLink,"查看本机 Token 统计明细");
        for(int i=0;i<2;i++)
        {
            bool w=i==1;
            if(Tab(w).Contains(p))return Target(w?WidgetAction.Weekly:WidgetAction.Hourly,Tab(w),deepSeek?(w?"查看近7天花费":"查看近1天花费"):(w?"查看1周记录":"查看5小时记录"));
            if(Source(w).Contains(p))return Target(w?WidgetAction.DeepSeek:WidgetAction.Codex,Source(w),w?"查看 DeepSeek 余额消耗":"查看 Codex 额度消耗");
            if(Quota(w).Contains(p))return QuotaHistoryTarget(Quota(w),w);
        }
        for(int i=0;i<3;i++)if(Metric(i).Contains(p))return Target(WidgetAction.Metric,Metric(i),deepSeek?"查看余额更新详情":"查看本机 Token 统计明细",i);
        if(!weekly)
        {
            if(Navigation(true).Contains(p))return Target(WidgetAction.Previous,Navigation(true),"查看较早记录");
            if(Navigation(false).Contains(p))return Target(WidgetAction.Next,Navigation(false),"查看较新记录");
            int column=HourlyColumn(p);
            if(column>=0)return Target(WidgetAction.HourlyBar,new RectangleF(20+column*30,HourlyPlot.Y,30,HourlyPlot.Height),"点击查看该半小时的消耗",column);
        }
        else if(!deepSeek)
        {
            if(CoverageAt(p,highlighted))
            {
                int coverageDay=Dates.Contains(p)?WeeklyColumn(p):highlighted;
                return Target(WidgetAction.Coverage,Dates.Contains(p)?new RectangleF(20+coverageDay*(360f/7),Dates.Y,360f/7,Dates.Height):CoverageSummary,"查看该日记录覆盖与未覆盖时段",coverageDay);
            }
            int day=WeeklyColumn(p);
            if(day>=0)return Target(WidgetAction.WeeklyBar,new RectangleF(20+day*(360f/7),WeeklyPlot.Y,360f/7,WeeklyPlot.Height),"查看该日消耗；点击日期查看记录覆盖",day);
        }
        return new WidgetTarget();
    }
    internal static void PaintHover(Graphics g,WidgetTarget target,bool dark)
    {
        if(target.Action==WidgetAction.None||target.Action==WidgetAction.HourlyBar||target.Action==WidgetAction.WeeklyBar||target.Action==WidgetAction.Coverage||target.Action==WidgetAction.Calendar)return;
        Color tone=dark?Color.FromArgb(156,193,247):Color.FromArgb(44,100,167);
        RectangleF bounds=target.Bounds;bounds.Inflate(-.5f,-.5f);
        using(var shape=Drawing.Rounded(bounds,5))
        using(var fill=new SolidBrush(Color.FromArgb(18,tone)))
        using(var edge=new Pen(Color.FromArgb(140,tone),1))
        {g.FillPath(fill,shape);g.DrawPath(edge,shape);}
    }
    internal static void PaintFeedback(Graphics g,string text,bool dark)
    {
        if(String.IsNullOrEmpty(text))return;
        using(var shape=Drawing.Rounded(Feedback,5))
        using(var back=new SolidBrush(dark?Color.FromArgb(245,24,30,42):Color.FromArgb(250,248,250,254)))
        using(var ink=new SolidBrush(dark?Color.FromArgb(235,239,246):Color.FromArgb(37,47,63)))
        using(var font=Typography.Text(9.5f))
        using(var format=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
        {g.FillPath(back,shape);g.DrawString(text,font,ink,Feedback,format);}
    }
}
