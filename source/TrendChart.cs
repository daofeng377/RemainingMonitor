using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

internal static class TrendDisplay
{
    internal static string Value(TrendDay day)
    {
        if(day==null)return "未知";
        string number=day.Total.ToString("0.############################",CultureInfo.InvariantCulture);
        return day.Source=="Codex"?day.Total.ToString("#,0",CultureInfo.InvariantCulture)+" Token":(day.Currency=="CNY"?"¥":day.Currency=="USD"?"$":day.Currency+" ")+number;
    }
    internal static string State(TrendDay day)
    {return day==null?"无记录，未知不按0计算":day.Source=="Codex"?(day.Complete?"全天范围":"部分范围"):"部分观测 · "+DeepSeekChart.Coverage(day.ObservedSeconds);}
    internal static string Detail(TrendDay day,string date)
    {
        if(day==null)return date+" · "+State(null);
        return date+" · "+Value(day)+" · "+State(day)+"\r\n记录范围（北京）："+DockDrawing.BeijingTime(day.From).ToString("M/d HH:mm:ss")+"—"+DockDrawing.BeijingTime(day.Until).ToString("M/d HH:mm:ss");
    }
}

internal sealed class TrendChart:Control
{
    internal List<TrendDay> Rows=new List<TrendDay>();
    internal int Days=30;
    internal long Now;
    internal bool Dark;
    internal Action<string,TrendDay> DayClicked;
    internal Action<string> DayHovered;
    internal string SelectedDate;
    private int hot=-1;
    private readonly ToolTip tip=new ToolTip {InitialDelay=700,ReshowDelay=300,AutoPopDelay=10000};
    internal TrendChart(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);AccessibleName="每日用量趋势，点击日期柱定位明细";}
    internal int ColumnAt(Point point)
    {return point.X<8||point.X>=Width-8||point.Y<20||point.Y>=Height-18?-1:Math.Min(Days-1,(point.X-8)*Days/Math.Max(1,Width-16));}
    internal string DateAt(int column)
    {return DockDrawing.BeijingTime(DeepSeekHistory.DayStart(Now)-(Days-1-column)*86400L).ToString("yyyy-MM-dd");}
    internal TrendDay Find(string date){return Rows.Find(delegate(TrendDay d){return d.Date==date;});}
    internal void RefreshData(bool keepHover)
    {
        if(!keepHover)hot=-1;
        string text=hot<0?"":TrendDisplay.Detail(Find(DateAt(hot)),DateAt(hot));tip.SetToolTip(this,text);
        if(hot>=0&&DayHovered!=null)DayHovered(text);Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);int column=ColumnAt(e.Location);if(column==hot)return;hot=column;
        string text=column<0?"":TrendDisplay.Detail(Find(DateAt(column)),DateAt(column));tip.SetToolTip(this,text);if(DayHovered!=null)DayHovered(text);
        Cursor=column>=0&&Find(DateAt(column))!=null?Cursors.Hand:Cursors.Default;Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=-1;tip.SetToolTip(this,"");if(DayHovered!=null)DayHovered("");Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);if(e.Button!=MouseButtons.Left)return;int column=ColumnAt(e.Location);if(column<0)return;
        SelectedDate=DateAt(column);if(DayClicked!=null)DayClicked(SelectedDate,Find(SelectedDate));Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        Color ink=Dark?Color.FromArgb(118,183,242):Color.FromArgb(42,120,185),muted=Dark?Color.FromArgb(151,167,188):Color.FromArgb(102,117,137);
        decimal maximum=0;foreach(var row in Rows)maximum=Math.Max(maximum,row.Total);
        float width=(Width-16f)/Days,floor=Height-23,available=Math.Max(1,floor-29);
        using(var solid=new SolidBrush(ink))using(var hatch=new HatchBrush(HatchStyle.ForwardDiagonal,ink,BackColor))
        using(var quiet=new SolidBrush(muted))using(var pen=new Pen(muted))using(var selected=new Pen(ink,1.5f))
        {
            g.DrawString("实色：全天  /  斜线：部分  /  短线：零消耗  /  空心：无记录",Font,quiet,8,0);
            g.DrawLine(pen,8,floor,Width-8,floor);
            for(int i=0;i<Days;i++)
            {
                string date=DateAt(i);var row=Find(date);float x=8+i*width+1,w=Math.Max(2,width-2);
                if(i==hot||date==SelectedDate)g.DrawRectangle(selected,x,23,w,Math.Max(1,floor-21));
                if(row==null){g.DrawRectangle(pen,x,floor-4,Math.Min(4,w),3);continue;}
                if(row.Total==0){g.FillRectangle(solid,x,floor-2,w,2);continue;}
                float height=maximum==0?2:(float)(row.Total/maximum)*(available-2)+2;
                g.FillRectangle(row.Complete?solid:(Brush)hatch,x,floor-height,w,height);
            }
            g.DrawString(DateAt(0).Substring(5),Font,quiet,8,Height-18);
            using(var right=new StringFormat {Alignment=StringAlignment.Far})g.DrawString("今日 "+DateAt(Days-1).Substring(5),Font,quiet,new RectangleF(0,Height-18,Width-8,18),right);
        }
    }
    protected override void Dispose(bool disposing){if(disposing)tip.Dispose();base.Dispose(disposing);}
}
