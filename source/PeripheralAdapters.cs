using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Foundation;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Gaming.Input;
using Windows.Storage.Streams;

// Compiled-in, read-only adapters. The host never loads code from a device or a profile.
internal static partial class WindowsPeripherals
{
    internal sealed class BrandAdapter
    {
        internal readonly Predicate<string> Match;
        internal readonly bool PreferAudio;
        internal readonly Func<string,int?> Read;
        internal BrandAdapter(Predicate<string> match,bool audio,Func<string,int?> read)
        { Match=match;PreferAudio=audio;Read=read; }
    }
    private static readonly BrandAdapter[] brands={
        new BrandAdapter(name=>name.IndexOf("HECATE G5",StringComparison.OrdinalIgnoreCase)>=0,true,null)
    };
    internal static bool TryBrand(PeripheralDevice item,string id,BrandAdapter adapter)
    {
        if(item.Battery.HasValue||adapter.Read==null)return false;
        try {
            if(!adapter.Match(item.Name))return false;
            int? level=adapter.Read(id);
            if(level>=0&&level<=100){item.Battery=level;item.Source="品牌接口";return true;}
        } catch(Exception e){Optional(e);}
        return false;
    }
    private static void Optional(Exception e)
    {
        if(e is OutOfMemoryException||e is AccessViolationException)throw e;
        Trace.TraceWarning("Optional battery reader: "+e.GetType().Name);
    }
    private static readonly object routes=new object();
    private static readonly Dictionary<string,string> nodesByKey=new Dictionary<string,string>();
    private static readonly Dictionary<string,DateTime> nextGatt=new Dictionary<string,DateTime>();
    private static readonly HashSet<string> gattBusy=new HashSet<string>();
    private static readonly HashSet<string> gattPreferred=new HashSet<string>();
    private static bool BeginGatt(string key,bool manual)
    {
        lock(routes){
            DateTime due;
            if(!manual&&nextGatt.TryGetValue(key,out due)&&due>DateTime.UtcNow&&due<DateTime.UtcNow.AddMinutes(11))return false;
            return gattBusy.Add(key);
        }
    }
    private static void ReadBluetooth(PeripheralDevice item,List<string> nodes,string le,Stopwatch budget,bool manual)
    {
        bool preferService;
        lock(routes)preferService=gattPreferred.Contains(item.Key);
        if(preferService && TryGatt(item,le,budget,manual))return;
        if(nodes!=null){
            string preferred;
            lock(routes)nodesByKey.TryGetValue(item.Key,out preferred);
            if(preferred==null)
                foreach(var profile in brands)if(profile.PreferAudio&&profile.Match(item.Name))
                    preferred=nodes.Find(id=>id.StartsWith(@"BTHENUM\{0000111e-",StringComparison.OrdinalIgnoreCase));
            if(preferred!=null&&nodes.Remove(preferred))nodes.Insert(0,preferred);
            foreach(string id in nodes)if(ReadBattery(item,id)){
                lock(routes){if(nodesByKey.Count>=128)nodesByKey.Clear();nodesByKey[item.Key]=id;}
                return;
            }
        }
        if(!preferService && TryGatt(item,le,budget,manual))return;
        foreach(var adapter in brands)if(TryBrand(item,le??item.Key,adapter))break;
        if(!item.Battery.HasValue)item.Reason="未读到蓝牙电量。请唤醒设备后重试，或检查厂商应用。";
        item.Headset=PeripheralGlyphs.ForName(item.Name)==PeripheralGlyph.Headphones;
    }
    private static bool TryGatt(PeripheralDevice item,string le,Stopwatch budget,bool manual)
    {
        if(le!=null&&budget.ElapsedMilliseconds<4500&&BeginGatt(item.Key,manual)){
            try{
                item.Battery=ReadGatt(le,budget);
                if(item.Battery.HasValue)item.Source="蓝牙 · 标准电量服务";
            }catch(Exception e){Optional(e);}
            finally{
                lock(routes){
                    gattBusy.Remove(item.Key);
                    if(nextGatt.Count>=128)nextGatt.Clear();
                    if(item.Battery.HasValue){
                        if(gattPreferred.Count>=128)gattPreferred.Clear();
                        nextGatt.Remove(item.Key);gattPreferred.Add(item.Key);
                    }else{
                        bool wasLive=gattPreferred.Remove(item.Key);
                        nextGatt[item.Key]=DateTime.UtcNow.AddSeconds(wasLive?15:600);
                    }
                }
            }
        }
        if(item.Battery.HasValue)item.Headset=PeripheralGlyphs.ForName(item.Name)==PeripheralGlyph.Headphones;
        return item.Battery.HasValue;
    }

    private static T Wait<T>(IAsyncOperation<T> operation,Stopwatch clock)
    {
        try{
            while(operation.Status==AsyncStatus.Started&&clock.ElapsedMilliseconds<4500)Thread.Sleep(20);
            if(operation.Status==AsyncStatus.Started){operation.Cancel();throw new TimeoutException();}
            return operation.GetResults();
        }finally{if(operation.Status!=AsyncStatus.Started)operation.Close();}
    }
    internal static int? StandardLevel(byte[] value)
    {return value!=null&&value.Length==1&&value[0]<=100?(int?)value[0]:null;}
    private static int? ReadGatt(string id,Stopwatch clock)
    {
        using(var device=Wait(BluetoothLEDevice.FromIdAsync(id),clock)){
            if(device==null||device.ConnectionStatus!=BluetoothConnectionStatus.Connected)return null;
            var result=Wait(device.GetGattServicesForUuidAsync(GattServiceUuids.Battery),clock);
            try{
                if(result.Status!=GattCommunicationStatus.Success||result.Services.Count!=1)return null;
                var list=Wait(result.Services[0].GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel),clock);
                if(list.Status!=GattCommunicationStatus.Success||list.Characteristics.Count!=1)return null;
                var ch=list.Characteristics[0];
                if((ch.CharacteristicProperties&GattCharacteristicProperties.Read)==0)return null;
                var read=Wait(ch.ReadValueAsync(BluetoothCacheMode.Uncached),clock);
                if(read.Status!=GattCommunicationStatus.Success||read.Value==null||read.Value.Length!=1)return null;
                using(var reader=DataReader.FromBuffer(read.Value))return StandardLevel(new[]{reader.ReadByte()});
            }finally{foreach(var service in result.Services)service.Dispose();}
        }
    }

    internal static int? Capacity(int? remaining,int? full)
    {
        if(!remaining.HasValue||!full.HasValue||full<=0||remaining<0||remaining>full)return null;
        return (int)Math.Round(100.0*remaining.Value/full.Value,MidpointRounding.AwayFromZero);
    }
    internal static bool Wanted(string key,ICollection<string> selected,ICollection<string> excluded)
    {return (selected==null||selected.Contains(key))&&(excluded==null||!excluded.Contains(key));}

    private static void ScanAdditional(PeripheralInventory data,ICollection<string> selected,ICollection<string> excluded)
    {
        if(selected!=null&&data.Devices.Count==selected.Count)return;
        var controllers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try{ScanControllers(data,selected,excluded,controllers);}catch(Exception e){Optional(e);}
        if(selected!=null&&data.Devices.Count==selected.Count)return;
        try{ScanHid(data,selected,excluded,controllers);}catch(Exception e){Optional(e);}
    }
    private static void ScanControllers(PeripheralInventory data,ICollection<string> selected,ICollection<string> excluded,HashSet<string> controllers)
    {
        foreach(var pad in RawGameController.RawGameControllers){
            try{
                if(String.IsNullOrEmpty(pad.NonRoamableId))continue;
                string key=Key("game:"+pad.NonRoamableId);
                controllers.Add(String.Format("VID_{0:X4}&PID_{1:X4}",pad.HardwareVendorId,pad.HardwareProductId));
                if(!Wanted(key,selected,excluded))continue;
                string name=String.IsNullOrWhiteSpace(pad.DisplayName)?"游戏手柄":Name(pad.DisplayName);
                var item=new PeripheralDevice{Key=key,Name=name,Connected=true,Source="手柄 · 系统电量",
                    Reason="手柄未提供可换算的电量。请检查无线连接或厂商应用。"};
                try{
                    var report=pad.TryGetBatteryReport();
                    if(report!=null&&report.Status!=Windows.System.Power.BatteryStatus.NotPresent){
                        item.Battery=Capacity(report.RemainingCapacityInMilliwattHours,report.FullChargeCapacityInMilliwattHours);
                        item.Charging=report.Status==Windows.System.Power.BatteryStatus.Charging;
                    }
                }catch(Exception e){Optional(e);}
                foreach(var adapter in brands)if(TryBrand(item,pad.NonRoamableId,adapter))break;
                if(PeripheralGlyphs.ForName(name)!=PeripheralGlyph.Gamepad)item.Name=Name(name+" 手柄");
                data.Devices.Add(item);data.Available=true;
            }catch(Exception e){Optional(e);}
        }
    }

    [DllImport("cfgmgr32.dll")]private static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]private static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
    private static string DeviceText(uint node,string format,uint pid)
    {
        uint type,size=1024;var bytes=new byte[size];
        var property=new Native.PropertyKey(format,pid);
        if(Native.CM_Get_DevNode_PropertyW(node,ref property,out type,bytes,ref size,0)!=0||type!=18||size<4||size>bytes.Length)return null;
        return Encoding.Unicode.GetString(bytes,0,(int)size).TrimEnd('\0');
    }
    internal static string UsbKey(string path)
    {
        if(String.IsNullOrEmpty(path)||!path.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase)
            ||path.IndexOf("&MI_",StringComparison.OrdinalIgnoreCase)>=0)return null;
        return Key("usb:"+path.ToUpperInvariant());
    }
    private static void ScanHid(PeripheralInventory data,ICollection<string> selected,ICollection<string> excluded,HashSet<string> controllers)
    {
        uint count;
        if(Native.CM_Get_Device_ID_List_SizeW(out count,"HID",257)!=0||count==0||count>1048576)return;
        var list=new char[count];
        if(Native.CM_Get_Device_ID_ListW("HID",list,count,257)!=0)return;
        var grouped=new Dictionary<string,PeripheralDevice>();
        foreach(string id in new string(list).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries)){
            if(!id.StartsWith(@"HID\VID_",StringComparison.OrdinalIgnoreCase))continue;
            uint node,parent;
            uint status,problem;
            if(Native.CM_Locate_DevNodeW(out node,id,0)!=0||CM_Get_Parent(out parent,node,0)!=0||
                Native.CM_Get_DevNode_Status(out status,out problem,node,0)!=0||DeviceBattery.ConnectionFromStatus(status,problem)!=true)continue;
            var path=new StringBuilder(512);
            if(CM_Get_Device_IDW(parent,path,512,0)!=0)continue;
            string usb=path.ToString().ToUpperInvariant();
            if(!usb.StartsWith(@"USB\VID_")||usb.Length<21||controllers.Contains(usb.Substring(4,17)))continue;
            if(usb.Contains("&MI_")){
                uint physical;
                if(CM_Get_Parent(out physical,parent,0)!=0)continue;
                path.Clear();
                if(CM_Get_Device_IDW(physical,path,512,0)!=0||!path.ToString().StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase))continue;
                usb=path.ToString().ToUpperInvariant();parent=physical;
            }
            string key=UsbKey(usb);
            if(key==null||!Wanted(key,selected,excluded))continue;
            PeripheralDevice item;
            if(!grouped.TryGetValue(key,out item)){
                string label=DeviceText(parent,"540B947E-8B40-45BC-A8A2-6A0B894CBDA2",4);
                item=new PeripheralDevice{Key=key,Name=String.IsNullOrWhiteSpace(label)?"USB 外设":Name(label),Connected=true,
                    Source="USB / HID · 系统电量",Reason="USB 接口未报告电量。若设备支持蓝牙，可切换后再次搜索。"};
                grouped.Add(key,item);
            }
            if(item.Battery.HasValue)continue;
            uint type;
            uint source=node;
            item.Battery=DecodeBatteryValue(source);
            if(!item.Battery.HasValue){source=parent;item.Battery=DecodeBatteryValue(source);}
            if(item.Battery.HasValue){
                var flags=Property(source,3,out type);
                item.Charging=type==17&&flags!=null&&flags.Length==1&&flags[0]!=0;
            }else foreach(var adapter in brands)if(TryBrand(item,id,adapter))break;
        }
        foreach(var device in grouped.Values){
            if(!device.Battery.HasValue&&!System.Text.RegularExpressions.Regex.IsMatch(device.Name,"wireless|receiver|dongle|2[.]4g|接收器|无线",System.Text.RegularExpressions.RegexOptions.IgnoreCase))continue;
            data.Devices.Add(device);data.Available=true;
        }
    }
    internal static int? DecodeBatteryValue(uint node)
    {
        uint type;var bytes=Property(node,2,out type);
        return DecodeBattery(type,bytes)??SystemBattery(node);
    }
    internal static int? SystemBattery(uint node)
    {
        var key=new Native.PropertyKey("49CD1F76-5626-4B17-A4E8-18B4AA1A2213",10);
        var bytes=new byte[4];uint size=4,type;
        if(Native.CM_Get_DevNode_PropertyW(node,ref key,out type,bytes,ref size,0)!=0||size==0||size>4)return null;
        Array.Resize(ref bytes,(int)size);
        return DecodeBattery(type,bytes);
    }
}
