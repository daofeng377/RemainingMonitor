using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

[Flags]
internal enum RefreshTargets { None=0, Battery=1, Usage=2, DeepSeek=4, Nba=8, PremierLeague=16, Peripherals=32, LegacySources=Battery|Usage|DeepSeek }

// Recovery is a one-off catch-up, independent of the user's approved intervals.
internal sealed class RefreshRecovery
{
    internal RefreshTargets Pending;
    internal DateTime DueUtc=DateTime.MaxValue;
    private DateTime lastDispatch=DateTime.MinValue;
    internal RefreshTargets Request(RefreshTargets targets,DateTime now)
    {
        RefreshTargets added=targets&~Pending;
        if(Pending==RefreshTargets.None)DueUtc=NextDue(now);
        Pending|=targets;
        return added;
    }
    private DateTime NextDue(DateTime now)
    {
        if(now<lastDispatch)lastDispatch=DateTime.MinValue;
        return now.AddSeconds(2)>lastDispatch.AddSeconds(10)?now.AddSeconds(2):lastDispatch.AddSeconds(10);
    }
    internal void Resume(DateTime now){if(Pending!=RefreshTargets.None)DueUtc=NextDue(now);}
    internal void Expedite(DateTime now){if(Pending!=RefreshTargets.None)DueUtc=now;}
    internal bool Waiting(RefreshTargets target,DateTime now){return (Pending&target)!=0&&now<DueUtc;}
    internal DateTime RetryAt(DateTime now){return Pending!=RefreshTargets.None&&DueUtc>now?DueUtc:now;}
    internal RefreshTargets Take(DateTime now)
    {
        if(Pending==RefreshTargets.None||now<DueUtc)return RefreshTargets.None;
        RefreshTargets targets=Pending;Pending=RefreshTargets.None;DueUtc=DateTime.MaxValue;lastDispatch=now;return targets;
    }
}

internal sealed class DataStatusItem
{
    internal string Name,State,TimeLabel,Detail;
    internal DateTimeOffset? Time;
    internal RefreshTargets Target;
    internal bool Warning, Retry, Busy, CanRefresh;
}

internal static class DataStatusText
{
    internal static DateTimeOffset? UnixSeconds(long value)
    {
        if(value<=0)return null;
        try{return new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero).AddSeconds(value);}catch(ArgumentOutOfRangeException){return null;}
    }
    internal static DateTimeOffset? UnixMilliseconds(long value)
    {
        if(value<=0)return null;
        try{return new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero).AddMilliseconds(value);}catch(ArgumentOutOfRangeException){return null;}
    }
    internal static bool ValidTime(DateTimeOffset? value,DateTimeOffset now)
    {return value.HasValue&&value.Value.Year>=2000&&value.Value<=now.AddMinutes(1);}
    internal static string Time(DateTimeOffset? value)
    {return ValidTime(value,DateTimeOffset.UtcNow)?value.Value.ToLocalTime().ToString("yyyy/M/d HH:mm:ss",CultureInfo.InvariantCulture):"尚无有效记录";}
    internal static string Recent(bool hasData,string state)
    {return state+(hasData?" · 最近记录":"");}
    internal static readonly RectangleF LinkBounds=WidgetLayout.StatusLink;
    internal static bool LinkAt(PointF point){return LinkBounds.Contains(point);}
    internal static void PaintLink(Graphics g,bool dark)
    {
        using(var font=Typography.Text(9.5f))
        using(var brush=new SolidBrush(dark?Color.FromArgb(156,193,247):Color.FromArgb(44,100,167)))
        using(var center=new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center, FormatFlags=StringFormatFlags.NoWrap })
            g.DrawString(PortableQuota.Live?"刷新 ↻":"更新详情 ›",font,brush,LinkBounds,center);
    }
}

internal sealed class DataStatusDialog : Form
{
    private readonly Func<DataStatusItem[]> read;
    private readonly Label[] names,states,times,details;
    private readonly Button[] refreshButtons;
    private readonly bool[] requested;
    private readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    private readonly Font heading=Typography.Dialog(11,true),body=Typography.Dialog(9.5f);
    private readonly Color normalDetail,warningDetail;
    private readonly Func<string> readNotice;
    private readonly Label intro;
    private readonly Panel[] cards;
    private readonly Button close;
    private Button storage,diagnostics,incidents;
    internal DataStatusDialog(Func<DataStatusItem[]> readStatus,bool dark,Action openStorage=null,Func<string> readHealthNotice=null,Action runDiagnostics=null,Action openIncidents=null,Action<IWin32Window> openCrests=null,Func<RefreshTargets,bool> refreshSource=null)
    {
        read=readStatus;readNotice=readHealthNotice;Text="更新详情";AccessibleName=Text;
        int count=readStatus().Length;
        names=new Label[count];states=new Label[count];times=new Label[count];details=new Label[count];cards=new Panel[count];
        refreshButtons=new Button[count];requested=new bool[count];
        int actionY=402+(count-4)*85;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;Font=body;
        FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterParent;
        MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(540,actionY+44);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);
        ForeColor=dark?Color.FromArgb(239,244,251):Color.FromArgb(28,43,63);
        normalDetail=VisualStyle.SecondaryText(dark);warningDetail=dark?Color.FromArgb(244,194,91):Color.FromArgb(133,82,9);
        intro=new Label {Text="查看数据状态与时间；刷新间隔沿用现有设置。",AutoSize=false,Bounds=new Rectangle(22,16,496,25)};Controls.Add(intro);
        if(openCrests!=null)
        {
            intro.Width=387;
            var crests=new Button {Text="队徽版本…",Bounds=new Rectangle(414,12,104,28)};
            crests.Click+=delegate{openCrests(this);};Controls.Add(crests);
        }
        for(int i=0;i<cards.Length;i++)
        {
            int y=48+i*85;
            var card=cards[i]=new Panel {Bounds=new Rectangle(20,y,500,79),BackColor=dark?Color.FromArgb(33,43,59):Color.FromArgb(235,241,250)};Controls.Add(card);
            names[i]=new Label {Font=heading,Bounds=new Rectangle(12,9,130,22)};
            states[i]=new Label {Bounds=new Rectangle(145,11,342,21),AutoEllipsis=true};
            times[i]=new Label {Bounds=new Rectangle(12,33,475,20)};
            details[i]=new Label {Bounds=new Rectangle(12,55,475,20),ForeColor=VisualStyle.SecondaryText(dark)};
            card.Controls.AddRange(new Control[]{names[i],states[i],times[i],details[i]});
            if(refreshSource==null)continue;
            int index=i;
            var button=refreshButtons[i]=new Button {Bounds=new Rectangle(402,6,85,27),FlatStyle=FlatStyle.Flat,
                BackColor=dark?Color.FromArgb(44,58,79):Color.FromArgb(224,235,250),UseVisualStyleBackColor=false,Visible=false};
            button.FlatAppearance.BorderColor=dark?Color.FromArgb(86,110,143):Color.FromArgb(153,178,214);
            button.Click+=delegate
            {
                if(button.Tag is RefreshTargets && refreshSource((RefreshTargets)button.Tag))requested[index]=true;
                UpdateRows();
            };
            card.Controls.Add(button);
        }
        close=new Button {Text="关闭",Bounds=new Rectangle(425,actionY,95,29),DialogResult=DialogResult.Cancel};
        Controls.Add(close);CancelButton=close;
        if(openStorage!=null){storage=new Button {Text="保存与备份…",Bounds=new Rectangle(20,actionY,130,29)};storage.Click+=delegate{openStorage();};Controls.Add(storage);}
        if(runDiagnostics!=null){diagnostics=new Button {Text="运行检查…",Bounds=new Rectangle(165,actionY,125,29)};diagnostics.Click+=delegate{runDiagnostics();};Controls.Add(diagnostics);}
        if(openIncidents!=null){incidents=new Button {Text="异常记录…",Bounds=new Rectangle(302,actionY,110,29)};incidents.Click+=delegate{openIncidents();};Controls.Add(incidents);}
        timer.Interval=1000;timer.Tick+=delegate{UpdateRows();};
        Shown+=delegate{UpdateRows();timer.Start();};UpdateRows();
    }
    private void UpdateRows()
    {
        string notice=readNotice==null?"":readNotice()??"";
        intro.Text=notice.Length==0?"查看数据状态与时间；刷新间隔沿用现有设置。":notice;
        intro.ForeColor=notice.Length==0?ForeColor:warningDetail;
        int required=Math.Max(intro.Font.Height+8,TextRenderer.MeasureText(intro.Text,intro.Font,new Size(intro.Width,Int32.MaxValue),TextFormatFlags.WordBreak).Height+4);
        int change=required-intro.Height;
        if(change!=0){intro.Height+=change;foreach(var card in cards)card.Top+=change;close.Top+=change;if(storage!=null)storage.Top+=change;if(diagnostics!=null)diagnostics.Top+=change;if(incidents!=null)incidents.Top+=change;ClientSize=new Size(ClientSize.Width,ClientSize.Height+change);}
        DataStatusItem[] rows=read();
        for(int i=0;i<cards.Length&&i<rows.Length;i++)
        {
            DataStatusItem row=rows[i];names[i].Text=row.Name;states[i].Text=row.State;
            times[i].Text=row.TimeLabel+"："+DataStatusText.Time(row.Time);details[i].Text=row.Detail;
            details[i].ForeColor=row.Warning?warningDetail:normalDetail;
            var button=refreshButtons[i];
            if(button==null)continue;
            bool show=row.Target!=RefreshTargets.None&&(row.Retry||requested[i]);
            button.Tag=row.Target;
            button.Visible=show;
            button.Enabled=row.CanRefresh;
            button.Text=row.Busy?"刷新中":row.Retry?"重试":"刷新";
            button.AccessibleName=button.Text+" "+row.Name;
            states[i].Width=(show?button.Left-8:times[i].Right)-states[i].Left;
        }
    }
    protected override void Dispose(bool disposing)
    {if(disposing){timer.Stop();timer.Dispose();heading.Dispose();body.Dispose();}base.Dispose(disposing);}
}
