using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

// Only hashed device keys are persisted. A timed-out notice is still actionable,
// whereas an explicit dismissal suppresses both the badge and future automatic reads.
internal sealed class DiscoveryInbox
{
    private readonly string file;
    private readonly HashSet<string> dismissed=new HashSet<string>();
    private readonly HashSet<string> notified=new HashSet<string>();
    internal readonly List<PeripheralDevice> Pending=new List<PeripheralDevice>();
    internal bool SaveFailed,Full;
    internal bool NeedsTip { get {return Pending.Exists(d=>!notified.Contains(d.Key)&&!dismissed.Contains(d.Key));} }
    internal DiscoveryInbox(string path)
    {
        file=path;
        try
        {
            if(!File.Exists(file)||new FileInfo(file).Length>1048576)return;
            foreach(string line in File.ReadAllLines(file))
            {
                if(line.Length!=65)continue;
                string key=line.Substring(1);
                if(!WindowsPeripherals.ValidKey(key))continue;
                if(line[0]=='-')dismissed.Add(key);
                if(line[0]=='?')notified.Add(key);
            }
        }
        catch(IOException) {SaveFailed=true;}
        catch(UnauthorizedAccessException) {SaveFailed=true;}
    }

    private void Save()
    {
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            try
            {
                using(var output=new StreamWriter(temp))
                {
                    foreach(string key in dismissed)output.WriteLine("-"+key);
                    foreach(string key in notified)output.WriteLine("?"+key);
                }
                if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
                SaveFailed=false;
            }
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        catch(IOException){SaveFailed=true;}
        catch(UnauthorizedAccessException){SaveFailed=true;}
    }

    internal HashSet<string> Excluded(DisplayItems profile,bool manual)
    {
        var skip=manual?new HashSet<string>():new HashSet<string>(dismissed);
        if(!manual||profile.Shows(DisplayItem.Battery))skip.Add(DisplayItems.BuiltInMouseKey);
        foreach(var item in profile.Devices)
            if(!manual||profile.Shows(item))skip.Add(profile.DeviceKey(item));
        return skip;
    }
    internal bool Receive(PeripheralInventory data,DisplayItems profile,bool manual)
    {
        if(data==null||!data.Available)return false;
        var skip=Excluded(profile,manual);
        bool waiting=false;
        Full=false;
        Pending.Clear();
        foreach(var d in data.Devices)
        {
            if(d.Connected!=true||!WindowsPeripherals.ValidKey(d.Key)||!skip.Add(d.Key))continue;
            if(!d.Battery.HasValue){waiting=true;continue;}
            if(d.Battery<0||d.Battery>100)continue;
            if(profile.Devices.Length>=DisplayItems.MaxDevices&&d.Key!=DisplayItems.BuiltInMouseKey&&
                !Array.Exists(profile.Devices,i=>profile.DeviceKey(i)==d.Key)){Full=true;continue;}
            Pending.Add(d);
        }
        return waiting;
    }
    internal void Seen()
    {
        bool dirty=false;
        foreach(var d in Pending)if(!dismissed.Contains(d.Key))dirty|=notified.Add(d.Key);
        if(dirty)Save();
    }
    internal void Dismiss(string key)
    {
        if(!WindowsPeripherals.ValidKey(key))return;
        Pending.RemoveAll(d=>d.Key==key);
        if((notified.Remove(key)|dismissed.Add(key))||SaveFailed)Save();
    }
}

internal sealed partial class BatteryWidget
{
    private DiscoveryInbox discovery;
    internal Func<ICollection<string>,PeripheralInventory> DiscoverDevices=WindowsPeripherals.Discover;
    private DeviceWatcher discoveryWatcher;
    private DateTime nextDiscovery=DateTime.MaxValue,noticeUntil;
    private int connectionNotice;
    private bool retryDiscovery,manualQueued;
    private DiscoveryTip discoveryTip;
    internal bool DiscoveryBusy {get;private set;}
    internal string DiscoveryMessage {get;private set;}
    internal PeripheralInventory ManualResults {get;private set;}
    internal int PendingDevices {get{return discovery==null?0:discovery.Pending.Count;}}
    internal PeripheralDevice SuggestedDevice {get{return PendingDevices==0?null:discovery.Pending[0];}}
    private void EnsureInbox()
    {
        if(discovery==null)discovery=new DiscoveryInbox(PortablePreview.DataFile("device-notices.txt"));
    }

    private void StartDiscovery()
    {
        EnsureInbox();
        ScheduleDiscovery();
        try {SubscribeBluetooth();}
        catch(InvalidOperationException){}
        catch(UnauthorizedAccessException){}
        catch(System.Runtime.InteropServices.COMException){}
        catch(TypeLoadException){}
        catch(PlatformNotSupportedException){}
    }

    // Filter at the OS level. Audio property updates and unrelated USB changes
    // must not trigger scans. DeviceWatcher callbacks never touch controls.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void SubscribeBluetooth()
    {
        string selector="(("+BluetoothDevice.GetDeviceSelectorFromPairingState(true)+") OR ("+
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)+")) AND System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True";
        discoveryWatcher=DeviceInformation.CreateWatcher(selector,new[]{"System.Devices.Aep.IsConnected"},DeviceInformationKind.AssociationEndpoint);
        discoveryWatcher.Added+=DeviceJoined;
        discoveryWatcher.Removed+=DeviceLeft;
        discoveryWatcher.Updated+=DeviceUpdated;
        discoveryWatcher.Start();
    }
    private void DeviceJoined(DeviceWatcher sender,DeviceInformation info){Interlocked.Exchange(ref connectionNotice,1);}
    private void DeviceLeft(DeviceWatcher sender,DeviceInformationUpdate info){Interlocked.Exchange(ref connectionNotice,1);}
    private void DeviceUpdated(DeviceWatcher sender,DeviceInformationUpdate info){}
    private void StopDiscovery()
    {
        CloseDiscoveryTip();
        if(discoveryWatcher==null)return;
        try
        {
            discoveryWatcher.Added-=DeviceJoined;
            discoveryWatcher.Removed-=DeviceLeft;
            discoveryWatcher.Updated-=DeviceUpdated;
            var status=discoveryWatcher.Status;
            if(status==DeviceWatcherStatus.Started||status==DeviceWatcherStatus.EnumerationCompleted)discoveryWatcher.Stop();
        }
        catch(InvalidOperationException){}
        catch(System.Runtime.InteropServices.COMException){}
        discoveryWatcher=null;
    }

    private void ScheduleDiscovery()
    {
        if(!pollingEnabled||PortablePreview.Active)return;
        nextDiscovery=DateTime.UtcNow.AddSeconds(1);
        retryDiscovery=true;
    }
    private void DiscoveryTick(DateTime now)
    {
        if(Interlocked.Exchange(ref connectionNotice,0)!=0)
        {
            ScheduleDiscovery();
            if(displayItems.VisibleDeviceKeys.Length>0)
                nextPeripheral=Visible&&!fullscreenHidden&&nextDiscovery!=DateTime.MaxValue?nextDiscovery:DateTime.MinValue;
        }
        if(!widgetVisible||!Visible||fullscreenHidden||suspended)return;
        if(!DiscoveryBusy&&now>=nextDiscovery)SearchDevices(false);
        if(discoveryTip!=null)
        {
            if(dragging||StripSorting||StripMenuOpen||settingsOpen||menu.Visible||CalendarOpen||dockExpanded!=tipExpanded)
                CloseDiscoveryTip();
            else if(discoveryTip.Bounds.Contains(Cursor.Position))noticeUntil=now.AddSeconds(8);
            else if(now>=noticeUntil)CloseDiscoveryTip();
        }
        if(discovery==null||!discovery.NeedsTip||discoveryTip!=null||DiscoveryBusy||StripMenuOpen||StripSorting||
            dragging||dragCandidate||closePromptOpen||refreshPromptOpen||settingsOpen||dataStatusOpen||menu.Visible||
            trayMenu.Visible||CalendarOpen||FullscreenVisibility.ForegroundCoversWidget(Handle))return;
        ShowDiscoveryTip();
    }

    internal void SearchDevices(bool manual)
    {
        if(Disposing||IsDisposed||suspended)return;
        EnsureInbox();
        if(DiscoveryBusy){manualQueued|=manual;return;}
        if(manual){CloseDiscoveryTip();ManualResults=null;}
        nextDiscovery=DateTime.MaxValue;
        DiscoveryBusy=true;
        DiscoveryMessage=null;
        var skip=discovery.Excluded(displayItems,manual);
        // A connection notification often schedules both scans for the same tick.
        bool share=!manual&&!peripheralBusy&&displayItems.VisibleDeviceKeys.Length>0&&DateTime.UtcNow>=nextPeripheral
            &&DiscoverDevices==WindowsPeripherals.Discover&&scanPeripherals==WindowsPeripherals.Scan;
        int generation=peripheralGeneration;
        if(share)
        {
            foreach(string key in displayItems.VisibleDeviceKeys)skip.Remove(key);
            peripheralBusy=true;
            nextPeripheral=DateTime.UtcNow.AddSeconds(15);
            nextHeadset=DateTime.UtcNow.AddSeconds(5);
        }
        RefreshDiscoveryView();
        ThreadPool.QueueUserWorkItem(delegate
        {
            PeripheralInventory result;
            try {result=manual&&DiscoverDevices==WindowsPeripherals.Discover
                ? WindowsPeripherals.Search(null) : DiscoverDevices(skip);}
            catch(Exception){result=new PeripheralInventory();}
            try
            {
                if(!IsDisposed&&IsHandleCreated)BeginInvoke((MethodInvoker)delegate{
                    if(!IsDisposed&&!Disposing)
                    {
                        if(share)
                        {
                            if(result.Available)CompletePeripheral(generation,result);
                            else {peripheralBusy=false;nextPeripheral=DateTime.MinValue;}
                        }
                        FinishDiscovery(result,manual);
                    }
                });
            }
            catch(InvalidOperationException){}
        });
    }
    private void FinishDiscovery(PeripheralInventory data,bool manual)
    {
        DiscoveryBusy=false;
        if(!widgetVisible||suspended){manualQueued=false;ScheduleDiscovery();RefreshDiscoveryView();return;}
        if(manualQueued){manualQueued=false;SearchDevices(true);return;}
        bool wait=discovery.Receive(data,displayItems,manual);
        if(!manual&&retryDiscovery&&(wait||!data.Available)&&nextDiscovery==DateTime.MaxValue)
        {retryDiscovery=false;nextDiscovery=DateTime.UtcNow.AddSeconds(5);}
        if(manual)
        {
            ManualResults=data.Available?data:null;
            if(!data.Available)DiscoveryMessage="检测失败，请重试";
            else if(PendingDevices==0)DiscoveryMessage=discovery.Full?"设备已满，请在设置中管理":"未发现新设备";
        }
        if(discoveryTip!=null)
        {
            if(SuggestedDevice==null||discoveryTip.Device.Key!=SuggestedDevice.Key)CloseDiscoveryTip();
            else {discoveryTip.UpdateDevice(SuggestedDevice,PendingDevices);MarkDiscoverySeen();}
        }
        RefreshDiscoveryView();
    }

    private void DiscoveryProfileChanged(DisplayItems previous)
    {
        EnsureInbox();
        foreach(var slot in previous.Devices)
            if(!Array.Exists(displayItems.Devices,item=>displayItems.DeviceKey(item)==previous.DeviceKey(slot)))
                discovery.Dismiss(previous.DeviceKey(slot));
        foreach(string key in displayItems.VisibleDeviceKeys)discovery.Dismiss(key);
        if(displayItems.Shows(DisplayItem.Battery))discovery.Dismiss(DisplayItems.BuiltInMouseKey);
        if(discoveryTip!=null&&discoveryTip.Device!=SuggestedDevice)CloseDiscoveryTip();
    }

    internal void RespondToDevice(PeripheralDevice device,bool add)
    {
        if(device==null||SuggestedDevice!=device)return;
        DiscoveryMessage=null;
        if(add)
        {
            var profile=displayItems.PinPeripheral(device);
            if(profile==displayItems||!ApplyStripProfile(profile))
            {
                DiscoveryMessage=profile==displayItems?"设备已满，请在设置中管理":"保存失败，请重试";
                RefreshDiscoveryView();return;
            }
            RefreshPeripheral();
        }
        discovery.Dismiss(device.Key);
        CloseDiscoveryTip();
        RefreshDiscoveryView();
        if(PendingDevices>0&&!StripMenuOpen&&Visible&&!fullscreenHidden)ShowDiscoveryTip();
    }
    private void RefreshDiscoveryView()
    {
        if(discovery!=null&&discovery.SaveFailed)DiscoveryMessage="提醒记录保存失败";
        if(StripMenuOpen)stripItemsPopup.DiscoveryChanged();
        if(IsHandleCreated&&widgetVisible&&!IsDisposed)RenderWidget();
    }
    internal void MarkDiscoverySeen(){if(discovery!=null)discovery.Seen();}
    private bool tipExpanded;
    private void ShowDiscoveryTip()
    {
        var tip=new DiscoveryTip(this,scale,dark,SuggestedDevice,PendingDevices);
        tipExpanded=dockExpanded;
        discoveryTip=tip;
        tip.FormClosed+=delegate{if(discoveryTip==tip)discoveryTip=null;};
        tip.Place(Bounds,Screen.FromControl(this).WorkingArea);
        tip.Show(this);
        noticeUntil=DateTime.UtcNow.AddSeconds(8);
        MarkDiscoverySeen();
    }
    private void CloseDiscoveryTip()
    {
        var tip=discoveryTip;
        discoveryTip=null;
        if(tip!=null&&!tip.IsDisposed)tip.Close();
    }
}
