using System;
using System.Drawing;
using System.Windows.Forms;

internal enum WidgetExpansionMode { Hover,Click,Locked }

internal sealed class WidgetPreferences
{
    internal WidgetExpansionMode Expansion;
    internal string Theme="Dark";
    internal bool PositionLocked,KeepOnTop,Visible=true,ResetPosition;
    internal bool FullscreenAutoHide=true;
    internal DisplayItems Display;
}

internal sealed class WidgetSettingsDialog : Form
{
    internal readonly ComboBox Mode=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    internal readonly ComboBox Theme=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
    internal readonly CheckBox PositionLock=new CheckBox {Text="锁定位置",AutoSize=true};
    internal readonly CheckBox KeepOnTop=new CheckBox {Text="窗口置顶",AutoSize=true};
    internal readonly CheckBox FullscreenAutoHide=new CheckBox {Text="全屏时自动隐藏",AutoSize=true,
        AccessibleDescription="其他应用在组件所在屏幕全屏时暂时隐藏，退出全屏后恢复。"};
    internal readonly CheckBox ShowComponent=new CheckBox {Text="显示桌面组件",AutoSize=true};
    internal readonly Button ResetPosition=new Button {Text="恢复默认位置",AutoSize=true,FlatStyle=FlatStyle.Flat};
    internal readonly Button ApplyButton=new Button {Text="应用设置",DialogResult=DialogResult.OK,AutoSize=true,FlatStyle=FlatStyle.Flat,Padding=new Padding(12,4,12,4)};
    internal readonly Button CancelAction=new Button {Text="取消",DialogResult=DialogResult.Cancel,AutoSize=true,FlatStyle=FlatStyle.Flat,Padding=new Padding(12,4,12,4)};
    private readonly Label modeHint=new Label {Dock=DockStyle.Fill,AutoSize=false};
    private readonly Label resetHint=new Label {Dock=DockStyle.Fill,AutoSize=false};
    private readonly Font body=Typography.Dialog(10),heading=Typography.Dialog(16,true);
    private bool resetRequested;
    private DisplayItems editedDisplay;
    internal SportsOptions WelcomeTeams { get; private set; }
    internal WidgetPreferences Preferences
    {
        get {return new WidgetPreferences {Expansion=(WidgetExpansionMode)Math.Max(0,Mode.SelectedIndex),Theme=new[]{"Dark","Light","System"}[Math.Max(0,Theme.SelectedIndex)],PositionLocked=PositionLock.Checked,KeepOnTop=KeepOnTop.Checked,FullscreenAutoHide=FullscreenAutoHide.Checked,Visible=ShowComponent.Checked,ResetPosition=resetRequested&&!PositionLock.Checked,Display=editedDisplay};}
    }
    internal WidgetSettingsDialog(WidgetPreferences current,bool dark,Action<IWin32Window> openSports=null)
    {
        Text="余量监控设置";Font=body;Icon=Drawing.CreateAppIcon();
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(520,581);FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterScreen;
        BackColor=dark?Color.FromArgb(25,32,43):Color.FromArgb(248,250,253);
        ForeColor=dark?Color.FromArgb(237,242,249):Color.FromArgb(35,48,65);
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(24,20,24,16),ColumnCount=2,RowCount=13};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,104));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(int height in new[]{38,34,36,54,36,36,36,36,36,38,48,40,48})layout.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
        var title=new Label {Text="交互与外观",Font=heading,Dock=DockStyle.Fill};layout.Controls.Add(title,0,0);layout.SetColumnSpan(title,2);
        var intro=new Label {Text="更改后点击“应用设置”；取消或关闭窗口保留原设置。",Dock=DockStyle.Fill};layout.Controls.Add(intro,0,1);layout.SetColumnSpan(intro,2);
        layout.Controls.Add(new Label {Text="展开方式",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,2);layout.Controls.Add(Mode,1,2);
        layout.Controls.Add(modeHint,1,3);
        layout.Controls.Add(new Label {Text="外观模式",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,4);layout.Controls.Add(Theme,1,4);
        layout.Controls.Add(PositionLock,1,5);layout.Controls.Add(KeepOnTop,1,6);
        layout.Controls.Add(FullscreenAutoHide,1,7);layout.Controls.Add(ShowComponent,1,8);
        layout.Controls.Add(new Label {Text="默认位置",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,9);layout.Controls.Add(ResetPosition,1,9);
        layout.Controls.Add(resetHint,0,10);layout.SetColumnSpan(resetHint,2);
        var display=new Button {Text="显示项目…",AutoSize=true,FlatStyle=FlatStyle.Flat};
        display.Click+=delegate
        {
            using(var dialog=new DisplayItemsDialog(editedDisplay??current.Display??DisplayItems.DefaultProfile(),dark))
                if(dialog.ShowDialog(this)==DialogResult.OK)editedDisplay=dialog.Result;
        };
        layout.Controls.Add(new Label {Text="小条 / 面板",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,11);
        if(openSports==null)layout.Controls.Add(display,1,11);
        else
        {
            var options=new FlowLayoutPanel {Dock=DockStyle.Fill,WrapContents=false};
            var sports=new Button {Text="赛事设置…",AutoSize=true,FlatStyle=FlatStyle.Flat};
            sports.Click+=delegate{openSports(this);};
            options.Controls.Add(display);options.Controls.Add(sports);
            layout.Controls.Add(options,1,11);
        }
        var buttons=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};buttons.Controls.Add(ApplyButton);buttons.Controls.Add(CancelAction);
        var setup=new Button {Text="重新配置…",AutoSize=true,FlatStyle=FlatStyle.Flat,Padding=new Padding(4,4,4,4)};
        setup.ForeColor=ForeColor;setup.BackColor=BackColor;
        setup.Click+=delegate
        {
            using(var wizard=new WelcomeDialog(editedDisplay??current.Display??DisplayItems.DefaultProfile(),dark,WelcomeTeams))
                if(wizard.ShowDialog(this)==DialogResult.OK)
                { editedDisplay=wizard.Result;WelcomeTeams=wizard.Teams; }
        };
        buttons.Controls.Add(setup);layout.Controls.Add(buttons,0,12);layout.SetColumnSpan(buttons,2);Controls.Add(layout);
        Mode.Items.AddRange(new object[]{"悬停展开","点击展开","展开锁定"});Theme.Items.AddRange(new object[]{"深色","浅色","跟随系统"});
        Mode.SelectedIndex=(int)current.Expansion;Theme.SelectedIndex=current.Theme=="Light"?1:current.Theme=="System"?2:0;
        PositionLock.Checked=current.PositionLocked;KeepOnTop.Checked=current.KeepOnTop;FullscreenAutoHide.Checked=current.FullscreenAutoHide;ShowComponent.Checked=current.Visible;
        Mode.SelectedIndexChanged+=delegate {UpdateHints();};
        PositionLock.CheckedChanged+=delegate {if(PositionLock.Checked)resetRequested=false;UpdateHints();};
        ShowComponent.CheckedChanged+=delegate {UpdateHints();};
        ResetPosition.Click+=delegate {resetRequested=true;UpdateHints();};
        ApplyButton.BackColor=dark?Color.FromArgb(32,119,102):Color.FromArgb(22,117,98);ApplyButton.ForeColor=Color.White;
        CancelAction.BackColor=dark?Color.FromArgb(47,58,74):Color.FromArgb(230,236,245);CancelAction.ForeColor=ForeColor;
        foreach(var combo in new[]{Mode,Theme}){combo.BackColor=dark?Color.FromArgb(39,49,64):Color.White;combo.ForeColor=ForeColor;}
        modeHint.ForeColor=resetHint.ForeColor=VisualStyle.SecondaryText(dark);
        CancelButton=CancelAction;ActiveControl=Mode;UpdateHints();
    }
    private void UpdateHints()
    {
        modeHint.Text=Mode.SelectedIndex==2?"始终保持展开；切换为其他方式后解除。\r\n展开锁定不改变位置锁定或窗口置顶。":Mode.SelectedIndex==1?"单击小条打开；点击其他窗口或按Esc收起。\r\n双击刷新数据，拖动不会触发展开。":"悬停1秒展开，移开0.8秒收起。\r\nEsc收起后，移开再悬停才会重新展开。";
        ResetPosition.Enabled=!PositionLock.Checked;
        resetHint.Text=!ShowComponent.Checked?"隐藏后仍可从系统托盘选择“显示组件”恢复。":resetRequested?"应用设置后恢复右上角竖排吸附位置。":PositionLock.Checked?"恢复默认位置前，请先取消“锁定位置”。":PortablePreview.Active?"添加设备后，可选“仅已添加设备”。":"刷新间隔仍通过“刷新建议”单独确认。";
    }
    protected override void Dispose(bool disposing)
    {base.Dispose(disposing);if(disposing){body.Dispose();heading.Dispose();if(Icon!=null)Icon.Dispose();}}
}
