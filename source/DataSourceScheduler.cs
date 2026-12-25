using System;
using System.Collections.Generic;
using System.Threading;

// The readers run synchronously on a worker. A single refresh can issue several
// HTTP requests. Keep the same cancellation signal across those requests without
// sharing it with another league or a user-initiated roster update.
internal static class SourceReadContext
{
    [ThreadStatic] private static CancellationToken current;
    internal static T Run<T>(CancellationToken token,Func<T> read)
    {
        var previous=current;
        current=token;
        try {return token.IsCancellationRequested?default(T):read();}
        finally {current=previous;}
    }
    internal static bool Stopped {get{return current.IsCancellationRequested;}}
    internal static IDisposable Watch(System.Net.HttpWebRequest request)
    {
        current.ThrowIfCancellationRequested();
        return current.Register(request.Abort);
    }
}

internal interface IDataSource<T> where T : class
{
    SourceRead<T> Read(DateTimeOffset now);
    T Retain(T previous, string error, bool pending);
}

internal sealed class SourceRead<T> where T : class
{
    internal readonly T Snapshot;
    internal readonly string Error;
    internal readonly int RefreshAfterSeconds;

    internal SourceRead(T snapshot, string error, int refreshAfterSeconds)
    {
        Snapshot = snapshot;
        Error = error;
        RefreshAfterSeconds = refreshAfterSeconds;
    }
}

// The host calls the scheduler on its UI thread. Only Read runs on a worker.
internal sealed class DataSourceScheduler
{
    private readonly List<IScheduledDataSource> sources = new List<IScheduledDataSource>();
    private readonly RefreshRecovery recovery;
    private readonly Action<Action> post;
    private readonly Action changed;

    internal DataSourceScheduler(RefreshRecovery recovery, Action<Action> post, Action changed)
    {
        this.recovery = recovery;
        this.post = post;
        this.changed = changed;
    }

    internal ScheduledDataSource<T> Register<T>(RefreshTargets target, bool needsNetwork,
        IDataSource<T> source, Action<T, string, DateTime> observe = null,T initial = null) where T : class
    {
        int bit = (int)target;
        if (bit <= 0 || (bit & (bit - 1)) != 0 || sources.Exists(item=>item.Target==target))
            throw new ArgumentException("A scheduled data source needs a unique recovery target.", "target");
        var entry = new ScheduledDataSource<T>(target, needsNetwork, source, recovery, post, changed, observe,initial);
        sources.Add(entry);
        return entry;
    }

    internal RefreshTargets RecoveryTargets(bool networkOnly)
    {
        RefreshTargets targets = RefreshTargets.None;
        foreach (var source in sources)
            if (source.Enabled && (!networkOnly || source.NeedsNetwork)) targets |= source.Target;
        return targets;
    }

    internal bool IsBusy
    {
        get
        {
            foreach (var source in sources)
                if (source.IsBusy) return true;
            return false;
        }
    }

    internal void Refresh(DateTime now, bool manual, bool networkUnavailable)
    {
        foreach (var source in sources)
            if (!networkUnavailable || !source.NeedsNetwork) source.Refresh(now, manual);
    }

    internal void Invalidate(RefreshTargets targets)
    {
        foreach (var source in sources)
            if ((targets & source.Target) != 0) source.Invalidate();
    }

    internal void CatchUp(RefreshTargets targets)
    {
        foreach (var source in sources)
            if ((targets & source.Target) != 0) source.CatchUp();
    }

    internal void NetworkChanged(bool available)
    {
        foreach (var source in sources)
            if (source.Enabled && source.NeedsNetwork) source.NetworkChanged(available);
    }
}

internal interface IScheduledDataSource
{
    RefreshTargets Target { get; }
    bool NeedsNetwork { get; }
    bool IsBusy { get; }
    bool Enabled { get; }
    void Refresh(DateTime now, bool manual);
    void Invalidate();
    void CatchUp();
    void NetworkChanged(bool available);
}

internal sealed class ScheduledDataSource<T> : IScheduledDataSource where T : class
{
    private IDataSource<T> source;
    private readonly RefreshRecovery recovery;
    private readonly Action<Action> post;
    private readonly Action changed;
    private Action<T, string, DateTime> observe;
    private int generation;
    private int configuration;
    private CancellationTokenSource active;
    private void StopRead()
    {
        configuration++;
        if(active!=null)active.Cancel();
    }

    public RefreshTargets Target { get; private set; }
    public bool NeedsNetwork { get; private set; }
    public bool IsBusy { get; private set; }
    private bool configured,visible=true;
    public bool Enabled {get{return configured&&visible;}}
    internal T Current { get; private set; }
    internal DateTime NextRefreshUtc { get; private set; }

    internal ScheduledDataSource(RefreshTargets target, bool needsNetwork, IDataSource<T> source,
        RefreshRecovery recovery, Action<Action> post, Action changed, Action<T, string, DateTime> observe,T initial)
    {
        Target = target;
        NeedsNetwork = needsNetwork;
        this.source = source;
        this.recovery = recovery;
        this.post = post;
        this.changed = changed;
        this.observe = observe;
        configured=true;
        Current=initial;
    }

    internal void Configure(IDataSource<T> value,bool enabled,T initial=null,Action<T,string,DateTime> observe=null)
    {
        StopRead();
        source=value;
        if(observe!=null)this.observe=observe;
        configured=enabled;
        Current=enabled?initial:null;
        CatchUp();
    }

    // User selection and league preferences have independent lifetimes.
    internal void SetVisible(bool value)
    {
        if(visible==value)return;
        StopRead();
        visible=value;
        Current=null;
        NextRefreshUtc=value?DateTime.MinValue:DateTime.MaxValue;
    }

    public void Refresh(DateTime now, bool manual)
    {
        if (!Enabled || IsBusy || (!manual && now < NextRefreshUtc) || recovery.Waiting(Target, now)) return;
        IsBusy = true;
        int started = generation, settings=configuration;
        var reader=source;
        active=new CancellationTokenSource();
        var token=active.Token;
        if (!ThreadPool.QueueUserWorkItem(delegate
        {
            SourceRead<T> result;
            try { result=SourceReadContext.Run(token,()=>reader.Read(DateTimeOffset.UtcNow)); }
            catch (Exception error)
            { result = new SourceRead<T>(null, error.GetType().Name, 60); }
            post(delegate { Complete(started,settings,result); });
        })) {active.Dispose();active=null;IsBusy=false;}
    }

    public void Invalidate()
    {
        if(!Enabled)return;
        generation++;
        if(active!=null)active.Cancel();
        Current = source.Retain(Current, "等待重新获取", true);
    }

    public void CatchUp() { NextRefreshUtc = DateTime.MinValue; }

    public void NetworkChanged(bool available)
    {
        Current = source.Retain(Current, available ? "等待重新获取" : "网络已断开", available);
    }

    private void Complete(int started,int settings,SourceRead<T> result)
    {
        IsBusy = false;
        if(active!=null){active.Dispose();active=null;}
        if(!Enabled||settings!=configuration)return;
        DateTime now = DateTime.UtcNow;
        if (started != generation)
        {
            NextRefreshUtc = recovery.RetryAt(now);
        }
        else
        {
            if(result==null||(result.Snapshot==null&&result.Error==null))
                result=new SourceRead<T>(null,"未收到有效数据",60);
            Current = result.Error == null ? result.Snapshot : source.Retain(Current, result.Error, false);
            NextRefreshUtc = now.AddSeconds(result.RefreshAfterSeconds);
            if (observe != null) observe(Current, result.Error, now);
            if(StartupTrace.Current!=null&&(Target==RefreshTargets.Nba||Target==RefreshTargets.PremierLeague))
                StartupTrace.Current.Read(Target==RefreshTargets.Nba?"NBA":"英超",result.Error==null&&Current!=null);
        }
        changed();
    }
}
