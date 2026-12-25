using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal enum DisplayItem { Battery, Nba, FiveHour, Week, DeepSeek, Device, Device2, Device3, CodexQuota }
internal enum ItemPlacement { Hidden, Panel, Strip }
internal enum CodexStripMode { Both, FiveHour, Week }

internal sealed class DisplayItemChoice
{
    public string Item { get; set; }
    public int Placement { get; set; }
    public string DeviceKey { get; set; }
    public string DeviceName { get; set; }
    public string Alias { get; set; }
    public int? MenuOrder { get; set; }
    public int? StripOrder { get; set; }
    // Quick-list preferences live on FiveHour. Keep the two original panel records intact.
    public string CodexAlias { get; set; }
    public int? CodexMode { get; set; }
    public int? CodexSlot { get; set; }
}

internal sealed class DisplayItems
{
    internal const string FileName = "display-items.json";
    private static readonly DisplayItem[] DefaultOrder =
        { DisplayItem.Battery, DisplayItem.Nba, DisplayItem.FiveHour, DisplayItem.Week, DisplayItem.DeepSeek };
    internal const int MaxDevices = 3;
    internal static int MaxStripItems { get { return DefaultOrder.Length + MaxDevices; } }
    private readonly DisplayItem[] order;
    private readonly DisplayItem[] pinnedItems;
    private readonly Dictionary<DisplayItem, DisplayItemChoice> choices;
    // Strip preserves individual visibility, labels and saved order. Only the
    // collapsed view projects all peripherals onto their first occupied slot.
    internal readonly DisplayItem[] Panel, Strip, CompactItems, PinnedPeripherals;
    internal readonly DisplayItem[] Devices;
    internal readonly string[] VisibleDeviceKeys;
    internal readonly bool ClassicPanel, ClassicStrip;
    internal readonly SelectedPanelLayout Layout;
    internal readonly bool HasCombinedCodex;
    internal static bool IsDevice(DisplayItem item) { return item >= DisplayItem.Device && item <= DisplayItem.Device3; }
    internal static bool IsCodexPeriod(DisplayItem item) { return item == DisplayItem.FiveHour || item == DisplayItem.Week; }
    internal static DisplayItem DeviceSlot(int index) { return (DisplayItem)((int)DisplayItem.Device + index); }
    internal string DeviceKey(DisplayItem item) { return choices[item].DeviceKey; }
    internal string StripKey(int index)
    {
        var item = Strip[index];
        return IsDevice(item) ? DeviceKey(item) : item.ToString();
    }
    internal int StripIndex(string key)
    {
        for (int index = 0; index < Strip.Length; index++)
        {
            if (StripKey(index) == key) return index;
            if ((Strip[index] == DisplayItem.CodexQuota || IsCodexPeriod(Strip[index])) &&
                (key == "FiveHour" || key == "Week" || key == "CodexQuota")) return index;
        }
        return -1;
    }
    internal string Label(DisplayItem item)
    { return item == DisplayItem.CodexQuota ? choices[DisplayItem.FiveHour].CodexAlias ?? Name(item) : ChoiceLabel(choices[item]); }
    internal bool HasAlias(DisplayItem item)
    { return item==DisplayItem.CodexQuota ? choices[DisplayItem.FiveHour].CodexAlias!=null : choices[item].Alias!=null; }
    internal static string ChoiceLabel(DisplayItemChoice choice)
    {
        if (!String.IsNullOrEmpty(choice.Alias)) return choice.Alias;
        var item=(DisplayItem)Enum.Parse(typeof(DisplayItem),choice.Item);
        return IsDevice(item)?choice.DeviceName:Name(item);
    }
    internal bool Shows(DisplayItem item) { return Placement(item) == ItemPlacement.Strip; }
    internal ItemPlacement Placement(DisplayItem item)
    {
        if (item==DisplayItem.CodexQuota)
            return (ItemPlacement)Math.Max((int)Placement(DisplayItem.FiveHour),(int)Placement(DisplayItem.Week));
        DisplayItemChoice choice;
        return choices.TryGetValue(item, out choice) ? (ItemPlacement)choice.Placement : ItemPlacement.Hidden;
    }
    internal DisplayItem[] Order() { return (DisplayItem[])order.Clone(); }
    internal bool HasHistory { get { if(PortableQuota.Live&&!PortableQuota.Recording)return false;return Shows(DisplayItem.FiveHour) || Shows(DisplayItem.Week) || Shows(DisplayItem.DeepSeek); } }
    internal bool HasCodex { get { return Shows(DisplayItem.FiveHour) || Shows(DisplayItem.Week); } }
    internal CodexStripMode QuotaMode
    {
        get
        {
            if (HasCombinedCodex) return CodexStripMode.Both;
            if (Placement(DisplayItem.FiveHour)==ItemPlacement.Strip) return CodexStripMode.FiveHour;
            if (Placement(DisplayItem.Week)==ItemPlacement.Strip) return CodexStripMode.Week;
            int? saved=choices[DisplayItem.FiveHour].CodexMode;
            if (saved.HasValue) return (CodexStripMode)saved.Value;
            if (Shows(DisplayItem.FiveHour)!=Shows(DisplayItem.Week))
                return Shows(DisplayItem.FiveHour)?CodexStripMode.FiveHour:CodexStripMode.Week;
            return CodexStripMode.Both;
        }
    }

    private DisplayItems(DisplayItem[] order, Dictionary<DisplayItem, DisplayItemChoice> choices)
    {
        this.order = order;
        this.choices = choices;
        var panel = new List<DisplayItem>();
        var strip = new List<DisplayItem>();
        var devices = new List<DisplayItem>();
        var visibleKeys = new List<string>();
        ClassicPanel = true;
        int originalIndex=0;
        foreach(var item in order)
        {
            var placement = Placement(item);
            if (placement == ItemPlacement.Strip) panel.Add(item);
            if (placement == ItemPlacement.Strip) strip.Add(item);
            if (IsDevice(item))
            {
                devices.Add(item);
                if (placement == ItemPlacement.Strip)
                {
                    visibleKeys.Add(DeviceKey(item));
                    ClassicPanel = false;
                }
            }
            else if (item != DefaultOrder[originalIndex++] || placement == ItemPlacement.Hidden) ClassicPanel = false;
        }
        Panel = panel.ToArray();
        Layout=new SelectedPanelLayout(Panel);
        pinnedItems = Ordered(strip, item => choices[item].StripOrder);
        // The two saved choices and their panel rows remain independent.
        HasCombinedCodex = strip.Contains(DisplayItem.FiveHour) && strip.Contains(DisplayItem.Week);
        strip.Clear();
        foreach (var item in pinnedItems)
        {
            var slot = HasCombinedCodex && IsCodexPeriod(item) ? DisplayItem.CodexQuota : item;
            if (!strip.Contains(slot)) strip.Add(slot);
        }
        Strip = strip.ToArray();
        PinnedPeripherals=Array.FindAll(Strip,PeripheralRow);
        CompactItems=PinnedPeripherals.Length<2?Strip:
            Array.FindAll(Strip,item=>!PeripheralRow(item)||item==PinnedPeripherals[0]);
        Devices = devices.ToArray();
        VisibleDeviceKeys = visibleKeys.ToArray();
        ClassicStrip = Strip.Length==3 && Strip[0]==DisplayItem.Battery && Strip[1]==DisplayItem.CodexQuota &&
            Strip[2]==DisplayItem.DeepSeek;
    }

    internal static DisplayItems Preset(int preset)
    {
        if (preset == 1)
            return Parse(new[] { Choice(DisplayItem.FiveHour, ItemPlacement.Strip), Choice(DisplayItem.Week, ItemPlacement.Strip),
                Choice(DisplayItem.DeepSeek, ItemPlacement.Hidden), Choice(DisplayItem.Battery, ItemPlacement.Hidden), Choice(DisplayItem.Nba, ItemPlacement.Hidden) });
        if (preset == 2)
            return Parse(new[] { Choice(DisplayItem.Battery, ItemPlacement.Strip), Choice(DisplayItem.Nba, ItemPlacement.Strip),
                Choice(DisplayItem.FiveHour, ItemPlacement.Hidden), Choice(DisplayItem.Week, ItemPlacement.Hidden), Choice(DisplayItem.DeepSeek, ItemPlacement.Hidden) });
        var rows = new List<DisplayItemChoice>();
        foreach (var item in DefaultOrder) rows.Add(Choice(item, item==DisplayItem.Nba?ItemPlacement.Hidden:ItemPlacement.Strip));
        return Parse(rows);
    }

    internal static DisplayItems DefaultProfile()
    {
        if (!PortablePreview.Active) return Preset(0).SetOnStrip(DisplayItem.Nba,true);
        return Parse(new[] {
            Choice(DisplayItem.Battery, ItemPlacement.Strip),
            Choice(DisplayItem.FiveHour, ItemPlacement.Strip),
            Choice(DisplayItem.Week, ItemPlacement.Strip),
        });
    }

    internal static DisplayItemChoice Choice(DisplayItem item, ItemPlacement placement)
    { return new DisplayItemChoice { Item = item.ToString(), Placement = (int)placement }; }
    internal DisplayItemChoice ChoiceFor(DisplayItem item)
    {
        var value = choices[item];
        return new DisplayItemChoice { Item = value.Item, Placement = value.Placement,
            DeviceKey = value.DeviceKey, DeviceName = value.DeviceName, Alias=value.Alias,
            MenuOrder=value.MenuOrder, StripOrder=value.StripOrder, CodexMode=value.CodexMode,
            CodexSlot=value.CodexSlot, CodexAlias=value.CodexAlias };
    }

    private static DisplayItem[] Ordered(List<DisplayItem> items, Func<DisplayItem,int?> rank)
    {
        var result=items.ToArray();
        Array.Sort(result,(a,b)=>{
            int compare=(rank(a)??Int32.MaxValue).CompareTo(rank(b)??Int32.MaxValue);
            return compare!=0?compare:items.IndexOf(a).CompareTo(items.IndexOf(b));
        });
        return result;
    }

    internal DisplayItem[] MenuItems()
    {
        var source=new List<DisplayItem>(order);
        if (PortablePreview.Active) source.RemoveAll(item=>item==DisplayItem.Nba||item==DisplayItem.DeepSeek);
        var items=new List<DisplayItem>();
        if (!source.Exists(item=>choices[item].MenuOrder.HasValue))
            foreach (var item in Strip) items.Add(MenuKey(item));
        foreach (var item in Ordered(source,key=>choices[key].MenuOrder))
            if (!items.Contains(MenuKey(item))) items.Add(MenuKey(item));
        return items.ToArray();
    }

    internal static bool PeripheralRow(DisplayItem item)
    {return item==DisplayItem.Battery||IsDevice(item);}

    internal DisplayItem[] QuickMenu()
    {
        var items=MenuItems();
        // Keep the saved order within each section, including older mixed lists.
        var result=new List<DisplayItem>();
        foreach(var item in items)if(!PeripheralRow(item))result.Add(item);
        foreach(var item in items)if(PeripheralRow(item))result.Add(item);
        return result.ToArray();
    }

    internal static DisplayItem MenuKey(DisplayItem item)
    { return IsCodexPeriod(item)?DisplayItem.CodexQuota:item; }

    internal DisplayItems Rename(DisplayItem item,string name)
    {
        return ChangeRows((key,row)=>{
            if (key==item) row.Alias=NormalizeAlias(name);
            if (key==DisplayItem.FiveHour && item==DisplayItem.CodexQuota) row.CodexAlias=NormalizeAlias(name);
        });
    }

    internal DisplayItems ReorderMenu(DisplayItem[] items)
    { return ChangeRows((key,row)=>row.MenuOrder=Rank(items,MenuKey(key))); }

    internal DisplayItems ReorderStrip(DisplayItem[] items)
    {
        var sequence = ExpandStrip(items).ToArray();
        return ChangeRows((key, row) => row.StripOrder = Rank(sequence, key));
    }

    internal DisplayItems ReorderCompact(DisplayItem[] slots)
    {
        var expanded=new List<DisplayItem>();
        foreach(var slot in slots)
            if(PeripheralRow(slot))expanded.AddRange(PinnedPeripherals);else expanded.Add(slot);
        return ReorderStrip(expanded.ToArray());
    }
    internal string CompactKey(int index)
    {
        var item=CompactItems[index];
        return PeripheralRow(item)?DisplayItem.Battery.ToString():item.ToString();
    }
    internal int CompactIndex(string key)
    {
        int raw=StripIndex(key);
        if(key=="Battery"||(raw>=0&&PeripheralRow(Strip[raw])))return Array.FindIndex(CompactItems,PeripheralRow);
        return raw<0?-1:Array.IndexOf(CompactItems,Strip[raw]);
    }
    internal string ModelName(DisplayItem item)
    {
        if(item==DisplayItem.Battery)return PortablePreview.Active?"示例":InstallationDefaults.MouseName;
        string model=choices[item].DeviceName??"";
        if(model.EndsWith("无线版")&&model.Length>3&&!Char.IsWhiteSpace(model[model.Length-4]))
            model=model.Insert(model.Length-3," ");
        return model;
    }
    internal PeripheralGlyph DeviceGlyph(DisplayItem item)
    {return item==DisplayItem.Battery?PeripheralGlyph.Mouse:PeripheralGlyphs.ForName(choices[item].DeviceName);}
    internal string QuickLabel(DisplayItem item)
    {
        if(!PeripheralRow(item)||HasAlias(item))return Label(item);
        return PeripheralGlyphs.Caption(DeviceGlyph(item))+"电量";
    }

    internal string PeripheralKey(DisplayItem item)
    {return item==DisplayItem.Battery?"Battery":DeviceKey(item);}

    internal int? LiveLevel(DisplayItem item,int? mouse,bool offline,IDictionary<string,PeripheralReading> readings)
    {
        int? value=offline?null:mouse;
        if(IsDevice(item))
        {
            PeripheralReading reading;
            value=readings!=null&&readings.TryGetValue(DeviceKey(item),out reading)&&reading!=null&&reading.Live
                ?reading.Battery:null;
        }
        return value>=0 && value<=100?value:null;
    }

    internal DisplayItem[] PeripheralOrder(DisplayItem? primary,int? mouse,bool offline,IDictionary<string,PeripheralReading> readings)
    {
        // Stable for ties and stale records. Never reorder the user's saved choices.
        var result=(DisplayItem[])PinnedPeripherals.Clone();
        var ranks=new int[result.Length];
        for(int i=0;i<result.Length;i++)
        {
            var item=result[i];
            int rank=item==primary?-1:(LiveLevel(item,mouse,offline,readings)??101);
            int j=i;
            while(j>0&&rank<ranks[j-1]){result[j]=result[j-1];ranks[j]=ranks[j-1];j--;}
            result[j]=item;ranks[j]=rank;
        }
        return result;
    }

    internal DisplayItem? LowestPeripheral(int? mouse,bool offline,IDictionary<string,PeripheralReading> readings,string previous)
    {
        DisplayItem? best=null, fallback=null;
        int minimum=101;
        foreach(var item in PinnedPeripherals)
        {
            bool retain=PeripheralKey(item)==previous;
            if(!fallback.HasValue||retain)fallback=item;
            int? value=LiveLevel(item,mouse,offline,readings);
            if(!value.HasValue)continue;
            if(value.Value<minimum||(value.Value==minimum&&retain))
            {best=item;minimum=value.Value;}
        }
        return best??fallback;
    }

    private List<DisplayItem> ExpandStrip(DisplayItem[] slots)
    {
        var items = new List<DisplayItem>(pinnedItems.Length);
        foreach (var slot in slots)
        {
            if (slot == DisplayItem.CodexQuota) items.AddRange(Array.FindAll(pinnedItems, IsCodexPeriod));
            else items.Add(slot);
        }
        return items;
    }

    internal bool CanRemoveFromStrip(DisplayItem item)
    {
        return Strip.Length > 1 || (HasCombinedCodex && IsCodexPeriod(item));
    }

    internal DisplayItems SetOnStrip(DisplayItem item,bool shown)
    {
        if (item==DisplayItem.CodexQuota) return SetQuota(QuotaMode,shown);
        bool currentlyShown = Placement(item) == ItemPlacement.Strip;
        if (currentlyShown == shown || !choices.ContainsKey(item) || (!shown && !CanRemoveFromStrip(item))) return this;

        var strip = ExpandStrip(Strip);
        if (!shown)
        {
            int index=strip.IndexOf(item);
            strip.Remove(item);
            if(PinnedPeripherals.Length>1&&PinnedPeripherals[0]==item)
            {strip.Remove(PinnedPeripherals[1]);strip.Insert(index,PinnedPeripherals[1]);}
        }
        else
        {
            int otherPeriod = IsCodexPeriod(item) ? strip.FindIndex(IsCodexPeriod) : -1;
            if (otherPeriod >= 0) strip.Insert(otherPeriod + 1, item);
            else strip.Add(item);
        }
        var sequence = strip.ToArray();
        var menu = MenuItems();
        return ChangeRows((key, row) =>
        {
            if (key == item)
                row.Placement = (int)(shown ? ItemPlacement.Strip : ItemPlacement.Hidden);
            row.StripOrder = Rank(sequence, key);
            row.MenuOrder = Rank(menu, MenuKey(key));
        });
    }

    internal static string BuiltInMouseKey
    {get{return String.IsNullOrEmpty(InstallationDefaults.MouseAddress)?null:WindowsPeripherals.Key("address:"+InstallationDefaults.MouseAddress);}}

    internal DisplayItems PinPeripheral(PeripheralDevice device)
    {
        if(device==null||!WindowsPeripherals.ValidKey(device.Key))return this;
        if(device.Key==BuiltInMouseKey)return PinExisting(DisplayItem.Battery);
        foreach(var slot in Devices)if(DeviceKey(slot)==device.Key)return PinExisting(slot);
        if(Devices.Length>=MaxDevices)return this;
        var copy=new List<DisplayItemChoice>();
        foreach(var item in order)copy.Add(ChoiceFor(item));
        var next=DeviceSlot(Devices.Length);
        var row=Choice(next,ItemPlacement.Hidden);
        row.DeviceName=WindowsPeripherals.Name(device.Name);
        row.DeviceKey=device.Key;
        copy.Add(row);
        return Parse(copy).PinExisting(next);
    }
    private DisplayItems PinExisting(DisplayItem slot)
    {return Shows(slot)?this:SetOnStrip(slot,true).ReorderMenu(QuickMenu());}

    internal DisplayItems SetQuota(CodexStripMode mode,bool shown=true)
    {
        int index=StripIndex("CodexQuota");
        if ((!shown && (index<0 || Strip.Length==1)) || (shown && index>=0 && QuotaMode==mode)) return this;
        // Replace the slot in one pass, including when it is the last icon on the strip.
        var strip=new List<DisplayItem>(Strip);
        if (index>=0) strip.RemoveAt(index);
        else index=Math.Min(strip.Count,choices[DisplayItem.FiveHour].CodexSlot??strip.Count);
        if (shown)
        {
            if (mode!=CodexStripMode.FiveHour) strip.Insert(index,DisplayItem.Week);
            if (mode!=CodexStripMode.Week) strip.Insert(index,DisplayItem.FiveHour);
        }
        var sequence=strip.ToArray();
        var menu=MenuItems();
        return ChangeRows((key,row)=>
        {
            row.StripOrder=Rank(sequence,key);
            row.MenuOrder=Rank(menu,MenuKey(key));
            if (!IsCodexPeriod(key)) return;
            if (row.StripOrder.HasValue) row.Placement=(int)ItemPlacement.Strip;
            else if (row.Placement==(int)ItemPlacement.Strip) row.Placement=(int)ItemPlacement.Hidden;
            if (key==DisplayItem.FiveHour)
            {
                row.CodexMode=(int)mode;
                row.CodexSlot=index;
            }
        });
    }

    private static int? Rank(DisplayItem[] items,DisplayItem key)
    { int index=Array.IndexOf(items,key);return index<0?(int?)null:index; }

    private DisplayItems ChangeRows(Action<DisplayItem,DisplayItemChoice> change)
    {
        var rows=new List<DisplayItemChoice>();
        foreach (var item in order) {var row=ChoiceFor(item);change(item,row);rows.Add(row);}
        return Parse(rows);
    }

    private static string NormalizeAlias(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return null;
        string name=WindowsPeripherals.Name(value);
        return name.Length>0?name:null;
    }

    internal static DisplayItems Parse(IEnumerable<DisplayItemChoice> rows)
    {
        if (rows == null) throw new InvalidDataException("显示项目设置为空。");
        var sequence = new List<DisplayItem>();
        var choices = new Dictionary<DisplayItem, DisplayItemChoice>();
        var slots = new HashSet<DisplayItem>();
        var deviceKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            DisplayItem item;
            if (row == null || !Enum.TryParse(row.Item, out item) || !Enum.IsDefined(typeof(DisplayItem), item) ||
                item.ToString() != row.Item || item == DisplayItem.CodexQuota) continue;
            if (PortablePreview.Active && (item == DisplayItem.Nba || item == DisplayItem.DeepSeek)) continue;
            if (!slots.Add(item) || row.Placement < 0 || row.Placement > (int)ItemPlacement.Strip)
                throw new InvalidDataException("显示项目设置有重复或无效内容。");
            // Old files used 1 for panel-only. Keep the item and its metadata, but only a pinned icon is active.
            var choice = Choice(item, row.Placement==(int)ItemPlacement.Strip ? ItemPlacement.Strip : ItemPlacement.Hidden);
            choice.Alias=NormalizeAlias(row.Alias);
            choice.MenuOrder=row.MenuOrder;
            choice.StripOrder=row.StripOrder;
            if (item==DisplayItem.FiveHour)
            {
                choice.CodexAlias=NormalizeAlias(row.CodexAlias);
                if (row.CodexMode.HasValue && Enum.IsDefined(typeof(CodexStripMode),row.CodexMode.Value))
                    choice.CodexMode=row.CodexMode;
                if (row.CodexSlot>=0 && row.CodexSlot<MaxStripItems) choice.CodexSlot=row.CodexSlot;
            }
            if (IsDevice(item))
            {
                if (!WindowsPeripherals.ValidKey(row.DeviceKey))
                    throw new InvalidDataException("所选外设无法识别，请重新添加。");
                if (!deviceKeys.Add(row.DeviceKey))
                    throw new InvalidDataException("同一台外设只能添加一次。");
                // Keep the first row readable by the previous one-device release.
                item = DeviceSlot(deviceKeys.Count - 1);
                choice.Item = item.ToString();
                choice.DeviceKey = row.DeviceKey;
                choice.DeviceName = WindowsPeripherals.Name(row.DeviceName);
            }
            sequence.Add(item);
            choices.Add(item, choice);
        }
        foreach (var item in DefaultOrder)
        {
            if (choices.ContainsKey(item)) continue;
            sequence.Add(item);
            choices.Add(item, Choice(item, ItemPlacement.Hidden));
        }
        var result = new DisplayItems(sequence.ToArray(), choices);
        if (result.Strip.Length == 0) throw new InvalidDataException("请至少保留一个常驻小条的项目。");
        return result;
    }

    internal static DisplayItems TryReadProfile(string file)
    {
        try
        {
            if (new FileInfo(file).Length > 8192) return null;
            return Parse(new JavaScriptSerializer().Deserialize<DisplayItemChoice[]>(File.ReadAllText(file)));
        }
        catch (IOException) { return null; }
        catch (InvalidDataException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (OverflowException) { return null; }
    }

    internal static DisplayItems Load(string file)
    {
        // Recovery belongs to WelcomeFlow.Start, never to an isolated profile import.
        return TryReadProfile(file)??DefaultProfile();
    }

    internal void Save(string file)
    {
        var rows = new List<DisplayItemChoice>();
        foreach (var item in order) rows.Add(ChoiceFor(item));
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(rows), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp,file,TryReadProfile(file)!=null?file+".bak":file+".invalid");
            else File.Move(temp,file);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal Size CompactSize(bool horizontal, float scale)
    {
        return new CompactStripLayout(CompactItems.Length, horizontal, DockCorner.None).PixelSize(scale);
    }

    internal int HeaderHeight { get { return ClassicPanel ? 206 : Layout.Height; } }
    internal int HistoryDelta { get { return HeaderHeight - 206; } }

    internal static readonly RectangleF DetailsLink = new RectangleF(298, 12, 88, 23);

    internal static string Name(DisplayItem item)
    {
        if (PortablePreview.Active)
        {
            if (item == DisplayItem.Battery) return "鼠标电量 · 示例";
            if(PortableQuota.Live&&IsCodexPeriod(item))return item==DisplayItem.Week?"Codex 一周额度":"Codex 五小时额度";
            if(PortableQuota.Live&&item==DisplayItem.CodexQuota)return "Codex 额度";
            if (item == DisplayItem.FiveHour) return "Codex 五小时额度 · 示例";
            if (item == DisplayItem.Week) return "Codex 一周额度 · 示例";
            if (item == DisplayItem.CodexQuota) return "Codex 额度 · 示例";
        }
        switch (item)
        {
            case DisplayItem.Battery: return "鼠标电量";
            // Keep the persisted item ID so the league occupies the same saved slot.
            case DisplayItem.Nba: return SportsLeague.Dual ? "赛事" : SportsLeague.Active.ItemName;
            case DisplayItem.FiveHour: return "Codex 五小时额度";
            case DisplayItem.Week: return "Codex 一周额度";
            case DisplayItem.CodexQuota: return "Codex 额度";
            case DisplayItem.Device:
            case DisplayItem.Device2:
            case DisplayItem.Device3: return "外设";
            default: return "DeepSeek 余额";
        }
    }
    internal static string Category(DisplayItem item)
    {
        if (item == DisplayItem.Battery || IsDevice(item)) return "设备状态";
        if (item == DisplayItem.Nba) return "赛事追踪";
        return "AI 额度与用量";
    }
}

internal enum CornerLayoutKind { Automatic, Elbow, Grid, Horizontal, Vertical }

internal struct CornerLayoutChoice
{
    internal readonly CornerLayoutKind Kind;
    internal readonly int Columns;
    internal readonly string DraggedItem;

    internal CornerLayoutChoice(CornerLayoutKind kind, int columns, string draggedItem)
    {
        Kind = kind;
        Columns = columns;
        DraggedItem = draggedItem;
    }

    internal bool ValidFor(int count)
    {
        if (count < 2 || count > DisplayItems.MaxStripItems) return false;
        if (Kind == CornerLayoutKind.Elbow) return Columns >= 2 && Columns < count;
        if (Kind == CornerLayoutKind.Grid) return Columns >= 2 && Columns <= count / 2 && count % Columns == 0;
        return Columns == 0 && (Kind == CornerLayoutKind.Automatic || Kind == CornerLayoutKind.Horizontal ||
            Kind == CornerLayoutKind.Vertical);
    }
}

internal struct CompactStripLayout
{
    private const int Cell = 52;
    private const int TailLength = 44;
    private readonly bool right, bottom, verticalEntry;
    private readonly int count, columns, rows, automaticBend;
    internal readonly bool Bent;
    internal readonly bool AtCorner;
    internal readonly Size Size;
    internal readonly Size Footprint;
    internal readonly RectangleF Tail;
    internal readonly Point BodyOffset;
    private readonly bool gridTail;

    internal CompactStripLayout(int count, bool horizontal, DockCorner corner,
        CornerLayoutChoice choice = default(CornerLayoutChoice), int draggedIndex = -1, bool quickActions = false)
    {
        this.count = count;
        AtCorner = corner != DockCorner.None;
        right = corner == DockCorner.TopRight || corner == DockCorner.BottomRight;
        bottom = corner == DockCorner.BottomLeft || corner == DockCorner.BottomRight;
        CornerLayoutKind kind = AtCorner && choice.ValidFor(count) ? choice.Kind : CornerLayoutKind.Automatic;
        if (AtCorner && kind == CornerLayoutKind.Automatic && count >= 2 && draggedIndex == count - 1)
            kind = CornerLayoutKind.Horizontal;
        Bent = AtCorner && count >= 3 && (kind == CornerLayoutKind.Elbow || (kind == CornerLayoutKind.Automatic && draggedIndex != 0));
        automaticBend = Bent && kind == CornerLayoutKind.Automatic && draggedIndex > 0 && draggedIndex < count - 1 ? draggedIndex : -1;
        verticalEntry = corner == DockCorner.BottomLeft && automaticBend >= 0;
        if (Bent)
        {
            columns = kind == CornerLayoutKind.Elbow ? choice.Columns : 1 + (automaticBend >= 0 ? automaticBend : count / 2);
            if (verticalEntry) columns = count - automaticBend;
            rows = count + 1 - columns;
            Size = new Size(columns * Cell + 8, rows * Cell + 8);
        }
        else if (kind == CornerLayoutKind.Grid)
        {
            columns = choice.Columns;
            rows = count / columns;
            Size = new Size(columns * Cell + 8, rows * Cell + 8);
        }
        else
        {
            if (kind == CornerLayoutKind.Horizontal || kind == CornerLayoutKind.Vertical)
                horizontal = kind == CornerLayoutKind.Horizontal;
            columns = horizontal ? count : 1;
            rows = horizontal ? 1 : count;
            Size = new Size(columns * Cell + (horizontal ? 8 : 0), rows * Cell + (horizontal ? 0 : 8));
        }
        Footprint=Size;
        Tail=RectangleF.Empty;
        BodyOffset=Point.Empty;
        gridTail=!Bent && columns>1 && rows>1 && quickActions;
        if (!quickActions || count==0) return;
        var last=Slot(count-1);
        var cornerSlot=CornerSlot();
        bool extendAcross=Bent ? last.Y==cornerSlot.Y && last.X!=cornerSlot.X : horizontal && !gridTail;
        if (extendAcross)
        {
            int x=Bent&&right?0:Size.Width;
            if (Bent&&right) BodyOffset=new Point(TailLength,0);
            Tail=new RectangleF(x,Bent&&bottom?Size.Height-Cell:0,TailLength,Cell);
            Footprint=new Size(Size.Width+TailLength,Size.Height);
        }
        else
        {
            int y=Bent&&bottom?0:Size.Height;
            if (Bent&&bottom) BodyOffset=new Point(0,TailLength);
            Tail=new RectangleF(gridTail?last.X:Bent&&right?Size.Width-Cell:0,y,Cell,TailLength);
            Footprint=new Size(Size.Width,Size.Height+TailLength);
        }
    }

    internal Size PixelSize(float scale)
    { return new Size((int)Math.Round(Footprint.Width * scale), (int)Math.Round(Footprint.Height * scale)); }

    internal RectangleF Slot(int index)
    {
        int column = index % columns, row = index / columns;
        if (Bent)
        {
            int edgeColumn = right ? columns - 1 : 0;
            if (verticalEntry)
            {
                // Enter the bottom-left turn from above so the first icon stays at the head of the strip.
                row = Math.Min(index, automaticBend);
                column = Math.Max(0, index - automaticBend);
            }
            else if (automaticBend >= 0)
            {
                // Follow the original strip to the anchor, then turn inward on the vertical edge.
                int pastBend = Math.Max(0, index - automaticBend);
                column = index <= automaticBend ? (right ? index : automaticBend - index) : edgeColumn;
                row = bottom ? rows - 1 - pastBend : pastBend;
            }
            else if (bottom)
            {
                int bottomRow = rows - 1;
                row = Math.Min(index, bottomRow);
                column = index < bottomRow ? edgeColumn : index - bottomRow;
            }
            else if (index >= columns) { column = edgeColumn; row = index - columns + 1; }
        }
        int left = right ? Size.Width - columns * Cell : 0;
        int top = bottom ? Size.Height - rows * Cell : 0;
        return new RectangleF(BodyOffset.X+left + column * Cell,BodyOffset.Y+top + row * Cell,Cell,Cell);
    }

    internal RectangleF CornerSlot()
    { return new RectangleF(BodyOffset.X+(right?Size.Width-Cell:0),BodyOffset.Y+(bottom?Size.Height-Cell:0),Cell,Cell); }

    internal RectangleF ActionBounds(bool sort)
    {
        if (Tail.IsEmpty) return RectangleF.Empty;
        float half=(Tail.Height-6)/2;
        return new RectangleF(Tail.X+4,Tail.Y+3+(sort?half:0),Tail.Width-8,half);
    }

    internal RectangleF RemoveBounds(int index)
    {
        var slot=Slot(index);
        return new RectangleF(slot.Right-20,slot.Top+4,17,17);
    }

    internal GraphicsPath Outline(float inset)
    {
        if (Bent) return BentOutline(inset);
        var bounds=new RectangleF(inset,inset,Footprint.Width-2*inset,Footprint.Height-2*inset);
        if (!gridTail) return Drawing.Rounded(bounds,23);
        var shape=Drawing.Rounded(new RectangleF(inset,inset,Size.Width-2*inset,Size.Height-2*inset),23);
        shape.FillMode=FillMode.Winding;
        var extension=new RectangleF(Tail.X+inset,Tail.Y-20,Tail.Width-2*inset,Tail.Height+20-inset);
        using (var tail=Drawing.Rounded(extension,18)) shape.AddPath(tail,false);
        return shape;
    }

    internal int SlotAt(PointF point)
    {
        for (int index = 0; index < count; index++)
        {
            var slot = Slot(index);
            slot.Inflate(-4, -4);
            if (slot.Contains(point)) return index;
        }
        return -1;
    }

    internal GraphicsPath BentOutline(float inset)
    {
        float width = Footprint.Width - inset, height = Footprint.Height - inset, arm = Cell - inset;
        var points = new[] { new PointF(inset,inset), new PointF(width,inset), new PointF(width,arm),
            new PointF(arm,arm), new PointF(arm,height), new PointF(inset,height) };
        var path = new GraphicsPath();
        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            float radius = i == 3 ? 8 : 19;
            var before = InsetToward(point, points[(i + points.Length - 1) % points.Length], radius);
            var after = InsetToward(point, points[(i + 1) % points.Length], radius);
            path.AddBezier(before, InsetToward(point, before, radius * .45f),
                InsetToward(point, after, radius * .45f), after);
        }
        path.CloseFigure();
        using (var flip = new Matrix(right ? -1 : 1, 0, 0, bottom ? -1 : 1,
            right ? Footprint.Width : 0, bottom ? Footprint.Height : 0))
            path.Transform(flip);
        return path;
    }

    private static PointF InsetToward(PointF from, PointF to, float distance)
    { return new PointF(from.X + Math.Sign(to.X - from.X) * distance, from.Y + Math.Sign(to.Y - from.Y) * distance); }
}

internal sealed class DisplayValue
{
    internal string Value, Detail;
    internal bool Quiet;

    internal static DisplayValue Game(LeagueSnapshot sports)
    {
        var league = sports == null ? SportsLeague.Active : sports.League;
        if (sports == null || sports.Pending) return new DisplayValue { Value = "待更新", Detail = league.TrackedName + "赛程", Quiet = true };
        if (sports.Error != null) return new DisplayValue { Value = "待更新", Detail = league.Name + " 数据暂不可用", Quiet = true };
        var game = sports.Live && sports.Today != null && sports.Today.State == "in" ? sports.Today : (sports.Next ?? sports.Today);
        if (game == null) return new DisplayValue { Value = "暂无赛程", Detail = league.TrackedName, Quiet = true };
        bool score = (game.State == "in" || game.State == "post") && game.HasFinalScore;
        string matchup = league.IsFootball ? league.TrackedName + " vs " + game.OpponentLabel : game.Away + " @ " + game.Home;
        if (score)
        {
            return new DisplayValue { Value = game.TrackedScore,
                Detail = league.TrackedName + " vs " + game.OpponentLabel + (game.State == "in" ? " · 直播" : " · 已结束") };
        }
        return new DisplayValue { Value = game.TimeValid ? game.Beijing.ToString("MM/dd HH:mm") : "时间待定",
            Detail = matchup + " · 北京时间" };
    }
}
