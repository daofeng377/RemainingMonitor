using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal enum WelcomeState { Existing, New, Recovered, Damaged }

internal static class WelcomeFlow
{
    internal static WelcomeState Inspect(string folder)
    {
        string file=Path.Combine(folder,DisplayItems.FileName);
        if(DisplayItems.TryReadProfile(file)!=null)return WelcomeState.Existing;
        var backup=DisplayItems.TryReadProfile(file+".bak");
        if(backup!=null)
        {
            // Save preserves the usable backup and quarantines a damaged primary.
            backup.Save(file);
            return WelcomeState.Recovered;
        }
        if(File.Exists(file)||File.Exists(file+".bak"))return WelcomeState.Damaged;
        foreach(string name in new[]{"settings.ini","usage-history.json","daily-refresh.json","device-notices.txt"})
            if(File.Exists(Path.Combine(folder,name)))return WelcomeState.Existing;
        return WelcomeState.New;
    }

    internal static bool SystemDark()
    {
        try {return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))==0;}
        catch(Exception){return false;}
    }
    internal static bool Start()
    {
        string file=PortablePreview.DataFile(DisplayItems.FileName);
        string settings=PortablePreview.DataFile("settings.ini");
        try
        {
            var state=Inspect(Path.GetDirectoryName(file));
            if(state==WelcomeState.Existing||state==WelcomeState.Recovered)return true;
            if(state==WelcomeState.Damaged&&MessageBox.Show("显示项目和备用配置均无法读取。重新选择项目吗？原文件会保留，取消将退出。","余量监控",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return false;
            using(var wizard=new WelcomeDialog(null,SystemDark(),null))
            {
                if(wizard.ShowDialog()!=DialogResult.OK)return false;
                if(PortablePreview.Active&&wizard.ConnectQuota)PortableQuota.Set(true);
                wizard.Result.Save(file);
                if(DisplayItems.TryReadProfile(file+".bak")==null)File.Copy(file,file+".bak",true);
                if(!File.Exists(settings))
                    File.WriteAllText(settings,"Theme=System\r\n"+(wizard.Teams==null?"":wizard.Teams.SettingsText()));
                else if(wizard.Teams!=null)SaveTeams(settings,wizard.Teams);
                if(!PortablePreview.Active)
                {
                    var inbox=new DiscoveryInbox(PortablePreview.DataFile("device-notices.txt"));
                    foreach(var key in wizard.Declined)inbox.Dismiss(key);
                }
            }
            return true;
        }
        catch(Exception e)
        {
            if(!(e is IOException||e is UnauthorizedAccessException))throw;
            MessageBox.Show("无法保存或恢复配置，请检查目录权限和可用空间。\r\n"+e.Message,"余量监控",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return false;
        }
    }
    private static void SaveTeams(string path,SportsOptions teams)
    {
        var lines=new List<string>(File.ReadAllLines(path));
        lines.RemoveAll(s=>s.StartsWith("NbaTeam=")||s.StartsWith("FootballTeam=")||s.StartsWith("NbaEnabled=")||s.StartsWith("FootballEnabled="));
        File.WriteAllText(path+".welcome",String.Join("\r\n",lines)+"\r\n"+teams.SettingsText());
        File.Replace(path+".welcome",path,null);
    }
}

// Draft data stays in memory. Never store an unselected device just because it was found.
internal sealed class WelcomeSelection
{
    internal readonly DisplayItems Original;
    internal readonly Dictionary<string,PeripheralDevice> Available=new Dictionary<string,PeripheralDevice>();
    internal readonly List<PeripheralDevice> Unreadable=new List<PeripheralDevice>();
    internal readonly List<string> Order=new List<string>();
    internal readonly HashSet<string> Selected=new HashSet<string>();
    private readonly HashSet<string> chosen=new HashSet<string>();
    private readonly HashSet<string> touched=new HashSet<string>();
    internal const string Quota="quota",Games="games",Balance="balance",Example="sample";
    internal static string Mouse {get{return PortablePreview.Active?Example:DisplayItems.BuiltInMouseKey??Example;}}
    internal WelcomeSelection(DisplayItems original)
    {
        Original=original;
        if(original==null)return;
        if(original.HasCodex)Selected.Add(Quota);
        if(original.Shows(DisplayItem.Battery))Selected.Add(Mouse);
        if(original.Shows(DisplayItem.Nba))Selected.Add(Games);
        if(original.Shows(DisplayItem.DeepSeek))Selected.Add(Balance);
        foreach(var item in original.Devices)
        {
            string key=original.DeviceKey(item);Order.Add(key);
            if(original.Shows(item))Selected.Add(key);
        }
        if(original.Shows(DisplayItem.Battery))Order.Insert(0,Mouse);
    }
    internal bool Known(string key)
    {return Original!=null&&Array.Exists(Original.Devices,item=>Original.DeviceKey(item)==key);}
    internal int Slots()
    {
        int count=Original==null?0:Original.Devices.Length;
        foreach(var key in Selected)if(Available.ContainsKey(key)&&key!=Mouse&&!Known(key))count++;
        return count;
    }
    internal bool Toggle(string key)
    {
        touched.Add(key);
        if(Selected.Remove(key)){chosen.Remove(key);return true;}
        if(Available.ContainsKey(key)&&key!=Mouse&&!Known(key)&&Slots()>=DisplayItems.MaxDevices)return false;
        Selected.Add(key);chosen.Add(key);return true;
    }
    internal void Receive(PeripheralInventory inventory)
    {
        foreach(var key in new List<string>(Available.Keys))
        {
            if(Known(key)||key==Mouse&&Original!=null&&Original.Shows(DisplayItem.Battery))continue;
            Order.Remove(key);Selected.Remove(key);
        }
        Available.Clear();Unreadable.Clear();
        if(inventory==null||!inventory.Available)return;
        var missing=new Dictionary<string,PeripheralDevice>();
        var live=new List<PeripheralDevice>();
        foreach(var device in inventory.Devices)
        {
            if(device==null||!WindowsPeripherals.ValidKey(device.Key)||device.Connected!=true||Available.ContainsKey(device.Key))continue;
            if(!device.Battery.HasValue||device.Battery<0||device.Battery>100){missing[device.Key]=device;continue;}
            Available.Add(device.Key,device);missing.Remove(device.Key);live.Add(device);
        }
        foreach(var device in missing.Values)if(!Order.Contains(device.Key))Unreadable.Add(device);
        if(Original==null)live.Sort(delegate(PeripheralDevice x,PeripheralDevice y){
            int cmp=x.Battery.Value.CompareTo(y.Battery.Value);
            return cmp!=0?cmp:String.CompareOrdinal(x.Key,y.Key);
        });
        foreach(var device in live)if(!Order.Contains(device.Key))Order.Add(device.Key);
        // Reserve space for explicit choices before filling remaining slots by battery level.
        foreach(var device in live)if(chosen.Contains(device.Key)&&
            (device.Key==Mouse||Known(device.Key)||Slots()<DisplayItems.MaxDevices))Selected.Add(device.Key);
        if(Original==null)foreach(var device in live)
            if(!touched.Contains(device.Key)&&(device.Key==Mouse||Slots()<DisplayItems.MaxDevices))Selected.Add(device.Key);
    }
    internal DisplayItems Build()
    {
        if(Selected.Count==0)return null;
        var list=new List<DisplayItemChoice>();
        int count=0;
        var order=Original==null?new[]{DisplayItem.Battery,DisplayItem.FiveHour,DisplayItem.Week,DisplayItem.DeepSeek,DisplayItem.Nba}:Original.Order();
        foreach(var item in order)
        {
            var row=Original==null?DisplayItems.Choice(item,ItemPlacement.Hidden):Original.ChoiceFor(item);
            bool show;
            if(DisplayItems.IsDevice(item)){count++;show=Selected.Contains(row.DeviceKey);}
            else if(item==DisplayItem.Battery)show=Selected.Contains(Mouse);
            else if(item==DisplayItem.Nba)show=Selected.Contains(Games);
            else if(item==DisplayItem.DeepSeek)show=Selected.Contains(Balance);
            else show=Selected.Contains(Quota)&&(Original==null||!Original.HasCodex||Original.Shows(item));
            row.Placement=(int)(show?ItemPlacement.Strip:ItemPlacement.Hidden);
            list.Add(row);
        }
        foreach(string key in Order)
        {
            if(key==Mouse||Known(key)||!Selected.Contains(key)||!Available.ContainsKey(key))continue;
            var row=DisplayItems.Choice(DisplayItems.DeviceSlot(count++),ItemPlacement.Strip);
            row.DeviceName=WindowsPeripherals.Name(Available[key].Name);row.DeviceKey=key;
            list.Add(row);
        }
        return DisplayItems.Parse(list);
    }
}

internal static class WelcomeStrip
{
    internal static Bitmap Render(DisplayItems items,WelcomeSelection draft,float scale,bool dark)
    {
        var layout=new CompactStripLayout(items.CompactItems.Length,false,DockCorner.None,quickActions:false);
        var size=layout.PixelSize(scale);
        var reads=new Dictionary<string,PeripheralReading>();
        foreach(string id in items.VisibleDeviceKeys)
        {
            PeripheralDevice device;
            reads[id]=draft.Available.TryGetValue(id,out device)?
                new PeripheralReading{Battery=device.Battery,Live=true,Headset=device.Headset,Charging=device.Charging}:new PeripheralReading();
        }
        PeripheralDevice mouse;
        int? level=draft.Available.TryGetValue(WelcomeSelection.Mouse,out mouse)?mouse.Battery:PortablePreview.Active?(int?)84:null;
        var bmp=DockDrawing.Compact(size,scale,dark,level,!level.HasValue,null,
            1,1,1,display:items,peripherals:reads,stripLayout:layout);
        return bmp;
    }
}

internal sealed class WelcomeRow : Button
{
    internal bool Selected,Problem;
    internal string Caption,Status,Key;
    internal PeripheralGlyph Glyph;
    internal bool Dark;
    internal WelcomeRow()
    {
        Cursor=Cursors.Hand;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        DoubleBuffered=true;AccessibleRole=AccessibleRole.CheckButton;
    }
    internal void UpdateState(bool selected)
    {
        Selected=selected;
        AccessibleName=Caption+"，"+Status+(Problem?"":selected?"，已勾选":"，未勾选");
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;float k=Height/58f;float width=Width/k;
        g.ScaleTransform(k,k);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var green=Dark?Color.FromArgb(110,224,199):Color.FromArgb(10,112,91);
        var hint=VisualStyle.SecondaryText(Dark);
        var fill=Dark?(Selected?Color.FromArgb(36,60,72):Color.FromArgb(37,49,69)):
            (Selected?Color.FromArgb(224,246,240):Color.White);
        g.Clear(BackColor);
        using(var path=Drawing.Rounded(new RectangleF(1,1,width-2,56),11))
        using(var brush=new SolidBrush(fill))
        using(var pen=new Pen(Focused||ClientRectangle.Contains(PointToClient(Cursor.Position))?green:Color.FromArgb(Selected?145:78,Selected?green:hint),Focused?2:1))
        {g.FillPath(brush,path);g.DrawPath(pen,path);}
        float shift=Problem?0:30;
        g.TranslateTransform(shift,0);
        if(Key==WelcomeSelection.Quota&&!PortablePreview.Active)DockDrawing.Blossom(g,Dark,new RectangleF(6,9,40,40));
        else if(Glyph!=PeripheralGlyph.Unknown)
        {
            float h=Glyph==PeripheralGlyph.Keyboard?14:Glyph==PeripheralGlyph.Gamepad?16:23;
            PeripheralGlyphs.Paint(g,Glyph,ForeColor,26-PeripheralGlyphs.Width(Glyph,h)/2,29-h/2,h);
        }
        else if(Key==WelcomeSelection.Games)
        {
            using(var p=new Pen(ForeColor,1.7f))
            {
                g.DrawArc(p,19,17,14,16,0,180);g.DrawLine(p,19,25,19,18);g.DrawLine(p,33,25,33,18);g.DrawLine(p,19,18,33,18);
                g.DrawArc(p,14,19,9,10,90,180);g.DrawArc(p,29,19,9,10,270,180);g.DrawLine(p,26,33,26,39);g.DrawLine(p,20,39,32,39);
            }
        }
        else DrawText(g,Key==WelcomeSelection.Quota?"AI":Key==WelcomeSelection.Balance?"¥":"BT",new RectangleF(6,0,40,58),ForeColor,15,StringAlignment.Center);
        g.TranslateTransform(-shift,0);
        if(Problem){
            DrawText(g,Caption,new RectangleF(50,0,width-144,58),hint,14,StringAlignment.Near);
            DrawText(g,Status,new RectangleF(width-90,0,76,58),VisualStyle.Highlight(Dark),14,StringAlignment.Far);
            return;
        }
        int n=0;
        bool pct=Status.EndsWith("%")&&Int32.TryParse(Status.TrimEnd('%'),out n);
        Color color=pct?VisualStyle.ReadingAccent(Drawing.Accent(n,false),Dark):Selected?green:hint;
        float space=pct?64:94;
        DrawText(g,Caption,new RectangleF(76,0,width-96-space,58),ForeColor,15,StringAlignment.Near);
        DrawText(g,Status,new RectangleF(width-space-14,0,space,58),color,pct?17:13,StringAlignment.Far);
        using(var box=Drawing.Rounded(new RectangleF(14,20,18,18),4))
        using(var pen=new Pen(Selected?green:hint,1.4f))
        {
            if(Selected)
            {
                using(var brush=new SolidBrush(green))g.FillPath(brush,box);
                pen.Color=Dark?BackColor:Color.White;pen.Width=2;
                g.DrawLines(pen,new[]{new PointF(18,29),new PointF(22,33),new PointF(28,25)});
            }
            else g.DrawPath(pen,box);
        }
    }
    private static void DrawText(Graphics g,string text,RectangleF box,Color color,float size,StringAlignment align)
    {
        using(var font=new Font("Microsoft YaHei UI",size,FontStyle.Regular,GraphicsUnit.Pixel))
        using(var ink=new SolidBrush(color))
        using(var format=new StringFormat{LineAlignment=StringAlignment.Center,Alignment=align,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            g.DrawString(text,font,ink,box,format);
    }
}

internal sealed class WelcomeDialog : Form
{
    private readonly WelcomeSelection draft;
    private readonly bool dark;
    private readonly Panel list=new Panel{AutoScroll=true,TabStop=false};
    private readonly Label brand=new Label(),title=new Label(),intro=new Label(),note=new Label();
    private readonly Button retry=new Button(),apply=new Button();
    private readonly Font body=Typography.Dialog(10),heading=Typography.Dialog(15,true);
    private readonly Timer slow=new Timer{Interval=3000};
    private readonly PictureBox preview=new PictureBox{SizeMode=PictureBoxSizeMode.Zoom,AccessibleName="小条预览"};
    private readonly Label previewTitle=new Label{Text="小条预览",TextAlign=ContentAlignment.MiddleCenter};
    private readonly Button demo=new Button{Text="体验示例"};
    private bool FirstPortable {get{return PortablePreview.Active&&draft.Original==null;}}
    private bool wide,compact;
    internal bool CodexFound;
    internal bool ConnectQuota {get;private set;}
    private readonly ToolTip tips=new ToolTip();
    private DesktopClientState clients=new DesktopClientState();
    private bool scanning,delayed,unavailable,shown;
    private float zoom;
    private int count;
    internal DisplayItems Result {get;private set;}
    internal SportsOptions Teams {get;private set;}
    internal IEnumerable<string> Declined
    {
        get {foreach(string key in draft.Available.Keys)if(!draft.Selected.Contains(key))yield return key;}
    }
    internal WelcomeDialog(DisplayItems original,bool dark,SportsOptions teams,bool scanOnShow=true)
    {
        this.dark=dark;draft=new WelcomeSelection(original);Teams=teams;
        Text=original==null?"余量监控":"重新配置";Font=body;Icon=Drawing.CreateAppIcon();
        StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;MinimizeBox=false;AutoScaleMode=AutoScaleMode.None;
        BackColor=dark?Color.FromArgb(29,39,57):Color.FromArgb(244,248,252);
        ForeColor=dark?Color.FromArgb(242,246,255):Color.FromArgb(25,44,67);
        Color accent=dark?Color.FromArgb(101,221,196):Color.FromArgb(19,121,101);
        brand.ForeColor=accent;brand.Text="余量监控   /   "+(PortablePreview.Active?"便携预览版":"桌面版");
        title.Font=heading;
        intro.ForeColor=note.ForeColor=VisualStyle.SecondaryText(dark);
        foreach(var button in new[]{retry,apply,demo})
        {
            button.FlatStyle=FlatStyle.Flat;button.Cursor=Cursors.Hand;button.FlatAppearance.BorderSize=0;
        }
        apply.BackColor=accent;apply.ForeColor=dark?Color.FromArgb(15,48,44):Color.White;
        retry.ForeColor=VisualStyle.Highlight(dark);demo.ForeColor=intro.ForeColor;
        previewTitle.ForeColor=intro.ForeColor;
        note.TextAlign=ContentAlignment.MiddleCenter;
        preview.BackColor=previewTitle.BackColor=note.BackColor=dark?Color.FromArgb(18,28,43):Color.White;
        demo.Visible=FirstPortable;
        demo.Click+=delegate{
            if(!FirstPortable)return;
            Result=DisplayItems.Parse(new[]{DisplayItems.Choice(DisplayItem.FiveHour,ItemPlacement.Strip),DisplayItems.Choice(DisplayItem.Week,ItemPlacement.Strip)});
            DialogResult=DialogResult.OK;
        };

        Controls.AddRange(new Control[]{brand,title,intro,list,previewTitle,preview,note,retry,demo,apply});
        retry.Click+=delegate{Scan();};
        apply.Click+=delegate{
            Result=draft.Build();
            ConnectQuota=FirstPortable&&CodexFound&&draft.Selected.Contains(WelcomeSelection.Quota);
            if(Result==null)return;
            DialogResult=DialogResult.OK;
        };
        slow.Tick+=delegate{slow.Stop();if(scanning){delayed=true;RefreshView();}};
        Shown+=delegate{shown=true;if(scanOnShow)Scan();};
        FormClosed+=delegate{shown=false;slow.Stop();preview.Hide();};
        zoom=DisplayPlacement.TargetScale(DisplayPlacement.Describe(Screen.PrimaryScreen),1);
        LayoutPage();
    }
    private int P(int value){return (int)Math.Round(value*zoom);}
    private void LayoutPage()
    {
        var area=Screen.PrimaryScreen.WorkingArea;
        compact=FirstPortable&&!CodexFound&&!scanning&&draft.Available.Count==0;
        wide=!compact&&area.Width>=P(670)+32;
        int target=compact?(draft.Unreadable.Count==0?224:194+Math.Min(3,draft.Unreadable.Count)*66):FirstPortable?(CodexFound?484:430):526;
        var center=new Point(Left+Width/2,Top+Height/2);
        ClientSize=new Size(Math.Min(P(wide?706:460),area.Width-32),Math.Min(P(target),area.Height-P(52)));
        if(shown)Location=new Point(Math.Max(area.Left,Math.Min(area.Right-Width,center.X-Width/2)),
            Math.Max(area.Top,Math.Min(area.Bottom-Height,center.Y-Height/2)));
        int width=ClientSize.Width,bottom=ClientSize.Height;
        brand.SetBounds(P(24),P(15),width-P(48),P(25));
        title.SetBounds(P(22),P(44),width-P(44),P(36));
        intro.SetBounds(P(24),P(84),width-P(40),P(34));
        int side=wide?P(212):0;
        list.SetBounds(P(22),P(122),width-P(44)-side,Math.Max(1,bottom-P(compact?194:wide?198:259)));
        note.Visible=preview.Visible=!compact;
        retry.BackColor=compact?apply.BackColor:BackColor;
        retry.ForeColor=compact?apply.ForeColor:VisualStyle.Highlight(dark);
        int x=wide?list.Right+P(14):P(22),w=width-x-P(22);
        previewTitle.Visible=wide;
        previewTitle.SetBounds(x,list.Top,w,P(36));
        if(wide)preview.SetBounds(x,previewTitle.Bottom,w,Math.Max(1,list.Height-P(108)));
        else preview.SetBounds(x,list.Bottom,P(60),P(56));
        if(wide)note.SetBounds(x,preview.Bottom,w,P(72));
        else note.SetBounds(preview.Right,list.Bottom,w-P(60),P(56));
        retry.SetBounds(P(compact?24:12),bottom-P(58),P(112),P(40));
        demo.SetBounds(P(126),bottom-P(58),P(92),P(40));
        apply.SetBounds(width-P(168),bottom-P(58),P(146),P(40));
    }
    private void Scan()
    {
        if(scanning)return;
        scanning=true;delayed=false;slow.Start();
        bool portable=PortablePreview.Active;
        CodexFound=FirstPortable&&PortableQuota.Locate()!=null;
        if(FirstPortable&&!CodexFound&&draft.Selected.Contains(WelcomeSelection.Quota))draft.Toggle(WelcomeSelection.Quota);
        RefreshView();
        System.Threading.ThreadPool.QueueUserWorkItem(delegate{
            PeripheralInventory found;
            var active=new DesktopClientState();
            try {if(!portable)active=DesktopClients.Read();}catch(Exception){}
            try {found=WindowsPeripherals.Discover(null);}catch(Exception){found=new PeripheralInventory();}
            try
            {
                if(IsDisposed||!IsHandleCreated)return;
                BeginInvoke((MethodInvoker)delegate{
                    if(!shown||IsDisposed||Disposing)return;
                    slow.Stop();clients=active;scanning=false;delayed=false;
                    Receive(found);
                });
            }
            catch(InvalidOperationException){}
        });
    }
    internal void Receive(PeripheralInventory data)
    {
        unavailable=data==null||!data.Available;
        draft.Receive(data);RefreshView();
    }
    private void AddRow(string key,string caption,string status,PeripheralGlyph glyph)
    {
        var row=new WelcomeRow{Key=key,Caption=caption,Status=status,Glyph=glyph,Dark=dark,
            BackColor=BackColor,ForeColor=ForeColor,TabIndex=count};
        row.SetBounds(0,P(66*count++),list.Width-SystemInformation.VerticalScrollBarWidth,P(58));
        row.UpdateState(draft.Selected.Contains(key));
        tips.SetToolTip(row,caption+" · "+status);
        row.Click+=delegate{
            if(key==WelcomeSelection.Games&&!draft.Selected.Contains(key))
            {
                var options=Teams??SportsOptions.Load(PortablePreview.DataFile("settings.ini"));
                using(var picker=new SportsSettingsDialog(new SportsRoster(PortablePreview.DataFile("sports-roster.json")),options,dark))
                {
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    if(!picker.Result.NbaEnabled&&!picker.Result.FootballEnabled)
                    {note.Text="请至少选择一个联赛。";return;}
                    Teams=picker.Result;
                }
            }
            if(!draft.Toggle(key))
            {note.Text=draft.Original==null?"最多选 3 台通用外设。\r\n请先取消一台再选择。":"外设名额已满，请先移除不用的设备。";return;}
            previewTitle.Text="小条预览";
            row.UpdateState(draft.Selected.Contains(key));
            if(key==WelcomeSelection.Games)row.Status=row.Selected?"已选主队":"选择主队";
            UpdateDraft();
        };
        list.Controls.Add(row);
    }
    private void AddProblem(PeripheralDevice device)
    {
        string name=WindowsPeripherals.Name(device.Name);
        var problem=new WelcomeRow{Caption=name+" · 暂未读到电量",Status="查看原因",Problem=true,
            Dark=dark,Glyph=device.Headset?PeripheralGlyph.Headphones:PeripheralGlyphs.ForName(name),
            BackColor=BackColor,ForeColor=intro.ForeColor,TabIndex=count,AccessibleRole=AccessibleRole.PushButton};
        problem.UpdateState(false);
        problem.SetBounds(0,P(66*count++),list.Width-SystemInformation.VerticalScrollBarWidth,P(54));
        tips.SetToolTip(problem,name+" 已连接，暂未读到电量。点击查看建议。");
        problem.Click+=delegate{
            string why=String.IsNullOrWhiteSpace(device.Reason)?"请唤醒设备后重新检测。部分连接方式不提供电量。":device.Reason;
            if(compact){intro.Text=why;tips.SetToolTip(intro,why);}
            else {note.Text=why;previewTitle.Text="已连接，暂无电量";}
        };
        list.Controls.Add(problem);
        if(PortablePreview.Active){
            var feedback=new Button{Text="反馈问题",FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
                ForeColor=VisualStyle.Highlight(dark),BackColor=VisualStyle.Face(dark),Tag=problem};
            feedback.FlatAppearance.BorderSize=0;
            problem.Width-=P(85);
            feedback.SetBounds(problem.Right+P(5),problem.Top,P(80),problem.Height);
            feedback.Click+=delegate{
                var r=new FeedbackReport(FeedbackKind.Peripheral,problem.Glyph,device.Source,"已连接 · 暂无电量");
                using(var dialog=new FeedbackDialog(dark,r))dialog.ShowDialog(this);
            };
            list.Controls.Add(feedback);
        }
    }
    private void RefreshView()
    {
        if(FirstPortable)LayoutPage();
        list.SuspendLayout();tips.RemoveAll();list.AutoScrollPosition=Point.Empty;
        tips.SetToolTip(demo,"只体验 Codex 示例，不读取账户或监控外设。");
        while(list.Controls.Count>0)list.Controls[0].Dispose();
        count=0;
        bool empty=draft.Order.Count==0;
        bool problems=draft.Unreadable.Count>0;
        title.Text=scanning?(delayed?"检测用时较长":"正在检测可用项目"):unavailable?"暂时无法检测外设":
            empty?(problems?"已连接，暂未读到电量":"暂未发现已连接的外设"):"选择你想看的项目";
        intro.Text=scanning?(delayed?(FirstPortable?"检测仍在继续，也可以先体验示例。":"检测仍在继续，可以先选择其他项目。"):"只检查本机设备和可用项目。"):
            unavailable?"请检查设备连接和系统权限，然后重新检测。":
            empty?(problems?"请唤醒设备后重新检测，部分连接方式可能不提供电量。":"请先在 Windows 中连接外设，再重新检测。"):
            "点击整行调整选择，确认后才开始监控。";
        foreach(string key in draft.Order)
        {
            PeripheralDevice device;
            bool live=draft.Available.TryGetValue(key,out device);
            string caption=live?WindowsPeripherals.Name(device.Name):key==WelcomeSelection.Example?"鼠标电量":InstallationDefaults.MouseName;
            if(!live&&draft.Original!=null)
                foreach(var item in draft.Original.Devices)
                    if(draft.Original.DeviceKey(item)==key)caption=draft.Original.ModelName(item);
            AddRow(key,caption,live?device.Battery+"%":key==WelcomeSelection.Example?"示例数据":"未连接",
                key==WelcomeSelection.Mouse?PeripheralGlyph.Mouse:live&&device.Headset?PeripheralGlyph.Headphones:PeripheralGlyphs.ForName(caption));
        }
        if(CodexFound){
            AddRow(WelcomeSelection.Quota,"Codex 额度","可接入",PeripheralGlyph.Unknown);
            if(!scanning){
                if(empty)title.Text="发现本机 Codex";
                intro.Text="勾选后通过本机 Codex 联网查询，不读取对话。";
            }
        }
        foreach(var device in draft.Unreadable)AddProblem(device);
        if(FirstPortable)
        {
            if(!CodexFound&&empty&&!problems)list.Controls.Add(new Label{Text=scanning?"正在检查外设…":"体验示例只展示模拟额度，不读取账户。",
                TextAlign=ContentAlignment.MiddleCenter,Dock=DockStyle.Fill,ForeColor=intro.ForeColor});
        }
        else
        {
            string caption=draft.Original!=null&&draft.Original.HasCodex&&!draft.Original.HasCombinedCodex?
                (draft.Original.Shows(DisplayItem.Week)?"Codex 一周额度":"Codex 5 小时额度"):"Codex 双周期";
            AddRow(WelcomeSelection.Quota,caption,PortablePreview.Active?"示例数据":clients.GptOpen?"已启动":"确认后读取",PeripheralGlyph.Unknown);
            if(!PortablePreview.Active)
            {
                if(clients.DeepSeekOpen||draft.Selected.Contains(WelcomeSelection.Balance))
                    AddRow(WelcomeSelection.Balance,"DeepSeek 余额",clients.DeepSeekOpen?"已启动":"未启动",PeripheralGlyph.Unknown);
                if(SportsLeague.Dual)AddRow(WelcomeSelection.Games,"体育赛事",draft.Selected.Contains(WelcomeSelection.Games)?"已选主队":"选择主队",PeripheralGlyph.Unknown);
            }
        }
        list.ResumeLayout(true);
        foreach(Control c in list.Controls)if(c is Button){
            var related=c.Tag as WelcomeRow;
            if(related==null)c.Width=list.ClientSize.Width-2;
            else{
                related.Width=list.ClientSize.Width-P(85)-2;
                c.Left=related.Right+P(5);
            }
        }
        retry.Text=scanning?"检测中…":"↻  重新检测";retry.Enabled=!scanning;
        UpdateDraft();
    }
    private void UpdateDraft()
    {
        var value=draft.Build();
        int selected=0;
        foreach(string key in draft.Available.Keys)if(draft.Selected.Contains(key))selected++;
        if(!scanning&&draft.Original==null&&draft.Available.Count>0)
            title.Text=selected>0?"已选中 "+selected+" 台外设":"选择你想看的项目";
        if(CodexFound&&draft.Selected.Contains(WelcomeSelection.Quota)&&!scanning)
            title.Text=selected>0?"已选 Codex 和 "+selected+" 台外设":"已选 Codex 额度";
        apply.Text=draft.Original==null?"开始使用":"返回设置";
        apply.Enabled=value!=null;
        apply.Visible=!FirstPortable||CodexFound||draft.Available.Count>0;
        demo.Visible=FirstPortable;
        if(FirstPortable)
        {
            demo.Left=compact?ClientSize.Width-P(126):P(126);
            demo.ForeColor=compact?VisualStyle.Highlight(dark):intro.ForeColor;
        }
        previewTitle.Text="小条预览";
        string hint=value==null?"尚未选择项目":value.PinnedPeripherals.Length>1?"小条优先显示低电量\r\n展开后分别显示":
            value.CompactItems.Length+" 个图标";
        if(draft.Original!=null)hint+="\r\n返回后点击“应用设置”保存";
        else if(draft.Available.Count>DisplayItems.MaxDevices+(draft.Available.ContainsKey(WelcomeSelection.Mouse)?1:0))
            hint+="\r\n最多选 3 台通用外设";
        if(CodexFound&&draft.Selected.Contains(WelcomeSelection.Quota))
            hint="联网读额度，仅本机保留\r\n7天采样及365天日汇总";
        note.Text=hint;
        var old=preview.Image;
        preview.Image=null;
        if(old!=null)old.Dispose();
        if(value!=null)
        {
            using(var image=WelcomeStrip.Render(value,draft,zoom*1.35f,dark))
            {
                // The preview shows the actual icons, without the editing controls.
                int h=image.Height;
                var frame=new Bitmap(preview.Width,preview.Height);
                using(var g=Graphics.FromImage(frame))
                {
                    float factor=Math.Min(1f,Math.Min((float)frame.Width/image.Width,(float)frame.Height/h));
                    int w=(int)(image.Width*factor),height=(int)(h*factor);
                    g.DrawImage(image,new Rectangle((frame.Width-w)/2,(frame.Height-height)/2,w,height),0,0,image.Width,h,GraphicsUnit.Pixel);
                }
                preview.Image=frame;
            }
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){slow.Dispose();if(preview.Image!=null)preview.Image.Dispose();tips.Dispose();body.Dispose();heading.Dispose();}
        base.Dispose(disposing);
    }
}

