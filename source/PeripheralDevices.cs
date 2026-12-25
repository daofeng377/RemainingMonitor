using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;

internal sealed class PeripheralDevice
{
    internal string Key, Name;
    internal string Source, Reason;
    internal bool? Connected;
    internal int? Battery;
    internal bool Charging, Headset;
    internal string BatteryNode; // Runtime only. Never serialized with the last reading.
}

internal sealed class PeripheralInventory
{
    internal bool Available;
    internal readonly List<PeripheralDevice> Devices = new List<PeripheralDevice>();
}

internal static partial class WindowsPeripherals
{
    private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
    private const string ContainerProperty = "System.Devices.Aep.ContainerId";
    private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
    private const string BatteryFormat = "104EA319-6EE2-4701-BD47-8DDBF425BBE5";
    private static readonly string[] Requested = { AddressProperty, ContainerProperty, ConnectedProperty };

    // Keep WinRT activation failures local to this optional feature.
    internal static PeripheralInventory Scan() { return Scan(null,null,true); }
    internal static PeripheralInventory Search(ICollection<string> skip){return Scan(null,skip,true);}

    internal static PeripheralInventory Scan(ICollection<string> selectedKeys)
    { return Scan(selectedKeys,null); }

    internal static PeripheralInventory Discover(ICollection<string> excludedKeys)
    { return Scan(null,excludedKeys); }

    private static PeripheralInventory Scan(ICollection<string> selectedKeys,ICollection<string> excludedKeys,bool manual=false)
    {
        PeripheralInventory result;
        try{result=ScanBluetooth(selectedKeys,excludedKeys,manual);}
        catch(Exception e){Optional(e);result=new PeripheralInventory();}
        ScanAdditional(result,selectedKeys,excludedKeys);
        return result;
    }

    private static PeripheralInventory ScanBluetooth(ICollection<string> selectedKeys,ICollection<string> excludedKeys,bool manual=false)
    {
        try { return ScanPaired(selectedKeys,excludedKeys,manual); }
        catch (UnauthorizedAccessException) { return new PeripheralInventory(); }
        catch (System.Runtime.InteropServices.COMException) { return new PeripheralInventory(); }
        catch (InvalidOperationException) { return new PeripheralInventory(); }
        catch (TypeLoadException) { return new PeripheralInventory(); }
        catch (FileNotFoundException) { return new PeripheralInventory(); }
        catch (PlatformNotSupportedException) { return new PeripheralInventory(); }
        catch (MissingMethodException) { return new PeripheralInventory(); }
        catch (BadImageFormatException) { return new PeripheralInventory(); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static PeripheralInventory ScanPaired(ICollection<string> selectedKeys,ICollection<string> excludedKeys,bool manual=false)
    {
        string selector = "(" + BluetoothDevice.GetDeviceSelectorFromPairingState(true) + ") OR (" +
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) + ")";
        var operation = DeviceInformation.FindAllAsync(selector, Requested, DeviceInformationKind.AssociationEndpoint);
        try
        {
            var clock = Stopwatch.StartNew();
            while (operation.Status == AsyncStatus.Started && clock.ElapsedMilliseconds < 6000) Thread.Sleep(50);
            if (operation.Status == AsyncStatus.Started)
            {
                operation.Cancel();
                return new PeripheralInventory();
            }
            if (operation.Status != AsyncStatus.Completed) return new PeripheralInventory();
            var addresses = new Dictionary<string,string>(StringComparer.Ordinal);
            var lowEnergy = new Dictionary<string,string>();
            var devices = new Dictionary<string,PeripheralDevice>(StringComparer.Ordinal);
            foreach (var endpoint in operation.GetResults())
            {
                string address = ParseAddress(Property(endpoint, AddressProperty) as string);
                var container = Property(endpoint, ContainerProperty) as Guid?;
                string identity = address != null ? "address:" + address :
                    container.HasValue && container.Value != Guid.Empty ? "container:" + container.Value : "endpoint:" + endpoint.Id;
                string key = Key(identity);
                if(!Wanted(key,selectedKeys,excludedKeys))continue;
                var connection = Property(endpoint, ConnectedProperty) as bool?;
                if(connection==true && endpoint.Id.StartsWith("BluetoothLE",StringComparison.OrdinalIgnoreCase))
                    lowEnergy[key]=endpoint.Id;
                PeripheralDevice device;
                if (!devices.TryGetValue(key, out device))
                {
                    device = new PeripheralDevice { Key=key, Name=Name(endpoint.Name), Connected=connection };
                    devices.Add(key,device);
                    if(address!=null)addresses.Add(key,address);
                }
                else
                {
                    device.Connected=MergeConnection(device.Connected,connection);
                    if (device.Name == "未命名蓝牙设备") device.Name = Name(endpoint.Name);
                }
            }
            var result = new PeripheralInventory { Available=true };
            var nodes = new Dictionary<string,List<string>>(StringComparer.Ordinal);
            foreach (var item in addresses)
                if (devices[item.Key].Connected == true) nodes[item.Value] = new List<string>();
            if (nodes.Count > 0)
            {
                MatchNodes("BTHLE",nodes);
                MatchNodes("BTHENUM",nodes);
            }
            var budget=Stopwatch.StartNew();
            foreach (var item in devices.Values)
            {
                string address;
                List<string> matches;
                string le;
                lowEnergy.TryGetValue(item.Key,out le);
                matches=null;
                if(addresses.TryGetValue(item.Key,out address))nodes.TryGetValue(address,out matches);
                if(item.Connected==true){
                    try{ReadBluetooth(item,matches,le,budget,manual);}
                    catch(Exception e){Optional(e);item.Reason="本次读取失败，请稍后重新搜索。";}
                }
                result.Devices.Add(item);
            }
            result.Devices.Sort(delegate(PeripheralDevice a, PeripheralDevice b)
            {
                int connected = (b.Connected==true).CompareTo(a.Connected==true);
                return connected!=0 ? connected : String.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase);
            });
            return result;
        }
        finally { if(operation.Status!=AsyncStatus.Started)operation.Close(); }
    }

    internal static bool? MergeConnection(bool? first,bool? second)
    {
        if(first==true||second==true)return true;
        if(first==false&&second==false)return false;
        return null;
    }

    private static object Property(DeviceInformation info, string name)
    {
        object value;
        return info.Properties.TryGetValue(name,out value) ? value : null;
    }

    internal static string ParseAddress(string value)
    {
        if (String.IsNullOrEmpty(value)) return null;
        value = value.Replace(":","").Replace("-","").ToUpperInvariant();
        return Regex.IsMatch(value,@"\A[0-9A-F]{12}\z") && value!="000000000000" ? value : null;
    }

    internal static string Key(string value)
    {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
    }

    internal static bool ValidKey(string value)
    { return value!=null && Regex.IsMatch(value,@"\A[0-9A-F]{64}\z"); }

    internal static string Name(string value)
    {
        var text=new StringBuilder();
        foreach(char c in (value??"").Trim())
        {
            if(!Char.IsControl(c))text.Append(c);
            if(text.Length==64)break;
        }
        return text.Length==0?"未命名蓝牙设备":text.ToString();
    }

    private static void MatchNodes(string bus, Dictionary<string,List<string>> addresses)
    {
        uint count;
        const uint presentOnBus=0x100|0x01; // PRESENT | ENUMERATOR
        if(Native.CM_Get_Device_ID_List_SizeW(out count,bus,presentOnBus)!=0 || count==0 || count>1048576)return;
        var list=new char[count];
        if(Native.CM_Get_Device_ID_ListW(bus,list,count,presentOnBus)!=0)return;
        string prefix=bus+"\\DEV_";
        foreach(string id in new string(list).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries))
        {
            string address=NodeAddress(id,prefix);
            if(address==null)continue;
            List<string> matches;
            if(addresses.TryGetValue(address,out matches))matches.Add(id);
        }
    }

    // HFP can own the only battery property. Match the complete remote address,
    // never a display name or a fragment of the service UUID.
    internal static string NodeAddress(string id,string prefix)
    {
        if(id.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&id.Length>prefix.Length+12&&id[prefix.Length+12]=='\\')
            return ParseAddress(id.Substring(prefix.Length,12));
        if(!id.StartsWith(@"BTHENUM\{0000111e-",StringComparison.OrdinalIgnoreCase))return null;
        int start=id.LastIndexOf('&')+1;
        if(start<=id.LastIndexOf('\\')||start+12>=id.Length||id[start+12]!='_')return null;
        return ParseAddress(id.Substring(start,12));
    }

    private static bool ReadBattery(PeripheralDevice device,string nodeId)
    {
        uint node;
        if(Native.CM_Locate_DevNodeW(out node,nodeId,0)!=0)return false;
        uint type;
        var level=DecodeBatteryValue(node);
        if(!level.HasValue)return false;
        device.Battery=level;
        device.Source="蓝牙 · 系统电量";
        device.Headset=nodeId.StartsWith(@"BTHENUM\{0000111e-",StringComparison.OrdinalIgnoreCase)||
            PeripheralGlyphs.ForName(device.Name)==PeripheralGlyph.Headphones;
        if(device.Headset)device.BatteryNode=nodeId;
        var bytes=Property(node,3,out type);
        device.Charging=type==17&&bytes!=null&&bytes.Length==1&&bytes[0]!=0;
        return true;
    }

    internal static PeripheralInventory ReadHeadsets(Dictionary<string,string> targets)
    {
        var data=new PeripheralInventory{Available=true};
        foreach(var pair in targets)
        {
            var device=new PeripheralDevice{Key=pair.Key,Connected=true,Name="耳机"};
            if(ReadBattery(device,pair.Value))data.Devices.Add(device);
            else data.Available=false;
        }
        return data;
    }

    private static byte[] Property(uint node,uint id,out uint type)
    {
        var key=new Native.PropertyKey(BatteryFormat,id);
        var data=new byte[4];
        uint size=4;
        if(Native.CM_Get_DevNode_PropertyW(node,ref key,out type,data,ref size,0)!=0||size==0||size>4)return null;
        Array.Resize(ref data,(int)size);
        return data;
    }

    internal static int? DecodeBattery(uint type,byte[] bytes)
    {
        if(bytes==null)return null;
        uint value=type==3&&bytes.Length==1?bytes[0]:type==7&&bytes.Length==4?BitConverter.ToUInt32(bytes,0):UInt32.MaxValue;
        return value<=100?(int?)value:null;
    }
}

internal class PeripheralCache
{
    internal const string FileName="device-last.json";
    public string Key { get; set; }
    public int Battery { get; set; }
    public long ReadAt { get; set; }
}

internal sealed class PeripheralCacheFile : PeripheralCache
{
    public PeripheralCache[] Additional { get; set; }

    internal static Dictionary<string, PeripheralCache> Load(string file)
    {
        var result = new Dictionary<string, PeripheralCache>(StringComparer.Ordinal);
        try
        {
            if (new FileInfo(file).Length > 512) return result;
            var payload = new JavaScriptSerializer().Deserialize<PeripheralCacheFile>(File.ReadAllText(file));
            if (payload == null) return result;
            var latest = DateTime.UtcNow.AddMinutes(1).Ticks;
            AddValid(result, new PeripheralCache { Key = payload.Key, Battery = payload.Battery, ReadAt = payload.ReadAt }, latest);
            if (payload.Additional != null)
                foreach (var record in payload.Additional)
                    AddValid(result, record, latest);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (OverflowException) { }
        return result;
    }

    private static void AddValid(Dictionary<string, PeripheralCache> result, PeripheralCache record, long latest)
    {
        if (record == null || !WindowsPeripherals.ValidKey(record.Key) || record.Battery < 0 || record.Battery > 100 ||
            record.ReadAt <= 0 || record.ReadAt > latest) return;
        PeripheralCache previous;
        if (result.TryGetValue(record.Key, out previous))
        {
            if (previous.ReadAt < record.ReadAt) result[record.Key] = record;
        }
        else if (result.Count < DisplayItems.MaxDevices) result.Add(record.Key, record);
    }

    internal static void Save(string file, List<PeripheralCache> records)
    {
        // The first record retains the top-level fields read by the previous release.
        var payload = new PeripheralCacheFile();
        if (records.Count > 0)
        {
            payload.Key = records[0].Key;
            payload.Battery = records[0].Battery;
            payload.ReadAt = records[0].ReadAt;
            if (records.Count > 1) payload.Additional = records.GetRange(1, records.Count - 1).ToArray();
        }
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(payload),Encoding.UTF8);
            if(File.Exists(file))File.Replace(temp,file,null);
            else File.Move(temp,file);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
}

internal sealed class PeripheralReading
{
    internal string FeedbackSource;
    internal BatterySignal Signal;
    internal string BatteryNode;
    internal bool Charging;
    internal bool Headset;
    internal string Status;
    internal int? Battery;
    internal bool Live;
    internal PeripheralCache Recent;

    internal static PeripheralReading Describe(PeripheralInventory inventory,string key,PeripheralCache previous,DateTime now)
    {
        var record=previous!=null&&previous.Key==key?previous:null;
        var device=inventory==null?null:inventory.Devices.Find(d=>d.Key==key);
        if (device!=null&&device.Connected==true&&device.Battery.HasValue)
        {
            return new PeripheralReading { Status=device.Charging?"充电中":"已连接",Battery=device.Battery,Live=true,Charging=device.Charging,Headset=device.Headset,BatteryNode=device.BatteryNode,
                Recent=new PeripheralCache {Key=key,Battery=device.Battery.Value,ReadAt=now.Ticks} };
        }
        string status;
        if(inventory==null)status="正在读取";
        else if(!inventory.Available)status="状态暂不可用";
        else if(device==null)status="配对列表中未找到";
        else if(device.Connected==false)status="已断开";
        else if(!device.Connected.HasValue)status="连接状态未知";
        else return new PeripheralReading { Status="已连接 · 暂无电量",Recent=record,FeedbackSource=device.Source,Headset=device.Headset };
        return new PeripheralReading { Status=record==null?status:status+" · 最近记录",
            Battery=record==null?(int?)null:record.Battery,Recent=record };
    }
}
