using System;
using System.Collections.Generic;
using System.Diagnostics;

// Host-thread bindings. Readers retain their own timing and thread affinity.
// One registration is one independently refreshable source, not one icon.
internal sealed class SourceModule
{
    internal readonly RefreshTargets Target;
    internal readonly bool Network;
    internal readonly Func<bool> Selected,Busy,ManualAllowed;
    internal readonly Action<DateTime,bool> Run;
    internal readonly Action Invalidate,CatchUp;
    internal readonly Action<bool> OnNetwork;
    internal DateTime Retry;
    internal SourceModule(RefreshTargets target,bool network,Func<bool> selected,Func<bool> busy,
        Func<bool> manualAllowed,Action<DateTime,bool> run,Action invalidate,Action catchUp,Action<bool> onNetwork=null)
    {
        Target=target;Network=network;Selected=selected;Busy=busy;ManualAllowed=manualAllowed;
        Run=run;Invalidate=invalidate;CatchUp=catchUp;OnNetwork=onNetwork;
    }
}

internal sealed class ModuleRegistry
{
    private readonly List<SourceModule> sources=new List<SourceModule>();
    private readonly RefreshRecovery recovery;
    internal ModuleRegistry(RefreshRecovery recovery){this.recovery=recovery;}
    internal void Add(SourceModule entry)
    {
        int bit=(int)entry.Target;
        if(bit<=0||(bit&(bit-1))!=0||Find(entry.Target)!=null)throw new ArgumentException("Duplicate or composite source ID");
        sources.Add(entry);
    }
    internal void Add(IScheduledDataSource entry)
    {
        Add(new SourceModule(entry.Target,entry.NeedsNetwork,()=>entry.Enabled,()=>entry.IsBusy,
            ()=>true,entry.Refresh,entry.Invalidate,entry.CatchUp,entry.NetworkChanged));
    }
    private SourceModule Find(RefreshTargets target)
    {
        foreach(var item in sources)if(item.Target==target)return item;
        return null;
    }
    internal RefreshTargets Targets(bool networkOnly)
    {
        var active=RefreshTargets.None;
        foreach(var s in sources)if((!networkOnly||s.Network)&&s.Selected())active|=s.Target;
        return active;
    }
    private bool Ready(SourceModule s,DateTime now,bool offline)
    {return s!=null&&s.Selected()&&!(s.Network&&offline)&&!s.Busy()&&!recovery.Waiting(s.Target,now);}
    internal bool CanRefresh(RefreshTargets target,DateTime now,bool offline)
    {
        var s=Find(target);
        return Ready(s,now,offline)&&s.ManualAllowed();
    }
    internal bool Refresh(RefreshTargets target,DateTime now,bool manual,bool offline)
    {
        bool ran=false;
        foreach(var s in sources)
        {
            if(target!=RefreshTargets.None&&s.Target!=target)continue;
            if(!Ready(s,now,offline)||(!manual&&s.Retry>now&&s.Retry-now<=TimeSpan.FromSeconds(60)))continue;
            try {s.Run(now,manual);s.Retry=DateTime.MinValue;ran=true;}
            catch(Exception error)
            {
                // Isolate synchronous provider faults. Never log payloads, tokens or device paths.
                if(error is OutOfMemoryException||error is AccessViolationException)throw;
                Trace.TraceError("Source {0}: {1}",s.Target,error.GetType().Name);
                s.Retry=now.AddSeconds(60);
            }
        }
        return ran;
    }
    internal void Reset(RefreshTargets targets,bool catchUp)
    {
        foreach(var s in sources)if((targets&s.Target)!=0)
        {
            s.Retry=DateTime.MinValue;
            if(catchUp)s.CatchUp();else s.Invalidate();
        }
    }
    internal void NetworkChanged(bool available)
    {
        foreach(var s in sources)if(s.Network&&s.Selected()&&s.OnNetwork!=null)s.OnNetwork(available);
    }
}

// Each module publishes accepted observations to optional sinks. UI-only repaints
// never pass through this path, and therefore never create additional samples.
internal sealed class SourceOutput<T>
{
    private readonly Action<T> history,notice,display;
    internal SourceOutput(Action<T> history,Action<T> notice,Action<T> display)
    {this.history=history;this.notice=notice;this.display=display;}
    internal void Publish(T value)
    {
        if(history!=null)history(value);
        if(notice!=null)notice(value);
        if(display!=null)display(value);
    }
}

internal sealed partial class BatteryWidget
{
    private ModuleRegistry modules;
    private SourceOutput<UsageSnapshot> quotaOutput;
    private SourceOutput<DeepSeekBalance> balanceOutput;
    private SourceOutput<DisplayItem> batteryOutput;
    private void RegisterModules()
    {
        modules=new ModuleRegistry(recovery);
        modules.Add(new SourceModule(RefreshTargets.Peripherals,false,
            ()=>widgetVisible&&displayItems.VisibleDeviceKeys.Length!=0,()=>peripheralBusy,()=>true,
            (now,manual)=>{if(manual)RefreshPeripheral();else PollPeripherals(now);},
            ()=>{peripheralGeneration++;},()=>nextPeripheral=DateTime.MinValue));
        batteryOutput=new SourceOutput<DisplayItem>(RecordDeviceSample,
            item=>{if(alerts!=null&&(item!=DisplayItem.Battery||!batteryNeedsRefresh))ObserveBatteryAlert(item);},null);
        if(PortablePreview.Active){
            modules.Add(new SourceModule(RefreshTargets.Usage,true,()=>PortableQuota.Live&&WatchQuota,()=>usageBusy,()=>true,
                (now,manual)=>{if(manual||now>=nextUsageRefresh)ReadPortableQuota();},
                ()=>{if(PortableQuota.Live)ResetPortableQuota();},()=>nextUsageRefresh=DateTime.MinValue));
            return;
        }
        modules.Add(sportsSource);
        if(footballSportsSource!=null)modules.Add(footballSportsSource);
        modules.Add(new SourceModule(RefreshTargets.DeepSeek,false,()=>WatchBalance,()=>deepSeekBusy,()=>deepSeekOpen,
            (now,manual)=>{if(manual||now>=nextDeepSeekRefresh)RefreshDeepSeek();},
            ()=>{deepSeekEpoch++;if(deepSeek!=null)deepSeek.Waiting=true;adaptive.DeepSeek.Pause();},
            ()=>nextDeepSeekRefresh=DateTime.MinValue));
        modules.Add(new SourceModule(RefreshTargets.Battery,false,()=>WatchMouse,()=>false,()=>!IsOffline(),
            (now,manual)=>{if(manual||now>=nextBatteryRefresh)RefreshBattery();else if(now>=nextConnectionRefresh)RefreshConnection();},
            ()=>{batteryNeedsRefresh=true;adaptive.Battery.Pause();},
            ()=>nextBatteryRefresh=nextConnectionRefresh=DateTime.MinValue));
        modules.Add(new SourceModule(RefreshTargets.Usage,true,()=>WatchQuota,()=>usageBusy,()=>gptOpen,
            (now,manual)=>{if(manual||gptOpen&&now>=nextUsageRefresh)RefreshUsage();},
            ()=>{usageEpoch++;if(quotaRead!=null)quotaRead.Cancel();usageCached=usage!=null;usageError=null;
                usageFailures=0;adaptive.Five.Pause();adaptive.Week.Pause();},
            ()=>nextUsageRefresh=DateTime.MinValue));

        quotaOutput=new SourceOutput<UsageSnapshot>(value=>{
            CodexUsageReader.SaveCache(value);adaptive.ObserveUsage(value);
            history.Record(value,ActiveQuotaSeconds(value));ReleaseHistoryLayer();
        },ObserveQuotaAlerts,value=>ApplyAppearance());
        balanceOutput=new SourceOutput<DeepSeekBalance>(value=>{
            deepSeekHistory.Record(value);trends.Observe(deepSeekHistory);
            adaptive.DeepSeek.Observe((double)value.Balance.Value,value.ObservedAt/1000,value.Currency=="CNY"?1:2);
        },null,value=>ApplyAppearance());
    }
    private void RecordDeviceSample(DisplayItem item)
    {
        if(item==DisplayItem.Battery)
        {
            batteryLife.Observe(BatteryLifeStore.MouseKey,batteryNeedsRefresh?null:reading.Level,reading.Charging,
                mouseSampleInterval);
            return;
        }
        string key=displayItems.DeviceKey(item);
        var sample=peripherals[key];
        batteryLife.Observe(key,sample.Live?sample.Battery:null,sample.Charging,
            sample.Headset&&sample.BatteryNode!=null?5:15);
    }
    private int mouseSampleInterval;
    private void RefreshModules(DateTime now,bool manual)
    {
        if(!PortablePreview.Active&&(WatchQuota||WatchBalance)&&(manual||now>=nextDesktopCheck))RefreshDesktopState();
        modules.Refresh(RefreshTargets.None,now,manual,networkUnavailable);
    }
}

