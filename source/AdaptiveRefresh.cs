using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class RefreshRateState
{
    public bool Have;
    public double LastValue,Rate;
    public long LastSeen,AnchorAt,Epoch;
}
internal sealed class RefreshRate
{
    internal readonly string Name;
    internal readonly double Unit;
    internal readonly int Minimum,Maximum,Initial,MaxGap,Window;
    internal readonly bool Percent;
    internal RefreshRateState State=new RefreshRateState();
    internal Action<double,long,long> Sampled;
    internal Action Paused;
    internal RefreshRate(string name,double unit,int minimum,int maximum,int initial,int gap,int window,bool percent)
    { Name=name;Unit=unit;Minimum=minimum;Maximum=maximum;Initial=initial;MaxGap=gap;Window=window;Percent=percent; }
    internal bool Observe(double value,long at,long epoch)
    {
        if(Double.IsNaN(value)||Double.IsInfinity(value)||value<0||(Percent&&value>100)||at<=0||epoch<0)return false;
        if(State.Have && at<=State.LastSeen)return false;
        if(Sampled!=null)Sampled(value,at,epoch);
        if(!State.Have || at-State.LastSeen>MaxGap || at-State.LastSeen<=0 || Math.Abs(epoch-State.Epoch)>(Percent?5:0) || value>State.LastValue+0.00000001)
        {
            State=new RefreshRateState { Have=true,LastValue=value,LastSeen=at,AnchorAt=at,Epoch=epoch };
            return true;
        }
        double drop=State.LastValue-value;
        if(drop>0.00000001)
        {
            double elapsed=Math.Max(1,Math.Min(Window,at-State.AnchorAt));
            double rate=drop/elapsed;
            State.Rate=State.Rate>0 ? .65*rate+.35*State.Rate : rate;
            State.AnchorAt=at;
        }
        State.LastValue=value;State.LastSeen=at;State.Epoch=epoch;
        return true;
    }
    internal void Pause() { State=new RefreshRateState(); if(Paused!=null)Paused(); }
    internal int Seconds
    {
        get
        {
            double target=Initial;
            if(State.Have)
            {
                double stable=Math.Max(0,State.LastSeen-State.AnchorAt);
                if(State.Rate>0)
                {
                    double rate=State.Rate;
                    if(stable>0)rate=Math.Min(rate,Unit/stable);
                    target=Unit/(2*rate);
                }
                else target=Math.Max(Initial,stable/2);
            }
            int cap=Maximum;
            if(Percent && State.Have && State.LastValue>0)
            {
                if(Name=="鼠标电量" && State.LastValue<=20)cap=Math.Min(cap,State.LastValue<=5?300:900);
                if(Name=="5小时额度" && State.LastValue<=20)cap=Math.Min(cap,State.LastValue<=5?15:60);
                if(Name=="1周额度" && State.LastValue<=20)cap=Math.Min(cap,State.LastValue<=5?30:120);
            }
            if(Double.IsNaN(target)||Double.IsInfinity(target))target=cap;
            return (int)Math.Ceiling(Math.Max(Minimum,Math.Min(cap,target)));
        }
    }
    internal string Description
    {
        get
        {
            string interval=AdaptiveRefresh.Duration(Seconds);
            if(!State.Have || State.Rate<=0)return Name+"："+interval+"（连续有效消耗样本不足，稳定时逐步延长）";
            string unit=Percent?"1%":"0.01元/美元";
            return Name+"："+interval+"（估算下降"+unit+"约"+AdaptiveRefresh.Duration(Math.Max(Unit/State.Rate,State.LastSeen-State.AnchorAt))+"，低电量/额度及上下限保护生效）";
        }
    }
}
internal sealed class AdaptiveRefresh
{
    internal readonly RefreshRate Battery=new RefreshRate("鼠标电量",1,120,7200,900,14400,86400,true);
    internal readonly RefreshRate Five=new RefreshRate("5小时额度",1,15,300,30,900,3600,true);
    internal readonly RefreshRate Week=new RefreshRate("1周额度",1,30,900,120,1800,21600,true);
    internal readonly RefreshRate DeepSeek=new RefreshRate("DeepSeek余额",.01,15,90,30,300,3600,false);
    private readonly string file;
    internal readonly DailyRefreshPolicy Daily;
    internal AdaptiveRefresh():this(PortablePreview.DataFile("refresh-rates.json"),!PortablePreview.Active) { }
    internal AdaptiveRefresh(string path,bool seedHistory)
    {
        file=path;
        bool loaded=false;
        try
        {
            var states=new JavaScriptSerializer().Deserialize<Dictionary<string,RefreshRateState>>(File.ReadAllText(file,Encoding.UTF8));
            loaded=states!=null;
            foreach(RefreshRate rate in Rates)
            {
                RefreshRateState state;
                if(states!=null&&states.TryGetValue(rate.Name,out state)&&state!=null&&state.Have&&state.LastSeen>0&&state.AnchorAt>0&&state.AnchorAt<=state.LastSeen&&state.LastSeen<=UsageHistory.Now()+5&&UsageHistory.Now()-state.LastSeen<=rate.MaxGap&&state.Epoch>=0&&!Double.IsNaN(state.LastValue)&&!Double.IsInfinity(state.LastValue)&&state.LastValue>=0&&(!rate.Percent||state.LastValue<=100)&&!Double.IsNaN(state.Rate)&&!Double.IsInfinity(state.Rate)&&state.Rate>=0)rate.State=state;
            }
        }
        catch { }
        if(!loaded&&seedHistory)
        {
            long cutoff=UsageHistory.Now()-21600;
            foreach(UsagePoint p in new UsageHistory(PortablePreview.DataFile("usage-history.json"),false).Points)
                if(p.Time>=cutoff)
                {
                    if(p.Five.HasValue)Five.Observe(p.Five.Value,p.Time,p.FiveReset);
                    if(p.Week.HasValue)Week.Observe(p.Week.Value,p.Time,p.WeekReset);
                }
        }
        Daily=new DailyRefreshPolicy(seedHistory?Path.Combine(Path.GetDirectoryName(path),"daily-refresh.json"):path+".daily.json",Rates);
    }
    private RefreshRate[] Rates { get { return new RefreshRate[]{Battery,Five,Week,DeepSeek}; } }
    internal void ObserveUsage(UsageSnapshot usage)
    {
        if(usage.FiveHour!=null)Five.Observe(usage.FiveHour.RemainingPercent,usage.QueriedAt,usage.FiveHour.ResetsAt??0);
        if(usage.Weekly!=null)Week.Observe(usage.Weekly.RemainingPercent,usage.QueriedAt,usage.Weekly.ResetsAt??0);
    }
    internal int UsageSeconds(UsageSnapshot usage,long now,bool five=true,bool week=true)
    {
        int wait=five && week ? Math.Min(Daily.Seconds(Five),Daily.Seconds(Week)) : Daily.Seconds(five?Five:Week);
        if(usage!=null)
            foreach(UsageWindow window in new UsageWindow[]{five?usage.FiveHour:null,week?usage.Weekly:null})
                if(window!=null&&window.ResetsAt.HasValue&&window.ResetsAt.Value>=now&&window.ResetsAt.Value-now<wait)
                    wait=Math.Max(5,(int)(window.ResetsAt.Value-now)+1);
        return wait;
    }
    internal void PauseAll() { foreach(RefreshRate rate in Rates)rate.Pause(); }
    private string lastSaved;
    private DateTime lastWrite;
    internal void Save()
    {
        Daily.Save();
        try
        {
            var states=new Dictionary<string,RefreshRateState>();
            foreach(RefreshRate rate in Rates)states[rate.Name]=rate.State;
            string temporary=file+".tmp";
            string data=new JavaScriptSerializer().Serialize(states);
            if(lastSaved==data&&File.Exists(file)&&File.GetLastWriteTimeUtc(file)==lastWrite)return;
            File.WriteAllText(temporary,data,Encoding.UTF8);
            if(File.Exists(file))File.Replace(temporary,file,null);else File.Move(temporary,file);
            lastWrite=File.GetLastWriteTimeUtc(file);lastSaved=data;
        }
        catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
    internal static string Duration(double seconds)
    {
        if(seconds<60)return Math.Round(seconds).ToString("0",CultureInfo.InvariantCulture)+"秒";
        if(seconds<3600)return (seconds/60).ToString("0.#",CultureInfo.InvariantCulture)+"分钟";
        return (seconds/3600).ToString("0.#",CultureInfo.InvariantCulture)+"小时";
    }
    private static string Next(DateTime next)
    { return next==DateTime.MaxValue?"暂停":next==DateTime.MinValue?"等待首次检查":next.ToLocalTime().ToString("HH:mm:ss"); }
    internal string Report(DateTime battery,DateTime usage,DateTime deepSeek)
    {
        return DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")+"\r\n"+Daily.Report()+
            "\r\n隐藏项目暂停查询。Codex 按已显示周期安排查询，双周期共用一次读取。"+
            "\r\n实际下一次：鼠标 "+Next(battery)+"；Codex "+Next(usage)+"；DeepSeek "+Next(deepSeek)+
            "\r\n鼠标断开时电量30分钟检查，重连约10秒内触发立即读取；连接状态仍每10秒。"+
            "\r\nGPT关闭时额度暂停；DeepSeek关闭时本地余额5分钟检查，重新打开立即同步。";
    }
}
