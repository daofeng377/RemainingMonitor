using System;
using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyInformationalVersion("2026.12.23.2")]

internal enum FeedbackKind { Peripheral, Quota, Layout, Performance, Startup, Suggestion, Other }

// No free-form device, account, exception, log or file data enters the generated report.
internal sealed class FeedbackReport
{
    // A repository slug only. Keep empty for offline releases.
    internal const string Repository="daofeng377/RemainingMonitor";
    internal static readonly string[] Categories={"外设电量","AI 额度","悬浮组件","软件性能","启动异常","功能建议","其他问题"};
    internal readonly string Title,Body,Tip;
    internal readonly FeedbackKind Kind;
    internal FeedbackReport(FeedbackKind kind,PeripheralGlyph glyph=PeripheralGlyph.Unknown,
        string connection=null,string state=null,int scale=0,bool dock=false,bool corner=false)
    {
        Kind=kind;
        string result;
        switch(kind){
        case FeedbackKind.Peripheral:
            string device=glyph==PeripheralGlyph.Headphones?"耳机":glyph==PeripheralGlyph.Mouse?"鼠标":
                glyph==PeripheralGlyph.Keyboard?"键盘":glyph==PeripheralGlyph.Gamepad?"手柄":"外设";
            string link=connection!=null&&connection.StartsWith("蓝牙")?"蓝牙":
                connection!=null&&connection.StartsWith("USB")?"USB / HID":
                connection=="手柄 · 系统电量"?"系统手柄":"连接方式未知";
            bool connected=state=="已连接 · 暂无电量";
            Title=device+(connected?"已连接，但未读到电量":"电量读取异常");
            result=device+" / "+link+" / "+(connected?"已连接，未返回电量":state=="已断开"?"已断开":"读数待确认");
            Tip="请先唤醒设备并重新检测。部分连接方式不提供电量。";break;
        case FeedbackKind.Quota:
            string reason=state=="请登录 Codex"?"需要登录":state=="未找到 Codex"?"未找到客户端":
                state=="未提供适用额度"?"未返回支持的周期":state=="更新失败"?"查询失败":"待补充";
            Title="Codex 额度"+(reason=="待补充"?"反馈":" · "+reason);
            result="Codex / "+reason;
            Tip=reason=="未找到客户端"?"请先安装 Windows 版 Codex，再重新检测。":"请确认 Codex 已登录且网络正常，再点击刷新。";break;
        case FeedbackKind.Layout:
            Title="悬浮组件显示问题";
            result=Screen.AllScreens.Length+" 个屏幕 / "+(scale>0?scale+"% 缩放":"缩放未知")+" / "+(corner?"转角":dock?"小条":"展开面板");
            Tip="请补充拖动方向、所在屏幕或出现问题的操作。";break;
        case FeedbackKind.Performance:
            Title="运行性能反馈";result="暂无资源读数";
            try{using(var process=Process.GetCurrentProcess()){
                result="工作集 "+process.WorkingSet64/1048576+" MiB / 已运行 "+Math.Max(0,(int)(DateTime.Now-process.StartTime).TotalMinutes)+" 分钟";
            }}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            Tip="这是一次内存快照，请补充卡顿发生时的操作。";break;
        case FeedbackKind.Startup:
            Title="启动异常反馈";result=state=="首次检测"?"首次配置 / 检测未完成":"已进入主界面 / 上次启动原因未知";
            Tip="请说明是首次启动、重新打开还是电脑唤醒后出现。";break;
        case FeedbackKind.Suggestion:
            Title="功能建议";result="请在补充说明中描述希望解决的问题。";Tip="例如，希望增加哪一种外设或展示项目？";break;
        default:
            Title="其他问题";result="请补充现象与复现步骤。";Tip="建议写明做了什么、期望结果和实际现象。";break;
        }
        // Compatibility manifests can make Environment.OSVersion report Windows 8.
        string system="Windows";
        try{
            var os=FileVersionInfo.GetVersionInfo(System.IO.Path.Combine(Environment.SystemDirectory,"kernel32.dll"));
            if(os.ProductMajorPart==10)system=os.ProductBuildPart>=22000?"Windows 11":"Windows 10";
            else if(os.ProductMajorPart==6)system=os.ProductMinorPart==3?"Windows 8.1":os.ProductMinorPart==2?"Windows 8":"Windows";
        }catch(System.IO.IOException){}catch(System.ComponentModel.Win32Exception){}catch(UnauthorizedAccessException){}
        var version=(System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
            typeof(FeedbackReport).Assembly,typeof(System.Reflection.AssemblyInformationalVersionAttribute));
        Body="问题分类    "+Categories[(int)kind]+"\r\n使用环境    "+system+" · "+(Environment.Is64BitOperatingSystem?"64":"32")+" 位 · 便携版"+
            "\r\n程序版本    "+(version==null?"开发版":version.InformationalVersion)+"\r\n检测结果    "+result;
    }
    internal string Summary(string note)
    {
        return Title+"\r\n"+Body+(String.IsNullOrWhiteSpace(note)?"":"\r\n补充说明    "+note.Trim());
    }
    internal static bool Configured(string repo)
    {
        return repo!=null&&Regex.IsMatch(repo,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_-][A-Za-z0-9_.-]{0,99}\z");
    }
    internal string Issue(string repo,string note)
    {
        if(!Configured(repo))return null;
        string body=Body+(String.IsNullOrWhiteSpace(note)?"":"\r\n补充说明    "+note.Trim());
        string url="https://github.com/"+repo+"/issues/new?title="+Uri.EscapeDataString(Title)+"&body="+Uri.EscapeDataString(body);
        return url.Length<=1900?url:null;
    }
}

internal sealed class FeedbackDialog:Form
{
    private readonly Button category=new Button{FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
    private readonly ContextMenuStrip choices=new ContextMenuStrip();
    private readonly Label heading=new Label(),tip=new Label(),summary=new Label(),notice=new Label();
    private readonly TextBox note=new TextBox{Multiline=true,MaxLength=500,ScrollBars=ScrollBars.Vertical,AccessibleName="补充说明"};
    private readonly Button copy=new Button(),send=new Button(),cancel=new Button();
    private readonly Font body=Typography.Dialog(10),large=Typography.Dialog(14,true);
    private FeedbackReport report;
    internal FeedbackDialog(bool dark,FeedbackReport first,Func<FeedbackKind,FeedbackReport> create=null)
    {
        Text="余量监控 · 反馈问题";StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=MaximizeBox=false;
        AutoScaleMode=AutoScaleMode.None;Font=body;
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        float z=DisplayPlacement.TargetScale(DisplayPlacement.Describe(Screen.FromPoint(Cursor.Position)),1);
        Func<int,int> p=i=>(int)Math.Round(z*i);
        ClientSize=new Size(Math.Min(area.Width-42,p(584)),Math.Min(area.Height-p(64),p(502)));
        AutoScroll=true;
        BackColor=dark?Color.FromArgb(25,35,51):Color.FromArgb(245,248,252);
        ForeColor=VisualStyle.Text(dark);
        var accent=dark?Color.FromArgb(101,225,197):Color.FromArgb(14,113,94);
        var card=dark?Color.FromArgb(16,27,43):Color.White;
        Action<Control,int,int,int,int> place=(c,x,y,w,h)=>{c.SetBounds(p(x),p(y),p(w),p(h));Controls.Add(c);};
        place(new Label{Text="反馈问题    /    本地预览",ForeColor=accent},22,22,300,26);
        category.FlatAppearance.BorderSize=0;category.BackColor=card;category.ForeColor=ForeColor;
        category.AccessibleName="问题分类";place(category,396,12,164,34);
        category.Click+=delegate{choices.Show(category,new Point(0,category.Height));};
        heading.Font=large;place(heading,20,60,544,32);
        tip.ForeColor=VisualStyle.SecondaryText(dark);place(tip,22,97,540,29);
        summary.BackColor=card;summary.Padding=new Padding(p(12));summary.UseMnemonic=false;
        place(summary,22,131,540,122);
        place(new Label{Text="补充说明（选填，会随摘要一起复制或发送）"},22,269,540,24);
        note.BackColor=card;note.ForeColor=ForeColor;place(note,22,296,540,62);
        place(new Label{Text="自动摘要不含设备名、账号、额度或日志。请勿填写敏感信息。",ForeColor=VisualStyle.SecondaryText(dark)},22,370,540,27);
        notice.ForeColor=accent;place(notice,22,398,540,34);
        cancel.Text="取消";cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
        copy.Text="复制摘要";send.Text="打开 GitHub 并预填";
        foreach(Button button in new[]{copy,send,cancel}){
            button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderSize=0;button.BackColor=VisualStyle.Edge(dark);
            button.ForeColor=ForeColor;button.Cursor=Cursors.Hand;
        }
        bool configured=FeedbackReport.Configured(FeedbackReport.Repository);
        var primary=configured?send:copy;
        primary.BackColor=accent;primary.ForeColor=dark?card:Color.White;
        place(cancel,22,441,80,40);place(copy,230,441,130,40);place(send,370,441,192,40);
        if(!configured){
            send.Visible=false;
            place(new Label{Text="仓库尚未配置",ForeColor=VisualStyle.SecondaryText(dark),BackColor=card,TextAlign=ContentAlignment.MiddleCenter},370,441,192,40);
        }
        Action<FeedbackKind> select=delegate(FeedbackKind kind){
            report=kind==first.Kind?first:create==null?new FeedbackReport(kind):create(kind);
            category.Text=FeedbackReport.Categories[(int)kind]+"    ▾";
            heading.Text=report.Title;tip.Text=report.Tip;summary.Text=report.Body;UpdateNotice();
        };
        for(int i=0;i<FeedbackReport.Categories.Length;i++){
            FeedbackKind kind=(FeedbackKind)i;
            choices.Items.Add(FeedbackReport.Categories[i],null,delegate{select(kind);});
        }
        select(first.Kind);
        note.TextChanged+=delegate{UpdateNotice();};
        copy.Click+=delegate{
            try{Clipboard.SetDataObject(report.Summary(note.Text),true,3,80);notice.Text="已复制摘要，没有发送任何内容。";}
            catch(System.Runtime.InteropServices.ExternalException){notice.Text="剪贴板正忙，请重试。";}
        };
        send.Click+=delegate{
            string url=report.Issue(FeedbackReport.Repository,note.Text);
            if(url==null)return;
            try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
            catch(System.ComponentModel.Win32Exception){notice.Text="未能打开浏览器，请复制摘要。";}
            catch(InvalidOperationException){notice.Text="未能打开浏览器，请复制摘要。";}
        };
    }
    private void UpdateNotice()
    {
        send.Enabled=report.Issue(FeedbackReport.Repository,note.Text)!=null;
        notice.Text=send.Enabled?"打开后内容会进入浏览器网址并送至 GitHub，提交后才公开。":
            FeedbackReport.Configured(FeedbackReport.Repository)?"内容较长，请复制摘要后手动提交。":"仓库尚未配置。可以复制摘要，手动发送给开发者。";
    }
    protected override void Dispose(bool disposing){base.Dispose(disposing);if(disposing){choices.Dispose();large.Dispose();body.Dispose();}}
}

internal sealed partial class BatteryWidget
{
    private bool FeedbackDevice(out DisplayItem item,out PeripheralReading reading)
    {
        foreach(var candidate in displayItems.Devices){
            if(!displayItems.Shows(candidate))continue;
            PeripheralReading value;
            if(peripherals.TryGetValue(displayItems.DeviceKey(candidate),out value)&&value!=null&&!value.Live&&
                (value.Status=="已连接 · 暂无电量"||value.Status=="状态暂不可用"||value.Status=="配对列表中未找到"||
                 (value.Status??"").StartsWith("读取中断"))){
                item=candidate;reading=value;return true;
            }
        }
        item=default(DisplayItem);reading=null;return false;
    }
    private bool QuotaProblem {get{return PortableQuota.Live&&WatchQuota&&usageError!=null;}}
    private FeedbackKind CurrentProblem()
    {
        if(QuotaProblem)return FeedbackKind.Quota;
        DisplayItem item;PeripheralReading value;
        return FeedbackDevice(out item,out value)?FeedbackKind.Peripheral:FeedbackKind.Other;
    }
    private FeedbackReport ForFeedback(FeedbackKind kind)
    {
        DisplayItem item;PeripheralReading value;
        if(kind==FeedbackKind.Peripheral&&FeedbackDevice(out item,out value))
            return new FeedbackReport(kind,value.Headset?PeripheralGlyph.Headphones:displayItems.DeviceGlyph(item),value.FeedbackSource,value.Status);
        return new FeedbackReport(kind,state:kind==FeedbackKind.Quota&&QuotaProblem?usageError:null,
            scale:(int)Math.Round(100*scale),dock:dockEnabled&&!dockExpanded,corner:dockCorner!=DockCorner.None);
    }
    private void OpenFeedback(FeedbackKind kind)
    {
        if(dataStatusOpen||settingsOpen||IsDisposed||Disposing)return;
        dataStatusOpen=true;UpdateHoverPolling();
        try{using(var d=new FeedbackDialog(dark,ForFeedback(kind),ForFeedback))d.ShowDialog(this);}
        finally{dataStatusOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }
    private RectangleF FeedbackBounds()
    {
        if(!PortablePreview.Active||CurrentProblem()==FeedbackKind.Other)return RectangleF.Empty;
        var link=displayItems.Layout.Details;
        return new RectangleF(link.X-60,link.Y,57,displayItems.Layout.StandardTop?link.Height:16);
    }
    private void PaintFeedbackLink(Graphics g)
    {
        RectangleF bounds=FeedbackBounds();
        if(bounds.IsEmpty)return;
        using(var brush=new SolidBrush(dark?Color.FromArgb(101,225,197):Color.FromArgb(12,104,85)))
        using(var font=Typography.Text(9))
        using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap})
            g.DrawString("反馈问题",font,brush,bounds,format);
    }
}
