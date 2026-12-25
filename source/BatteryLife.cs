using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

internal sealed class DischargeInterval
{
    public int Drop { get; set; }
    public long Seconds { get; set; }
}

// Only complete drop-to-drop intervals are timed. The first observed level
// can already be partway through a reporting step.
internal sealed class DeviceDischarge
{
    public int? Level { get; set; }
    public long ActiveSeconds { get; set; }
    public bool Anchored { get; set; }
    public long LastRead { get; set; }
    public List<DischargeInterval> Samples { get; set; }
    public List<int> Steps { get; set; }
    private long connectedAt;
    private int allowedGap;

    public DeviceDischarge()
    {
        Samples = new List<DischargeInterval>();
        Steps = new List<int>();
    }
    internal void Pause() { connectedAt = 0; allowedGap = 0; }

    internal bool Valid(long now)
    {
        if (!Level.HasValue || Level < 0 || Level > 100 || ActiveSeconds < 0 || ActiveSeconds > 31536000 ||
            LastRead <= 0 || LastRead > now + 60 || Samples == null || Samples.Count > 32) return false;
        return Steps!=null && Steps.Count<=8 && Steps.TrueForAll(n=>n>0 && n<=100) &&
            Samples.TrueForAll(s=>s!=null && s.Drop>0 && s.Drop<=100 && s.Seconds>0 && s.Seconds<=31536000);
    }

    internal bool Observe(int level,bool charging,long now,int interval)
    {
        bool continuous = connectedAt > 0 && now >= connectedAt && now-connectedAt <= allowedGap;
        bool changed = Level != level;
        // Charging changes also reveal the reporting step, but cannot inform runtime.
        if (changed && Level.HasValue && now > LastRead && now-LastRead <= allowedGap)
        {
            Steps.Add(Math.Abs(Level.Value-level));
            if(Steps.Count>8)Steps.RemoveAt(0);
        }
        if (charging || level > Level || (!continuous && changed) || now < LastRead)
        {
            ActiveSeconds = 0;
            Anchored = false;
        }
        else if (continuous)
        {
            if (Anchored) ActiveSeconds += now-connectedAt;
            if (changed)
            {
                if (Anchored && ActiveSeconds>0 && ActiveSeconds<=31536000)
                {
                    Samples.Add(new DischargeInterval { Drop=Level.Value-level, Seconds=ActiveSeconds });
                    if (Samples.Count>32) Samples.RemoveAt(0);
                }
                ActiveSeconds = 0;
                Anchored = true;
            }
        }
        Level = level;
        LastRead = now;
        connectedAt = charging ? 0 : now;
        allowedGap = interval + Math.Max(10,interval/5);
        return changed;
    }

    internal string Step()
    {
        if (Steps.Count < 2) return "";
        int common=Steps[0];
        if(!Steps.TrueForAll(n=>n==common))return "近期电量变化幅度不固定";
        return "近期每次变化约 "+common+" 个百分点";
    }

    internal string Estimate(bool days)
    {
        if (Level == 0) return "电量读数为 0%";
        long seconds=0;
        int points=0;
        foreach(var sample in Samples)
        {
            seconds+=sample.Seconds;
            points+=sample.Drop;
        }
        if(Samples.Count<2 || seconds<(days?3600:600)) return "预计续航  ·  正在积累掉电记录";
        double rate=points*3600.0/seconds;
        double hours=Level.Value/rate;
        string duration=days && hours>=24 ? (hours/24).ToString("0.#",CultureInfo.InvariantCulture)+" 天" :
            hours<1 ? Math.Max(1,(int)Math.Round(hours*60))+" 分钟" : hours.ToString("0.#",CultureInfo.InvariantCulture)+" 小时";
        double spent=days?rate*24:rate;
        string amount=spent<.01?"<0.01":spent.ToString("0.##",CultureInfo.InvariantCulture);
        return "预计续航  约 "+duration+"\r\n平均耗电  "+amount+"% / "+(days?"天":"小时");
    }
}

internal sealed class BatteryLifeStore
{
    internal const string FileName="battery-life.json";
    internal static readonly string MouseKey=WindowsPeripherals.Key("mouse:"+InstallationDefaults.MouseAddress);
    private readonly string file;
    private readonly Dictionary<string,DeviceDischarge> records=new Dictionary<string,DeviceDischarge>();
    private long savedAt;
    private bool dirty;

    internal BatteryLifeStore(string file)
    {
        this.file=file;
        if(!File.Exists(file))return;
        try
        {
            var saved=new JavaScriptSerializer().Deserialize<Dictionary<string,DeviceDischarge>>(File.ReadAllText(file));
            long now=UsageHistory.Now();
            if(saved!=null)foreach(var pair in saved)
                if(WindowsPeripherals.ValidKey(pair.Key)&&pair.Value!=null&&pair.Value.Valid(now))records[pair.Key]=pair.Value;
        }
        catch(IOException) {}
        catch(UnauthorizedAccessException) {}
        catch(ArgumentException) {}
        catch(InvalidOperationException) {}
        catch(FormatException) {}
        catch(OverflowException) {}
    }

    internal DeviceDischarge Get(string key)
    {
        DeviceDischarge record;
        records.TryGetValue(key,out record);
        return record;
    }
    internal void Observe(string key,int? level,bool charging,int interval)
    {
        var record=Get(key);
        if(!level.HasValue || level<0 || level>100)
        {
            if(record!=null)record.Pause();
            return;
        }
        if(record==null)records[key]=record=new DeviceDischarge();
        long now=UsageHistory.Now();
        bool changed=record.Observe(level.Value,charging,now,interval);
        dirty=true;
        if(changed || now-savedAt>=900)Save();
    }
    internal void Pause()
    {
        foreach(var record in records.Values)record.Pause();
    }
    internal void Retain(DisplayItems profile)
    {
        var keys=new HashSet<string>{MouseKey};
        foreach(var item in profile.Devices)keys.Add(profile.DeviceKey(item));
        foreach(var key in new List<string>(records.Keys))
            if(!keys.Contains(key)){records.Remove(key);dirty=true;}
        Save();
    }
    internal void Save()
    {
        if(!dirty)return;
        try
        {
            string temp=file+".tmp";
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(records));
            if(File.Exists(file))File.Replace(temp,file,null);
            else File.Move(temp,file);
            savedAt=UsageHistory.Now();
            dirty=false;
        }
        catch(IOException) {}
        catch(UnauthorizedAccessException) {}
    }
}
