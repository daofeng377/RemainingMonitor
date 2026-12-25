using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed class DisplayItemsDialog : Form
{
    private readonly DataGridView table = new DataGridView();
    private readonly ComboBox placement = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label feedback = new Label();
    private readonly Font body = Typography.Dialog(9.5f);
    private readonly List<DisplayItemChoice> rows = new List<DisplayItemChoice>();
    private readonly Button addDevice=new Button {Text="添加设备…"};
    private readonly Button removeDevice=new Button {Text="移除设备",Enabled=false};
    private readonly PictureBox preview=new PictureBox { SizeMode=PictureBoxSizeMode.Zoom, AccessibleName="布局预览" };
    private readonly RadioButton stripPreview=new RadioButton { Text="小条", Checked=true, AutoSize=true };
    private readonly Label previewMessage=new Label();
    private readonly DisplayItemsPreview sample;
    private bool filling;
    internal DisplayItems Result { get; private set; }

    internal DisplayItemsDialog(DisplayItems current, bool dark, Func<PeripheralInventory> readDevices = null)
    {
        Text = "显示项目";
        Font = body;
        sample = new DisplayItemsPreview(dark);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(905, 366);
        BackColor = dark ? Color.FromArgb(24, 30, 42) : Color.FromArgb(248, 250, 254);
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(28, 43, 63);
        var preset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(94, 16, 245, 26), AccessibleName = "布局预设" };
        preset.Items.AddRange(PortablePreview.Active ? new object[] { "选择布局", PortableQuota.Live?"额度与示例鼠标":"示例布局", "仅已添加设备" } :
            new object[] { "选择布局", "原有布局", "专注 AI", "设备与赛事" });
        preset.SelectedIndex = 0;
        preset.SelectedIndexChanged += delegate
        {
            if (preset.SelectedIndex <= 0) return;
            var previous=new List<DisplayItemChoice>(rows);
            var devices = rows.FindAll(row => row.DeviceKey != null);
            if (PortablePreview.Active && preset.SelectedIndex == 2 && devices.Count == 0)
            {
                preset.SelectedIndex = 0;
                feedback.Text = "请先添加自己的外设。";
                return;
            }
            bool deviceOnly = PortablePreview.Active && preset.SelectedIndex == 2;
            LoadRows(PortablePreview.Active ? DisplayItems.DefaultProfile() : DisplayItems.Preset(preset.SelectedIndex - 1));
            foreach (var row in rows)
            {
                var original=previous.Find(item=>item.Item==row.Item);
                if(original!=null)
                {
                    row.Alias=original.Alias;row.MenuOrder=original.MenuOrder;
                    row.CodexAlias=original.CodexAlias;row.CodexMode=original.CodexMode;row.CodexSlot=original.CodexSlot;
                }
            }
            if (deviceOnly)
                foreach (var row in rows) row.Placement = (int)ItemPlacement.Hidden;
            foreach (var device in devices)
            {
                device.Placement = (int)(deviceOnly ? ItemPlacement.Strip : ItemPlacement.Hidden);
                rows.Add(device);
            }
            Rebuild(0);
            preset.SelectedIndex = 0;
        };
        addDevice.Bounds=new Rectangle(349,15,112,27);
        removeDevice.Bounds=new Rectangle(470,15,110,27);
        addDevice.Click+=delegate
        {
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
                if (row.DeviceKey != null) added.Add(row.DeviceKey);
            using(var picker=new PeripheralPicker(dark, readDevices, added))
                if(picker.ShowDialog(this)==DialogResult.OK)AddDevice(picker.SelectedDevice);
        };
        removeDevice.Click+=delegate
        {
            if(table.CurrentRow==null)return;
            int index=table.CurrentRow.Index;
            if(rows[index].DeviceKey==null)return;
            rows.RemoveAt(index);
            Rebuild(Math.Min(index,rows.Count-1));
        };
        table.Bounds = new Rectangle(20, 54, 560, 160);
        table.ReadOnly = true;
        table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
        table.MultiSelect = table.RowHeadersVisible = false;
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        table.BackgroundColor = BackColor;
        table.DefaultCellStyle.BackColor = BackColor;
        table.DefaultCellStyle.ForeColor = ForeColor;
        table.EnableHeadersVisualStyles = false;
        table.ColumnHeadersDefaultCellStyle.BackColor = dark ? Color.FromArgb(40, 52, 70) : Color.FromArgb(224, 234, 246);
        table.ColumnHeadersDefaultCellStyle.ForeColor = ForeColor;
        table.Columns.Add("item", "项目");
        table.Columns.Add("category", "分类");
        table.Columns.Add("placement", "显示状态");
        table.Columns[0].FillWeight=140;
        table.Columns[1].FillWeight=85;
        table.Columns[2].FillWeight=75;
        foreach (DataGridViewColumn column in table.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        table.CurrentCellChanged += delegate { UpdateSelection(); };
        placement.Bounds = new Rectangle(96, 220, 183, 28);
        placement.AccessibleName = "所选项目的显示状态";
        placement.Items.AddRange(new object[] { "隐藏", "显示" });
        placement.SelectedIndexChanged += delegate
        {
            if (filling || table.CurrentRow == null || placement.SelectedIndex < 0) return;
            int row = table.CurrentRow.Index;
            rows[row].Placement = (int)(placement.SelectedIndex==1 ? ItemPlacement.Strip : ItemPlacement.Hidden);
            table.Rows[row].Cells[2].Value = placement.SelectedItem;
            feedback.Text = "";
            RefreshPreview();
        };
        var up = new Button { Text = "上移", Bounds = new Rectangle(382, 219, 91, 30) };
        var down = new Button { Text = "下移", Bounds = new Rectangle(485, 219, 95, 30) };
        up.Click += delegate { MoveItem(-1); };
        down.Click += delegate { MoveItem(1); };
        feedback.Bounds = new Rectangle(20, 257, 560, 42);
        feedback.Text = "小条与面板同步，隐藏后暂停查询。";
        var apply = new Button { Text = "确定", Bounds = new Rectangle(668, 320, 106, 30) };
        var cancel = new Button { Text = "取消", Bounds = new Rectangle(778, 320, 107, 30), DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        apply.Click += delegate
        {
            try { Result = DisplayItems.Parse(rows); DialogResult = DialogResult.OK; Close(); }
            catch (InvalidDataException error) { feedback.Text = error.Message; }
        };
        Controls.AddRange(new Control[] { new Label { Text="预设", Bounds=new Rectangle(20,20,65,24) }, preset, addDevice, removeDevice, table,
            new Label { Text="显示状态", Bounds=new Rectangle(20,223,75,24) }, placement, up, down, feedback, apply, cancel });
        var previewPane=new Panel { Bounds=new Rectangle(604,15,281,285), BorderStyle=BorderStyle.FixedSingle };
        stripPreview.Location=new Point(12,12);
        var panelPreview=new RadioButton { Text="展开面板", AutoSize=true, Location=new Point(76,12) };
        preview.Bounds=new Rectangle(10,45,259,194);
        preview.BackColor=dark?Color.FromArgb(36,46,64):Color.FromArgb(223,233,247);
        previewMessage.Bounds=new Rectangle(11,247,255,28);
        previewPane.Controls.AddRange(new Control[] { stripPreview,panelPreview,preview,previewMessage });
        stripPreview.CheckedChanged+=delegate { RefreshPreview(); };
        Controls.Add(previewPane);
        LoadRows(current);
    }

    private void LoadRows(DisplayItems value)
    {
        rows.Clear();
        foreach (var item in value.Order())
        {
            if (!PortablePreview.Active || item != DisplayItem.Nba && item != DisplayItem.DeepSeek)
                rows.Add(value.ChoiceFor(item));
        }
        Rebuild(0);
        feedback.Text = "小条与面板同步，隐藏后暂停查询。";
    }

    private void Rebuild(int selected)
    {
        filling = true;
        try
        {
            table.Rows.Clear();
            foreach (var row in rows)
            {
                var item=(DisplayItem)Enum.Parse(typeof(DisplayItem),row.Item);
                table.Rows.Add(DisplayItems.ChoiceLabel(row),DisplayItems.Category(item),placement.Items[row.Placement==(int)ItemPlacement.Strip?1:0]);
            }
            table.CurrentCell = table.Rows[selected].Cells[0];
            placement.SelectedIndex = rows[selected].Placement==(int)ItemPlacement.Strip?1:0;
        }
        finally { filling = false; }
        UpdateSelection();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        Bitmap next=null;
        previewMessage.Text="示例数据 · 实时预览";
        try
        {
            var draft=DisplayItems.Parse(rows);
            next=stripPreview.Checked?sample.Compact(draft):sample.Expanded(draft);
        }
        catch(InvalidDataException error) { previewMessage.Text=error.Message; }
        var previous=preview.Image;
        preview.Image=next;
        if(previous!=null)previous.Dispose();
    }

    private void UpdateSelection()
    {
        if (filling || table.CurrentRow == null) return;
        int deviceCount = rows.FindAll(row => row.DeviceKey != null).Count;
        addDevice.Enabled = deviceCount < DisplayItems.MaxDevices;
        removeDevice.Enabled = rows[table.CurrentRow.Index].DeviceKey != null;
        if (!addDevice.Enabled) feedback.Text = "已添加三台外设。移除一台后可以继续添加。";
        else feedback.Text = "小条与面板同步，隐藏后暂停查询。";
        filling = true;
        try { placement.SelectedIndex = rows[table.CurrentRow.Index].Placement==(int)ItemPlacement.Strip?1:0; }
        finally { filling = false; }
    }

    private void AddDevice(PeripheralDevice device)
    {
        if (device == null || rows.Exists(row => row.DeviceKey == device.Key)) return;
        for (int i = 0; i < DisplayItems.MaxDevices; i++)
        {
            var slot = DisplayItems.DeviceSlot(i);
            if (rows.Exists(row => row.Item == slot.ToString())) continue;
            var choice = DisplayItems.Choice(slot, ItemPlacement.Strip);
            choice.DeviceName = device.Name;
            choice.DeviceKey = device.Key;
            rows.Add(choice);
            Rebuild(rows.Count - 1);
            break;
        }
    }

    private void MoveItem(int direction)
    {
        if (table.CurrentRow == null) return;
        int index = table.CurrentRow.Index, destination = index + direction;
        if (destination < 0 || destination >= rows.Count) return;
        var row = rows[index];
        rows.RemoveAt(index);
        rows.Insert(destination, row);
        foreach (var item in rows) item.StripOrder=null;
        Rebuild(destination);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing&&preview.Image!=null){preview.Image.Dispose();preview.Image=null;}
        base.Dispose(disposing);
        if (disposing) body.Dispose();
    }
}

internal sealed class DisplayItemsPreview
{
    private readonly bool dark;
    private readonly DateTime date=DateTime.Now;
    private readonly UsageSnapshot usage;
    private readonly DeepSeekBalance balance;
    private readonly UsageHistory history=new UsageHistory(false);
    private readonly LeagueSnapshot nba,football;
    private const int MouseBattery=92, DeviceBattery=78;

    internal DisplayItemsPreview(bool dark)
    {
        this.dark=dark;
        long now=UsageHistory.Now();
        usage=new UsageSnapshot {
            FiveHour=new UsageWindow { RemainingPercent=62,ResetsAt=now+7200 },
            Weekly=new UsageWindow { RemainingPercent=76,ResetsAt=now+259200 }
        };
        for(int i=0;i<=54;i++)
            history.Points.Add(new UsagePoint { Time=now-300*(54-i), Five=98-i*2.0/3, Week=94-i/3.0,
                FiveReset=now+7200,WeekReset=now+259200,ExpectedSeconds=300 });
        balance=new DeepSeekBalance { Balance=93.17m,Currency="CNY",ClientOpen=true,ObservedAt=DateTimeOffset.UtcNow.ToUnixTimeMillisecondsCompat() };
        nba=new LeagueSnapshot {Updated=DateTimeOffset.UtcNow,
            TrackedLogo=new NbaReader().Logo("DAL"),TodayOpponentLogo=new NbaReader().Logo("SA"),
            Today=new LeagueGame { Home="DAL",Away="SA",HomeScore="96",AwayScore="92",State="in",Period=4 }
        };
        football=new LeagueSnapshot {Updated=DateTimeOffset.UtcNow,
            League=SportsLeague.PremierLeague,
            TrackedLogo=new PremierLeagueReader().Logo("MAN"),NextOpponentLogo=new PremierLeagueReader().Logo("NEW"),
            Next=new LeagueGame { League=SportsLeague.PremierLeague,Home="MAN",Away="NEW",State="pre",TimeValid=true,
                Start=new DateTimeOffset(date.AddDays(1).Date.AddHours(23)) }
        };
    }

    private static Dictionary<string,PeripheralReading> PreviewDevices(DisplayItems draft)
    {
        var devices=new Dictionary<string,PeripheralReading>();
        foreach(var device in draft.Devices)
            devices[draft.DeviceKey(device)]=new PeripheralReading { Battery=DeviceBattery,Live=true,Status="已连接" };
        return devices;
    }

    internal Bitmap Compact(DisplayItems draft)
    {
        var devices=PreviewDevices(draft);
        return DockDrawing.Compact(draft.CompactSize(true,1),1,dark,MouseBattery,false,usage,1,1,1,balance,draft,nba,devices,
            sportsStatus:SportsStripStatus.Read(nba,football,false,nba.Updated));
    }

    internal Bitmap Expanded(DisplayItems draft)
    {
        bool classic=draft.ClassicPanel;
        bool deepOnly=!draft.HasCodex&&draft.Shows(DisplayItem.DeepSeek);
        bool weekly=draft.HasCodex&&!draft.Shows(DisplayItem.FiveHour);
        int height=PortableQuota.Recording?draft.HeaderHeight:(weekly&&draft.HasHistory?WeeklyDrawing.ExpandedHeight(history,-1):draft.HasHistory?430:206)+draft.HistoryDelta;
        var size=new Size(400,height);
        var image=classic?Drawing.RenderBadge(size,1,1,MouseBattery,false,false,dark,usage,"Codex 剩余额度",date,null,1,1,1):new Bitmap(size.Width,size.Height);
        using(var g=Graphics.FromImage(image))
        {
            if(classic)
            {
                if(SportsLeague.Dual)PaintSports(g,WidgetLayout.ScheduleContent);
                else LeagueDrawing.Paint(g,nba,dark,1,MouseBattery,date,null,framed:true);
                DeepSeekDrawing.Paint(g,balance,dark);
                foreach(var frame in WidgetLayout.ClassicFrames(false))WidgetLayout.PaintFrame(g,frame,RectangleF.Empty,dark);
            }
            else
            {
                var devices=PreviewDevices(draft);
                var primary=draft.LowestPeripheral(MouseBattery,false,devices,null);
                BatteryWidget.PaintSelectedItems(g,draft,dark,1,date,null,ValueFor,(item,card)=>{
                    int count=draft.Layout.PeripheralSlots.Length;
                    if(count==1 && item==DisplayItem.Battery)
                    {
                        Drawing.PaintBadgeLayer(g,MouseBattery,false,dark,null,null,date,null,1,true);
                        return;
                    }
                    int level=item==DisplayItem.Battery?MouseBattery:DeviceBattery;
                    var glyph=draft.DeviceGlyph(item);
                    var ink=VisualStyle.ReadingAccent(Drawing.Accent(level,false),dark);
                    if(count>0)Drawing.PaintPeripheralCell(g,card,count,level,ink,glyph);
                    else Drawing.PaintBatteryCard(g,card,level,ink,glyph);
                },bounds=>PaintSports(g,bounds),usage,"Codex 剩余额度",balance,draft.PeripheralOrder(primary,MouseBattery,false,devices));
                BatteryWidget.PaintSelectedFrames(g,draft.Layout,RectangleF.Empty,dark);
            }
            if(draft.HasHistory&&!PortableQuota.Recording)
            {
                g.TranslateTransform(0,draft.HistoryDelta);
                DockDrawing.History(g,dark,history,weekly,1,snapshot:usage,deepSeek:deepOnly,
                    showSourceSwitch:draft.HasCodex&&draft.Shows(DisplayItem.DeepSeek),
                    showHourly:deepOnly||draft.Shows(DisplayItem.FiveHour),showWeekly:deepOnly||draft.Shows(DisplayItem.Week));
            }
        }
        return image;
    }

    private DisplayValue ValueFor(DisplayItem item)
    {
        if(item==DisplayItem.Nba)return DisplayValue.Game(nba);
        if(item==DisplayItem.DeepSeek)return new DisplayValue { Value=balance.Amount,Detail="客户端同步" };
        bool weekly=item==DisplayItem.Week;
        var value=weekly?usage.Weekly:usage.FiveHour;
        return new DisplayValue { Value=value.PercentText(),Detail="重置 "+value.ResetText(weekly) };
    }

    private void PaintSports(Graphics g,RectangleF bounds)
    {
        var rows=SportsRow.Overview(nba,football);
        var layout=new SportsListLayout(bounds,rows.Count,0);
        for(int i=0;i<rows.Count;i++)BatteryWidget.PaintSportsRow(g,rows[i],layout.Row(i),i,dark);
    }
}
