using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

internal sealed class TokenDetailRange
{
    internal string Name;internal long Start,End;
    public override string ToString(){return Name;}
}
internal sealed class TokenBreakdown
{
    internal double Input,Cached,Output,Total;
    internal int Records;
    internal bool HasValues;
    internal string Status;
    internal static TokenBreakdown Read(TokenSnapshot source,long start,long end)
    {
        var value=new TokenBreakdown();var issues=new List<string>();
        if(source==null||source.ReadAt<=0){value.Status="尚未读取本机记录，未知数值不按0显示。";return value;}
        value.HasValues=source.Available||source.Points.Count>0;
        if(end<=start){value.HasValues=false;value.Status="该范围尚无已过去时段。";return value;}
        foreach(TokenPoint point in source.Points)if(point.Time>=start&&point.Time<end)
        {value.Input+=point.Input;value.Cached+=point.Cached;value.Output+=point.Output;value.Total+=point.Total;value.Records++;}
        if(value.Records==0&&(start<source.CoveredFrom||source.Partial||!source.Available||start>=source.CoveredUntil))value.HasValues=false;
        if(start<source.CoveredFrom)issues.Add("起始时段超出当前记录范围");
        if(source.Partial)issues.Add(source.ReadIssue??"部分本机记录未能完整读取，以下为已读取部分");
        else if(!source.Available)issues.Add(source.ReadIssue??"最近缓存，等待原计划同步");
        if(end>source.CoveredUntil)issues.Add("统计截至最后读取时刻，之后尚未同步");
        if(Math.Abs(value.Total-value.Input-value.Output)>.5)issues.Add("来源总计与输入加输出不同，保留来源数值");
        value.Status=issues.Count==0?"所选范围的本机记录已覆盖。":String.Join("；",issues.ToArray())+"。";
        return value;
    }
    internal string Number(double value){return HasValues?TokenSnapshot.Exact(value):"--";}
}
internal static class TokenDetails
{
    internal static readonly RectangleF LinkBounds=WidgetLayout.TokenLink;
    internal static bool LinkAt(PointF point){return LinkBounds.Contains(point);}
    internal static TokenSnapshot Copy(TokenSnapshot source)
    {
        if(source==null)return null;
        return new TokenSnapshot {ReadAt=source.ReadAt,CoverageStart=source.CoverageStart,Available=source.Available,Partial=source.Partial,ReadIssue=source.ReadIssue,Points=new List<TokenPoint>(source.Points)};
    }
    internal static List<TokenDetailRange> Ranges(long now)
    {
        var ranges=new List<TokenDetailRange> {new TokenDetailRange {Name="近1小时",Start=now-3600,End=now+1},new TokenDetailRange {Name="近24小时",Start=now-86400,End=now+1}};
        long first=WeeklyView.DayStart(now)-6*86400;
        for(int i=0;i<7;i++){long start=first+i*86400;ranges.Add(new TokenDetailRange {Name=DockDrawing.BeijingTime(start).ToString("M月d日",CultureInfo.InvariantCulture)+(i==6?"（今天）":""),Start=start,End=Math.Min(start+86400,now+1)});}
        return ranges;
    }
    internal static void PaintLink(Graphics g,bool dark)
    {using(var font=Typography.Text(9.5f))using(var ink=new SolidBrush(dark?Color.FromArgb(156,193,247):Color.FromArgb(44,100,167)))g.DrawString("Token明细 ›",font,ink,WidgetLayout.HistoryLocal(LinkBounds));}
    internal static string Time(long at){return DataStatusText.Time(DataStatusText.UnixSeconds(at));}
}
internal sealed class TokenDetailsDialog : Form
{
    private readonly Font body=Typography.Dialog(9.5f),number=Typography.Dialog(12,true);
    private readonly TokenSnapshot snapshot;
    internal readonly ComboBox Scope=new ComboBox();
    private readonly Label range=new Label(),status=new Label();
    internal readonly Label[] Numbers=new Label[4];
    internal TokenDetailsDialog(TokenSnapshot source,int selectedDay,bool dark)
    {
        snapshot=TokenDetails.Copy(source);Text="Token统计明细";AccessibleName=Text;
        Font=body;AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterParent;
        MinimizeBox=MaximizeBox=false;ShowInTaskbar=false;ClientSize=new Size(570,480);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);ForeColor=dark?Color.FromArgb(239,244,251):Color.FromArgb(28,43,63);
        Controls.Add(new Label {Text="本机记录 · 不代表其他设备或服务端账单",Bounds=new Rectangle(20,15,530,24)});
        Scope.Bounds=new Rectangle(20,45,530,29);Scope.DropDownStyle=ComboBoxStyle.DropDownList;
        foreach(var item in TokenDetails.Ranges(UsageHistory.Now()))Scope.Items.Add(item);Controls.Add(Scope);
        range.Bounds=new Rectangle(20,83,530,42);Controls.Add(range);
        Controls.Add(new Label {Text="最后读取："+TokenDetails.Time(snapshot==null?0:snapshot.ReadAt),Bounds=new Rectangle(20,128,530,23)});
        string[] names={"输入（已含缓存）","其中：缓存输入","输出","来源总计"};
        for(int i=0;i<4;i++)
        {
            var panel=new Panel {Bounds=new Rectangle(20,160+i*35,530,31),BackColor=dark?Color.FromArgb(33,43,59):Color.FromArgb(235,241,250)};
            panel.Controls.Add(new Label {Text=names[i],Bounds=new Rectangle(12,6,240,23)});
            Numbers[i]=new Label {Font=number,TextAlign=ContentAlignment.MiddleRight,Bounds=new Rectangle(255,2,260,27)};panel.Controls.Add(Numbers[i]);Controls.Add(panel);
        }
        Controls.Add(new Label {Text="缓存输入属于输入的一部分，不额外相加；输出已含记录中的推理输出。",Bounds=new Rectangle(20,305,530,39)});
        status.Bounds=new Rectangle(20,348,530,84);Controls.Add(status);
        var close=new Button {Text="关闭",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(455,440,95,28)};close.Click+=delegate{Close();};Controls.Add(close);CancelButton=close;
        Scope.SelectedIndexChanged+=delegate{UpdateDetails();};Scope.SelectedIndex=selectedDay>=0&&selectedDay<7?selectedDay+2:0;
    }
    private void UpdateDetails()
    {
        var scope=Scope.SelectedItem as TokenDetailRange;if(scope==null)return;
        TokenBreakdown value=TokenBreakdown.Read(snapshot,scope.Start,scope.End);
        range.Text="所选范围（北京）："+DockDrawing.BeijingTime(scope.Start).ToString("M/d HH:mm:ss")+"—"+DockDrawing.BeijingTime(scope.End-1).ToString("M/d HH:mm:ss")+"\r\n统计按记录时间归属；空白是否为0取决于记录覆盖。";
        double[] values={value.Input,value.Cached,value.Output,value.Total};for(int i=0;i<4;i++)Numbers[i].Text=value.Number(values[i]);
        status.Text=value.Status;
    }
    protected override void Dispose(bool disposing){if(disposing){body.Dispose();number.Dispose();}base.Dispose(disposing);}
}
