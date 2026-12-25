using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

// The data sources own freshness and units. These painters take a snapshot and never query a provider.
internal static class DashboardDrawing
{
    internal static void Forecast(Graphics g,RectangleF card,bool dark,QuotaForecast forecast)
    {
        if (String.IsNullOrEmpty(forecast.Text)) return;
        Color tone = !forecast.Estimated ? VisualStyle.SecondaryText(dark) :
            forecast.Risk ? (dark ? Color.FromArgb(255,189,102) : Color.FromArgb(151,74,5)) :
            (dark ? Color.FromArgb(101,222,198) : Color.FromArgb(15,112,94));
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var ink = new SolidBrush(tone))
        using (var font = Typography.Heading(11))
        {
            g.FillEllipse(ink,card.X+91,card.Y+9,5,5);
            Drawing.PaintFitValue(g,forecast.Text,font,ink,new RectangleF(card.X+102,card.Y+1,189,21),
                StringAlignment.Near,StringAlignment.Center);
        }
        g.Restore(state);
    }

    internal static void Header(Graphics g,bool dark,string caption,bool dual=true,bool showLink=true)
    {
        var left=WidgetLayout.Quota(false);
        var right=WidgetLayout.Quota(true);
        float divider=(left.Right+right.Left)/2;
        if(dual)
            using(var pen=new Pen(VisualStyle.Edge(dark),1))
                g.DrawLine(pen,divider,left.Top+5,divider,left.Bottom-4);
        var bounds=WidgetLayout.StatusLink;
        float x=left.Left+3;
        if(DockDrawing.Blossom(g,dark,new RectangleF(x-5,bounds.Y-3,25,25)))x+=20;
        using(var brand=Typography.Latin(13,true))
        using(var ink=new SolidBrush(VisualStyle.Text(dark)))
            Drawing.PaintFitValue(g,"Codex",brand,ink,new RectangleF(x,bounds.Y,49,bounds.Height),
                StringAlignment.Near,StringAlignment.Center,true);
        int split=(caption??"").IndexOf('·');
        if (split>=0 || PortableQuota.Sample)
        {
            string status=PortableQuota.Sample?"示例数据":caption.Substring(split+1).Trim();
            using(var font=Typography.Text(10))
            using(var brush=new SolidBrush(VisualStyle.SecondaryText(dark)))
            using(var format=new StringFormat {LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                g.DrawString(status,font,brush,new RectangleF(x+48,bounds.Y,bounds.Left-x-52,bounds.Height),format);
        }
        if(showLink)DataStatusText.PaintLink(g,dark);
    }

    internal static void PeriodRow(Graphics g,DisplayItems display,int index,UsageSnapshot usage,bool dark,string caption)
    {
        var layout=display.Layout;
        var frame=layout.Frames[index];
        var state=g.Save();
        try
        {
            g.TranslateTransform(0,frame.Y-WidgetLayout.CodexFrame.Y);
            bool dual=layout.Joined(index);
            bool one=PortableQuota.Live&&dual&&usage!=null&&((usage.FiveHour==null)!=(usage.Weekly==null));
            Header(g,dark,caption,dual&&!one,layout.StandardTop && index==layout.FirstPeriod);
            if(one){
                bool onlyWeek=usage.Weekly!=null;
                var current=onlyWeek?usage.Weekly:usage.FiveHour;
                var full=WidgetLayout.Quota(false,true);
                Quota(g,current,onlyWeek,dark,false,usage.Unavailable,full,null);
                Quota(g,current,onlyWeek,dark,true,usage.Unavailable,full,null);
                return;
            }
            for(int column=0;column<(dual?2:1);column++)
            {
                var item=display.Panel[index+column];
                bool weekly=item==DisplayItem.Week;
                var window=usage==null?null:weekly?usage.Weekly:usage.FiveHour;
                var box=WidgetLayout.Quota(column==1,!dual);
                string label=display.HasAlias(item)?display.Label(item):null;
                bool unavailable=usage==null || usage.Unavailable;
                Quota(g,window,weekly,dark,false,unavailable,box,label);
                if(window!=null)Quota(g,window,weekly,dark,true,unavailable,box,label);
            }
        }
        finally{g.Restore(state);}
    }

    internal static void Quota(Graphics g,UsageWindow window,bool weekly,bool dark,bool colors,bool unavailable,
        RectangleF? area=null,string alias=null)
    {
        var box=area??WidgetLayout.Quota(weekly);
        var track=new RectangleF(box.X+3,box.Bottom-8,box.Width-6,5);
        bool known=window!=null&&!Double.IsNaN(window.RemainingPercent)&&!Double.IsInfinity(window.RemainingPercent);
        double remaining=known?Math.Max(0,Math.Min(100,window.RemainingPercent)):0;
        int? percent=known?(int?)Math.Round(remaining,MidpointRounding.AwayFromZero):null;
        var tone=VisualStyle.ReadingAccent(Drawing.Accent(percent,unavailable),dark);
        if(!colors)
        {
            using(var path=Drawing.Rounded(track,2.5f))
            using(var fill=new SolidBrush(VisualStyle.Track(dark)))g.FillPath(fill,path);
            using(var label=Typography.Text(11))
            using(var font=Typography.Text(10))
            using(var secondary=new SolidBrush(VisualStyle.SecondaryText(dark)))
            using(var countdown=new SolidBrush(unavailable?VisualStyle.SecondaryText(dark):
                dark?Color.FromArgb(156,193,247):Color.FromArgb(44,100,167)))
            {
                var labelBox=new RectangleF(track.Left,box.Y+13,38,21);
                if(String.IsNullOrEmpty(alias))
                    Drawing.PaintFitValue(g,weekly?"7 天":"5 小时",label,secondary,labelBox,StringAlignment.Near,StringAlignment.Center);
                else
                    using(var fit=new StringFormat {LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                        g.DrawString(alias,label,secondary,labelBox,fit);
                var reset=new RectangleF(track.Right-63,box.Y+2,63,15);
                Drawing.PaintFitValue(g,window==null?"重置":window.ResetCountdown(UsageHistory.Now()),font,
                    window!=null&&window.ResetsAt>0?countdown:secondary,reset,StringAlignment.Far,StringAlignment.Center);
                reset.Offset(0,15);
                Drawing.PaintFitValue(g,window==null?"--":window.ResetText(weekly),label,secondary,reset,
                    StringAlignment.Far,StringAlignment.Center,true);
            }
        }
        if(colors!=known)return;
        if(remaining>0)VisualStyle.Progress(g,new RectangleF(track.X,track.Y,(float)(track.Width*remaining/100),track.Height),tone);
        var value=new RectangleF(track.Left+40,box.Top+2,track.Width-105,34);
        Value(g,percent.HasValue?percent.Value.ToString(CultureInfo.InvariantCulture):"--","%",tone,tone,value,24,false);
    }

    private static void Value(Graphics g,string number,string unit,Color ink,Color secondary,RectangleF bounds,float size,bool center)
    {
        using(var digits=Typography.Number(size))
        using(var suffix=Typography.Text(11))
        using(var valueInk=new SolidBrush(ink))
        using(var unitInk=new SolidBrush(secondary))
        using(var fmt=(StringFormat)StringFormat.GenericTypographic.Clone())
        {
            fmt.FormatFlags|=StringFormatFlags.NoWrap;
            float width=g.MeasureString(number,digits,PointF.Empty,fmt).Width;
            float full=width+(String.IsNullOrEmpty(unit)?0:2+g.MeasureString(unit,suffix,PointF.Empty,fmt).Width);
            float fit=Math.Min(1,bounds.Width/Math.Max(full,1));
            var state=g.Save();
            try
            {
                g.TranslateTransform(bounds.X+(center?(bounds.Width-full*fit)/2:0),bounds.Y+(bounds.Height-digits.GetHeight(g))/2);
                g.ScaleTransform(fit,1);
                g.DrawString(number,digits,valueInk,PointF.Empty,fmt);
                if(!String.IsNullOrEmpty(unit))
                {
                    float baseline=digits.Size*digits.FontFamily.GetCellAscent(digits.Style)/digits.FontFamily.GetEmHeight(digits.Style);
                    float rise=suffix.Size*suffix.FontFamily.GetCellAscent(suffix.Style)/suffix.FontFamily.GetEmHeight(suffix.Style);
                    g.DrawString(unit,suffix,unitInk,width+2,baseline-rise,fmt);
                }
            }
            finally {g.Restore(state);}
        }
    }

    internal static void Metric(Graphics g,bool dark,int index,bool unavailable,string label,string value,string unit,string note)
    {
        var box=WidgetLayout.HistoryLocal(WidgetLayout.Metric(index));
        var quiet=VisualStyle.SecondaryText(dark);
        if(index==0)
        {
            var area=RectangleF.Union(box,WidgetLayout.HistoryLocal(WidgetLayout.Metric(2)));
            VisualStyle.Section(g,area,dark);
            WidgetLayout.PaintFrame(g,area,RectangleF.Empty,dark,8);
        }
        else using(var p=new Pen(VisualStyle.Edge(dark),1))g.DrawLine(p,box.Left-2,box.Top+13,box.Left-2,box.Bottom-13);
        float x=box.X+4,w=box.Width-8;
        using(var font=Typography.Text(10.5f))
        using(var brush=new SolidBrush(quiet))
        {
            Drawing.PaintFitValue(g,label,font,brush,new RectangleF(x,box.Y+3,w,16),StringAlignment.Center,StringAlignment.Center);
            if(!String.IsNullOrEmpty(note))
                Drawing.PaintFitValue(g,note,font,brush,new RectangleF(x,box.Bottom-19,w,15),StringAlignment.Center,StringAlignment.Center);
        }
        Value(g,value,unit,VisualStyle.MetricTone(dark,index,unavailable),quiet,
            new RectangleF(x,box.Y+(String.IsNullOrEmpty(note)?23:18),w,29),20,true);
    }

    internal static void UsageMetric(Graphics g,bool dark,int index,bool unavailable,string label,double? amount,double? tokens,bool weekly)
    {
        string interval=index==1?(weekly?"/日":"/小时"):"";
        string value=amount.HasValue?amount.Value.ToString("0.#",CultureInfo.InvariantCulture):"--";
        Metric(g,dark,index,unavailable,label,value,amount.HasValue?"%"+interval:"",
            PortablePreview.Active?null:TokenSnapshot.Compact(tokens)+" Token"+interval);
    }
}
