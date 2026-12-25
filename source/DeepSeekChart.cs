using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Collections.Generic;

internal sealed class DeepSeekWeekData
{
    internal string Currency;
    internal readonly decimal?[] Days=new decimal?[7];
    internal decimal? Total,Average;
    internal int ObservedDays;
    internal static DeepSeekWeekData Read(DeepSeekHistory history,long now)
    {
        var value=new DeepSeekWeekData {Currency=history.ActiveCurrency(now)};
        long today=DeepSeekHistory.DayStart(now);decimal total=0;
        for(int i=0;i<7;i++)
        {
            long start=today-(6-i)*86400L;
            value.Days[i]=history.Sum(start,Math.Min(now,start+86400L),value.Currency);
            if(value.Days[i].HasValue){value.ObservedDays++;total+=value.Days[i].Value;}
        }
        if(value.ObservedDays>0){value.Total=total;value.Average=Math.Round(total/value.ObservedDays,3);}
        return value;
    }
}

// DeepSeek balance consumption mirrors the Codex quota chart: money spent per
// half-hour bucket (near 1 day) or per Beijing day (near 7 days). DSH does not
// expose a per-request token ledger, so bars and labels stay in currency.
internal static class DeepSeekChart
{
    internal static Color Accent(bool dark,bool unavailable)
    {
        if(unavailable)return dark?Color.FromArgb(158,169,185):Color.FromArgb(111,124,141);
        return dark?Color.FromArgb(88,179,241):Color.FromArgb(30,117,184);
    }
    // A newly started client takes the chart; a closed selected client yields to the
    // other open client. Unchanged states never override a manual selection.
    internal static bool Select(bool current,bool gptOpen,bool deepSeekOpen,bool gptStarted,bool deepSeekStarted)
    {
        if(gptStarted)current=false;
        if(deepSeekStarted)current=true;
        if(current && !deepSeekOpen && gptOpen)current=false;
        if(!current && !gptOpen && deepSeekOpen)current=true;
        return current;
    }
    internal static string Number(decimal value) { return value.ToString("0.###",CultureInfo.InvariantCulture); }
    internal static string Money(decimal? value,string currency)
    {return value.HasValue&&!String.IsNullOrEmpty(currency)?(currency=="CNY"?"¥":currency=="USD"?"$":currency+" ")+Number(value.Value):"--";}
    internal static string CurrencyName(string currency)
    {return currency=="CNY"?"人民币（CNY）":currency=="USD"?"美元（USD）":String.IsNullOrEmpty(currency)?"币种待确认":currency;}
    internal static string Totals(DeepSeekHistory history,long start,long end)
    {
        var currencies=new SortedSet<string>(StringComparer.Ordinal);
        foreach(var point in history.Points)if(point.Time>=start&&point.Time<=end)currencies.Add(point.Currency);
        var totals=new List<string>();
        foreach(string currency in currencies){decimal? amount=history.Sum(start,end,currency);if(amount.HasValue)totals.Add(Money(amount,currency));}
        return totals.Count==0?"暂无有效样本":"分币种合计："+String.Join(" / ",totals.ToArray());
    }
    private static Color Alpha(Color c,double opacity) { return Color.FromArgb((int)(Math.Max(0,Math.Min(1,opacity))*255),c); }
    internal static string Coverage(long seconds)
    {
        if(seconds<=0)return "暂无有效样本";
        if(seconds<3600)return "观测 "+Math.Max(1,seconds/60)+" 分钟";
        return "观测 "+(seconds/3600.0).ToString("0.#",CultureInfo.InvariantCulture)+" 小时";
    }
    private static void MoneyBar(Graphics g,RectangleF bounds,bool dark,bool unavailable)
    { VisualStyle.Bar(g,bounds,dark,false,unavailable); }
    internal static void Hourly(Graphics g,bool dark,DeepSeekHistory history,bool unavailable,int highlightedBar,int page)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color fg=unavailable?(dark?Color.FromArgb(151,163,180):Color.FromArgb(123,134,151)):(dark?Color.FromArgb(235,239,246):Color.FromArgb(37,47,63));
        Color subtle=VisualStyle.SecondaryText(dark);
        Color c=Accent(dark,unavailable);
        using(Font body=Typography.Text(10.5f))
        
        using(SolidBrush primary=new SolidBrush(fg))
        using(SolidBrush secondary=new SolidBrush(subtle))
        using(SolidBrush accent=new SolidBrush(c))
        using(Pen grid=new Pen(Alpha(subtle,.18),1))
        {
            long now=UsageHistory.Now();
            string currency=history.ActiveCurrency(now);
            decimal? last=history.Sum(now-3600,now,currency),rate=history.HourRate(now,currency),total=history.Sum(now-86400,now,currency);
            long observedHour=history.Observed(now-3600,now,currency),observedDay=history.Observed(now-86400,now,currency);
            DashboardDrawing.Metric(g,dark,0,unavailable,"近 1 小时花费",Money(last,currency),"",Coverage(observedHour));
            DashboardDrawing.Metric(g,dark,1,unavailable,"余额消耗率",Money(rate,currency),"/小时",rate.HasValue?"按近 1 小时折算":"样本不足");
            DashboardDrawing.Metric(g,dark,2,unavailable,"近 24 小时花费",Money(total,currency),"",Coverage(observedDay));
            string note="柱/卡片："+CurrencyName(currency)+" · "+Totals(history,now-86400,now);
            if(history.Points.Count==0)note+=" · 待积累";
            else if(!unavailable && observedDay==0)note+=" · 待积累";
            else if(unavailable)note+=" · 最近记录";
            using(Font small=Typography.Text(10))DockDrawing.ChartLabel(g,note,small,secondary,new RectangleF(20,274,360,14));
            double?[] bars=new double?[48];double maximum=0;
            for(int i=0;i<48;i++)
            {
                long start=DockDrawing.HistoryBarStart(now,i),end=Math.Min(now,start+1800);
                decimal? value=history.Sum(start,end,currency);
                if(value.HasValue)bars[i]=(double)value.Value;
                if(value.HasValue)maximum=Math.Max(maximum,(double)value.Value);
            }
            int first=DockDrawing.HistoryPageFirst(page);
            bool selected=highlightedBar>=first && highlightedBar<first+12;
            float floor=343;
            if(selected)
                using(SolidBrush selection=new SolidBrush(Alpha(c,.14)))g.FillRectangle(selection,22+(highlightedBar-first)*30,302,26,65);
            g.DrawLine(grid,20,floor,380,floor);
            using(Pen guide=new Pen(Alpha(subtle,.08),.7f)){g.DrawLine(guide,20,floor-20,380,floor-20);g.DrawLine(guide,20,floor-40,380,floor-40);}
            bool anyPage=false;
            for(int i=0;i<12;i++)if(bars[first+i].HasValue)
            {
                anyPage=true;
                float h=(float)(bars[first+i].Value/Math.Max(maximum,.000001)*40),x=26+i*30;
                RectangleF column=new RectangleF(x,floor-Math.Max(2,h),18,Math.Max(2,h));
                if(bars[first+i].Value>0)MoneyBar(g,column,dark,unavailable);
                else using(SolidBrush fill=new SolidBrush(Alpha(subtle,.35)))g.FillRectangle(fill,column);
            }
            if(!anyPage)g.DrawString("此时段暂无余额消耗记录",body,secondary,125,314);
            using(Font valueFont=Typography.Latin(8.5f))
            using(Font activeValueFont=Typography.Latin(10,true))
            using(SolidBrush quietValue=new SolidBrush(Alpha(subtle,.75)))
            {
                for(int i=0;i<12;i++)
                {
                    if(!bars[first+i].HasValue || bars[first+i].Value<=0)continue;
                    float h=(float)(bars[first+i].Value/Math.Max(maximum,.000001)*40);
                    bool active=!unavailable;
                    string text=Number((decimal)bars[first+i].Value);
                    DockDrawing.ChartLabel(g,text,active?activeValueFont:valueFont,unavailable?secondary:active?accent:quietValue,new RectangleF(20+i*30,floor-Math.Max(2,h)-16,30,14));
                }
            }
            using(Font timeFont=Typography.Latin(9.5f))
            using(Font activeTimeFont=Typography.Latin(11.5f,true))
            using(SolidBrush activeTime=new SolidBrush(unavailable?fg:c))
            using(SolidBrush quietTime=new SolidBrush(Alpha(subtle,.75)))
            using(StringFormat centered=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap })
            using(SolidBrush disabled=new SolidBrush(Alpha(subtle,.30)))
            using(Font navigationFont=Typography.Latin(18))
            {
                for(int i=0;i<12;i++)
                {
                    bool consumed=bars[first+i].HasValue && bars[first+i].Value>0;
                    DockDrawing.ChartLabel(g,DockDrawing.HistoryBarLabel(now,first+i),consumed && !unavailable?activeTimeFont:timeFont,consumed?activeTime:quietTime,new RectangleF(20+i*30,349,30,17));
                }
                string caption=selected?Detail(history,now,highlightedBar):DockDrawing.HistoryPageRange(now,page);
                using(Font footer=Typography.Text(9.5f))
                    g.DrawString(caption,footer,secondary,new RectangleF(45,370,310,17),centered);
                using(SolidBrush controlBackground=new SolidBrush(Alpha(subtle,.10)))
                    foreach(RectangleF bounds in new RectangleF[]{WidgetLayout.HistoryLocal(WidgetLayout.Navigation(true)),WidgetLayout.HistoryLocal(WidgetLayout.Navigation(false))})
                        using(GraphicsPath control=Drawing.Rounded(bounds,5))g.FillPath(controlBackground,control);
                g.DrawString("‹",navigationFont,page<3?primary:disabled,WidgetLayout.HistoryLocal(WidgetLayout.Navigation(true)),centered);
                g.DrawString("›",navigationFont,page>0?primary:disabled,WidgetLayout.HistoryLocal(WidgetLayout.Navigation(false)),centered);
            }
        }
    }
    internal static string Detail(DeepSeekHistory history,long now,int index)
    {
        long start=DockDrawing.HistoryBarStart(now,index),end=start+1800;
        DateTimeOffset from=DockDrawing.BeijingTime(start),to=DockDrawing.BeijingTime(end);
        string range=from.ToString("M/d HH:mm",CultureInfo.InvariantCulture)+"–"+
            to.ToString(from.Date==to.Date?"HH:mm":"M/d HH:mm",CultureInfo.InvariantCulture);
        string currency=history.ActiveCurrency(now);
        decimal? value=history.Sum(start,Math.Min(now,end),currency);
        return range+" · "+(now<end?"记录中 · ":"")+Money(value,currency);
    }
    internal static void Week(Graphics g,bool dark,DeepSeekHistory history,bool unavailable)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color fg=unavailable?(dark?Color.FromArgb(151,163,180):Color.FromArgb(123,134,151)):(dark?Color.FromArgb(235,239,246):Color.FromArgb(37,47,63));
        Color subtle=VisualStyle.SecondaryText(dark);
        Color c=Accent(dark,unavailable);
        using(Font body=Typography.Text(10.5f))
        
        using(SolidBrush primary=new SolidBrush(fg))
        using(SolidBrush secondary=new SolidBrush(subtle))
        using(SolidBrush accent=new SolidBrush(c))
        using(Pen grid=new Pen(Alpha(subtle,.18),1))
        {
            long now=UsageHistory.Now();
            long today=DeepSeekHistory.DayStart(now);
            DeepSeekWeekData view=DeepSeekWeekData.Read(history,now);
            string currency=view.Currency;decimal?[] days=view.Days;
            int observedDays=view.ObservedDays;bool any=view.Total.HasValue;
            decimal? average=view.Average;
            decimal? todayValue=days[6];
            DashboardDrawing.Metric(g,dark,0,unavailable,"今日已用",Money(todayValue,currency),"",Coverage(history.Observed(today,Math.Min(now,today+86400L),currency)));
            DashboardDrawing.Metric(g,dark,1,unavailable,"日均花费",Money(average,currency),"",observedDays>0?observedDays+" 天有记录":"暂无有效样本");
            DashboardDrawing.Metric(g,dark,2,unavailable,"近 7 天",Money(view.Total,currency),"",any?"按同币种观测累计":"暂无有效样本");
            string note="柱/卡片："+CurrencyName(currency)+" · 今日截至当前";
            if(!any)note+=" · 待积累";
            else if(unavailable)note+=" · 最近记录";
            using(Font small=Typography.Text(10))DockDrawing.ChartLabel(g,note,small,secondary,new RectangleF(20,274,360,14));
            double maximum=0;
            for(int i=0;i<7;i++)if(days[i].HasValue)maximum=Math.Max(maximum,(double)days[i].Value);
            float floor=343;
            g.DrawLine(grid,20,floor,380,floor);
            using(Pen guide=new Pen(Alpha(subtle,.08),.7f)){g.DrawLine(guide,20,floor-20,380,floor-20);g.DrawLine(guide,20,floor-40,380,floor-40);}
            bool anyBar=false;
            for(int i=0;i<7;i++)if(days[i].HasValue)
            {
                anyBar=true;
                float h=maximum<=0?2:(float)((double)days[i].Value/maximum*40);
                RectangleF column=new RectangleF(30+i*48,floor-Math.Max(2,h),34,Math.Max(2,h));
                if(days[i].Value>0)MoneyBar(g,column,dark,unavailable);
                else using(SolidBrush fill=new SolidBrush(Alpha(subtle,.35)))g.FillRectangle(fill,column);
            }
            if(!anyBar)g.DrawString("近 7 天暂无余额消耗记录",body,secondary,130,314);
            using(Font valueFont=Typography.Latin(9.5f))
            using(Font activeValueFont=Typography.Latin(11,true))
            using(SolidBrush quietValue=new SolidBrush(Alpha(subtle,.75)))
            using(StringFormat centered=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap })
            {
                for(int i=0;i<7;i++)
                {
                    long start=today-(6-i)*86400L;
                    string label=DockDrawing.BeijingTime(start).ToString("M/d",CultureInfo.InvariantCulture);
                    bool consumed=days[i].HasValue && days[i].Value>0;
                    DockDrawing.ChartLabel(g,label,consumed && !unavailable?activeValueFont:valueFont,consumed?accent:quietValue,new RectangleF(22+i*48,349,50,17));
                    if(days[i].HasValue)
                    {
                        float h=maximum<=0?2:(float)((double)days[i].Value/maximum*40);
                        DockDrawing.ChartLabel(g,Money(days[i].Value,currency),consumed?activeValueFont:valueFont,unavailable?secondary:consumed?accent:quietValue,new RectangleF(22+i*48,floor-Math.Max(2,h)-16,50,14));
                    }
                }
                using(Font footer=Typography.Text(9.5f))
                    DockDrawing.ChartLabel(g,Totals(history,today-6*86400L,now),footer,secondary,new RectangleF(20,370,360,17));
            }
        }
    }
    internal static int WeekBarAt(PointF point)
    {
        if(point.X<22 || point.X>=378 || point.Y<300 || point.Y>=347)return -1;
        int index=(int)((point.X-22)/48);
        return index>=0 && index<7 ? index : -1;
    }
}
