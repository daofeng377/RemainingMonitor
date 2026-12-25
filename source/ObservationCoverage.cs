using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

internal struct ObservationInterval
{
    internal long Start,End;
    internal ObservationInterval(long start,long end){Start=start;End=end;}
}

internal sealed class ObservationCoverage
{
    internal long Start,End,CoveredSeconds;
    internal double? Used;
    internal readonly List<ObservationInterval> Gaps=new List<ObservationInterval>();
    internal long MissingSeconds {get{return Math.Max(0,End-Start-CoveredSeconds);}}
    internal bool Complete {get{return End>Start&&MissingSeconds==0;}}
    internal string State {get{return End<=Start?"尚无已过去时段":!Used.HasValue?"无有效额度记录":Complete?"额度覆盖完整":"额度部分记录";}}
    internal static ObservationCoverage Read(UsageHistory history,bool weekly,long start,long end)
    {
        var result=new ObservationCoverage {Start=start,End=Math.Max(start,end)};
        if(end<=start)return result;
        var intervals=new List<ObservationInterval>();double used=0;bool any=false;
        for(int i=1;i<history.Points.Count;i++)
        {
            UsagePoint a=history.Points[i-1],b=history.Points[i];
            // Match Sum's whole-pair boundary rule; do not allocate reset/cross-day gaps.
            if(a.Time<start||b.Time>end)continue;
            double? drop=UsageHistory.Delta(a,b,weekly);
            if(!drop.HasValue||Double.IsNaN(drop.Value)||Double.IsInfinity(drop.Value))continue;
            used+=drop.Value;any=true;intervals.Add(new ObservationInterval(a.Time,b.Time));
        }
        result.Used=any?(double?)used:null;
        intervals.Sort(delegate(ObservationInterval a,ObservationInterval b){return a.Start.CompareTo(b.Start);});
        long cursor=start;
        foreach(ObservationInterval interval in intervals)
        {
            if(interval.Start>cursor)result.Gaps.Add(new ObservationInterval(cursor,interval.Start));
            if(interval.End>cursor){result.CoveredSeconds+=interval.End-Math.Max(cursor,interval.Start);cursor=interval.End;}
        }
        if(cursor<end)result.Gaps.Add(new ObservationInterval(cursor,end));
        return result;
    }
    internal static string Duration(long seconds)
    {
        seconds=Math.Max(0,seconds);long hours=seconds/3600,minutes=seconds%3600/60,rest=seconds%60;
        return (hours>0?hours+"时":"")+(minutes>0?minutes+"分":"")+(rest>0||seconds==0?rest+"秒":"");
    }
    internal string Summary()
    {return "有效 "+Duration(CoveredSeconds)+" · 未覆盖 "+Duration(MissingSeconds)+" · 点击日期看时段";}
    internal string Range(ObservationInterval interval)
    {
        DateTimeOffset from=DockDrawing.BeijingTime(interval.Start),to=DockDrawing.BeijingTime(interval.End);
        bool midnight=interval.End==WeeklyView.DayStart(interval.Start)+86400;
        return from.ToString("HH:mm:ss",CultureInfo.InvariantCulture)+"—"+(midnight?"24:00:00":to.ToString("HH:mm:ss",CultureInfo.InvariantCulture));
    }
}

internal sealed class ObservationCoverageDialog : Form
{
    private readonly Font body=Typography.Dialog(9.5f),heading=Typography.Dialog(11,true);
    internal readonly ListView GapList=new ListView();
    internal ObservationCoverageDialog(ObservationCoverage coverage,bool dark)
    {
        Text=DockDrawing.BeijingTime(coverage.Start).ToString("M月d日",CultureInfo.InvariantCulture)+" · 额度记录覆盖";
        AccessibleName=Text;Font=body;AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterParent;
        MinimizeBox=MaximizeBox=false;ShowInTaskbar=false;ClientSize=new Size(550,450);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);
        ForeColor=dark?Color.FromArgb(239,244,251):Color.FromArgb(28,43,63);
        Controls.Add(new Label {Text=coverage.State,Font=heading,Bounds=new Rectangle(20,16,510,24)});
        Controls.Add(new Label {Text="有效记录 "+ObservationCoverage.Duration(coverage.CoveredSeconds)+"；未覆盖 "+ObservationCoverage.Duration(coverage.MissingSeconds),Bounds=new Rectangle(20,47,510,23)});
        Controls.Add(new Label {Text="统计范围（北京）："+coverage.Range(new ObservationInterval(coverage.Start,coverage.End))+"，按打开时的记录",Bounds=new Rectangle(20,74,510,23)});
        GapList.Bounds=new Rectangle(20,106,510,245);GapList.View=View.Details;
        GapList.FullRowSelect=true;GapList.MultiSelect=false;GapList.HeaderStyle=ColumnHeaderStyle.Nonclickable;
        GapList.BackColor=dark?Color.FromArgb(33,43,59):Color.White;GapList.ForeColor=ForeColor;
        GapList.Columns.Add("未覆盖时段（北京时间）",330);GapList.Columns.Add("时长",150);
        GapList.BeginUpdate();
        foreach(ObservationInterval gap in coverage.Gaps)
        {var item=new ListViewItem(coverage.Range(gap));item.SubItems.Add(ObservationCoverage.Duration(gap.End-gap.Start));GapList.Items.Add(item);}
        if(coverage.Gaps.Count==0)GapList.Items.Add(coverage.End<=coverage.Start?"尚无已过去时段":"没有未覆盖时段");
        GapList.EndUpdate();Controls.Add(GapList);
        Controls.Add(new Label {Text="只统计能判断额度变化的时段；未覆盖不能当作零消耗。\r\n此处说明额度记录，Token覆盖情况独立显示。",Bounds=new Rectangle(20,363,510,42)});
        var close=new Button {Text="关闭",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(435,412,95,28)};
        close.Click+=delegate{Close();};
        Controls.Add(close);CancelButton=close;
    }
    protected override void Dispose(bool disposing)
    {if(disposing){body.Dispose();heading.Dispose();}base.Dispose(disposing);}
}
