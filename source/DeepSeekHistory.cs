using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

internal sealed class DeepSeekPoint
{
    public long Time { get; set; }
    public decimal Balance { get; set; }
    public string Currency { get; set; }
}
internal sealed class DeepSeekHistory
{
    internal const long MaxGapSeconds=600;
    internal const int SaveIntervalSeconds=300;
    internal const int MaxPendingPoints=24;
    internal const int RetrySeconds=60;
    internal readonly List<DeepSeekPoint> Points=new List<DeepSeekPoint>();
    private readonly string path;
    private bool dirty;
    private int pending;
    private DateTime lastSave;
    private DateTime retryAt=DateTime.MinValue;
    private bool backupPending;
    private bool verifiedBackup;
    internal string BackupStatus {get{return verifiedBackup?"最近核对的运行副本有效":"尚无已验证的运行副本";}}
    private bool recheckPrimary,primaryWasUnreadable;
    private readonly Dictionary<long,DeepSeekPoint> recoveryObservations=new Dictionary<long,DeepSeekPoint>();
    internal string StorageError { get; private set; }
    internal bool SavedInThisRun { get; private set; }
    internal string RecoveryNotice { get; private set; }
    internal string StorageStatus
    {
        get
        {
            if(!String.IsNullOrEmpty(StorageError))return StorageError;
            if(!String.IsNullOrEmpty(RecoveryNotice))return RecoveryNotice;
            if(dirty)return "历史待批量保存 · "+pending+" 条新记录";
            if(backupPending)return "历史已保存 · 备份待建立";
            return Points.Count==0?"历史暂无记录":"历史已保存 · 有效备份可用";
        }
    }
    private enum LoadResult { Missing, Valid, Invalid, Unreadable }
    internal DeepSeekHistory():this(PortablePreview.DataFile("deepseek-history.json")){}
    internal DeepSeekHistory(string file)
    {
        path=file;
        StorageError=RecoveryNotice=String.Empty;
        List<DeepSeekPoint> stored,backup;
        LoadResult primary=Load(path,out stored),secondary=Load(path+".bak",out backup);
        verifiedBackup=secondary==LoadResult.Valid;
        recheckPrimary=primary!=LoadResult.Valid;primaryWasUnreadable=primary==LoadResult.Unreadable;
        if(primary==LoadResult.Valid)
        {
            Points.AddRange(stored);
            backupPending=secondary!=LoadResult.Valid;
        }
        else if(secondary==LoadResult.Valid)
        {
            Points.AddRange(backup);dirty=true;
            RecoveryNotice="历史已从备份恢复，可能缺少最近记录";
        }
        else if(primary!=LoadResult.Missing || secondary!=LoadResult.Missing)
        {
            StorageError="历史读取失败，未找到有效备份";
            RecoveryNotice="旧历史无法恢复，仅显示此后有效记录";
        }
        if(primaryWasUnreadable)
        {
            dirty=true;StorageError="历史暂时无法读取，等待重试";
            retryAt=DateTime.UtcNow.AddSeconds(RetrySeconds);
        }
        Points.Sort(delegate(DeepSeekPoint a,DeepSeekPoint b){return a.Time.CompareTo(b.Time);});
        Trim();
        lastSave=dirty?DateTime.MinValue:DateTime.UtcNow;
    }
    // Reject a damaged document as a whole; a missing Balance must not become a real zero.
    private static LoadResult Load(string file,out List<DeepSeekPoint> points)
    {
        points=null;
        try
        {
            string text=File.ReadAllText(file);
            var serializer=new JavaScriptSerializer {MaxJsonLength=4194304};
            object[] rows=serializer.DeserializeObject(text) as object[];
            if(rows==null)return LoadResult.Invalid;
            foreach(object row in rows)
            {
                var fields=row as Dictionary<string,object>;
                object time,balance,currency;
                if(fields==null || !fields.TryGetValue("Time",out time) || !fields.TryGetValue("Balance",out balance) || !fields.TryGetValue("Currency",out currency)
                    || !Number(time) || !Number(balance) || !(currency is string) || String.IsNullOrWhiteSpace((string)currency))return LoadResult.Invalid;
                decimal seconds=Convert.ToDecimal(time,CultureInfo.InvariantCulture);
                if(seconds<=0 || seconds>Int64.MaxValue || seconds!=Decimal.Truncate(seconds) || Convert.ToDecimal(balance,CultureInfo.InvariantCulture)<0)return LoadResult.Invalid;
            }
            points=serializer.Deserialize<List<DeepSeekPoint>>(text);
            return LoadResult.Valid;
        }
        catch(FileNotFoundException){return LoadResult.Missing;}
        catch(DirectoryNotFoundException){return LoadResult.Missing;}
        catch(IOException){return LoadResult.Unreadable;}
        catch(UnauthorizedAccessException){return LoadResult.Unreadable;}
        catch(ArgumentException){return LoadResult.Invalid;}
        catch(InvalidOperationException){return LoadResult.Invalid;}
        catch(OverflowException){return LoadResult.Invalid;}
        catch(FormatException){return LoadResult.Invalid;}
    }
    private static bool Number(object value)
    {return value is int || value is long || value is decimal || value is double;}
    internal int Pending { get { return pending; } }
    private void Trim()
    {
        long cutoff=Now()-7*86400;
        Points.RemoveAll(delegate(DeepSeekPoint p){return p.Time<cutoff || p.Time>Now()+60;});
        for(int i=Points.Count-1;i>0;i--)if(Points[i].Time<=Points[i-1].Time)Points.RemoveAt(i);
        if(Points.Count>20000)Points.RemoveRange(0,Points.Count-20000);
    }
    internal static long Now() { return (long)(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds; }
    internal void Record(DeepSeekBalance balance)
    {
        if(balance==null || !balance.Balance.HasValue || balance.Balance.Value<0 || balance.ObservedAt<=0 || String.IsNullOrWhiteSpace(balance.Currency))return;
        long time=balance.ObservedAt/1000;
        if(time<=0 || time>Now()+60)return;
        if(Points.Count>0)
        {
            DeepSeekPoint last=Points[Points.Count-1];
            if(time<last.Time)return;
            if(time==last.Time)
            {
                if(last.Balance==balance.Balance.Value && String.Equals(last.Currency,balance.Currency,StringComparison.Ordinal))return;
                Points.RemoveAt(Points.Count-1);
            }
        }
        Points.Add(new DeepSeekPoint {Time=time,Balance=balance.Balance.Value,Currency=balance.Currency});
        if(recheckPrimary)recoveryObservations[time]=Points[Points.Count-1];
        Trim();
        pending++;dirty=true;
        Maintain(DateTime.UtcNow);
    }
    // Called by the existing UI poll: no new timer or balance request. Idle data is also flushed.
    internal bool Maintain(DateTime now)
    {
        string before=StorageStatus;
        if(retryAt!=DateTime.MinValue && now<retryAt && retryAt-now<=TimeSpan.FromSeconds(RetrySeconds))return false;
        if(dirty && (retryAt!=DateTime.MinValue || pending>=MaxPendingPoints || now<lastSave || (now-lastSave).TotalSeconds>=SaveIntervalSeconds))Save(now);
        else if(backupPending)EnsureBackup(now);
        return before!=StorageStatus;
    }
    internal void Flush()
    {
        if(dirty)Save(DateTime.UtcNow);
        else if(backupPending)EnsureBackup(DateTime.UtcNow);
    }
    private void Save(DateTime now)
    {
        try
        {
            List<DeepSeekPoint> previous;
            LoadResult primary=Load(path,out previous);
            if(primary==LoadResult.Unreadable)throw new IOException();
            // A temporarily locked primary may be newer than the fallback backup. Reconcile it
            // before committing, while retaining observations made since the failed load.
            if(recheckPrimary && primary==LoadResult.Valid)
            {
                var combined=new Dictionary<long,DeepSeekPoint>();
                foreach(DeepSeekPoint point in Points)combined[point.Time]=point;
                foreach(DeepSeekPoint point in previous)combined[point.Time]=point;
                foreach(DeepSeekPoint point in recoveryObservations.Values)combined[point.Time]=point;
                Points.Clear();Points.AddRange(combined.Values);
                Points.Sort(delegate(DeepSeekPoint a,DeepSeekPoint b){return a.Time.CompareTo(b.Time);});Trim();
                if(primaryWasUnreadable)RecoveryNotice="历史读取已恢复，待保存记录已合并";
            }
            string temp=path+".tmp";
            File.WriteAllText(temp,new JavaScriptSerializer { MaxJsonLength=4194304 }.Serialize(Points));
            if(primary==LoadResult.Invalid)File.Copy(path,path+".corrupt",true);
            if(primary==LoadResult.Missing)File.Move(temp,path);
            else File.Replace(temp,path,primary==LoadResult.Valid?path+".bak":null);
            // If there was no valid predecessor, keep the new valid snapshot as the first backup.
            List<DeepSeekPoint> backup;
            if(Load(path+".bak",out backup)!=LoadResult.Valid)WriteBackup();
            pending=0;dirty=backupPending=false;lastSave=now;retryAt=DateTime.MinValue;StorageError=String.Empty;
            verifiedBackup=true;SavedInThisRun=true;
            recheckPrimary=primaryWasUnreadable=false;recoveryObservations.Clear();
        }
        catch(IOException){SaveFailed(now);}
        catch(UnauthorizedAccessException){SaveFailed(now);}
        catch(InvalidOperationException){SaveFailed(now);}
        catch(ArgumentException){SaveFailed(now);}
    }
    private void EnsureBackup(DateTime now)
    {
        try {WriteBackup();backupPending=false;verifiedBackup=true;retryAt=DateTime.MinValue;StorageError=String.Empty;SavedInThisRun=true;}
        catch(IOException){SaveFailed(now);}
        catch(UnauthorizedAccessException){SaveFailed(now);}
    }
    private void WriteBackup()
    {
        List<DeepSeekPoint> primary,backup;
        if(Load(path,out primary)!=LoadResult.Valid)throw new IOException();
        LoadResult existing=Load(path+".bak",out backup);
        if(existing==LoadResult.Unreadable)throw new IOException();
        if(existing==LoadResult.Invalid)File.Copy(path+".bak",path+".bak.corrupt",true);
        string temporary=path+".bak.tmp";
        File.Copy(path,temporary,true);
        if(Load(temporary,out backup)!=LoadResult.Valid)throw new IOException();
        if(existing==LoadResult.Missing)File.Move(temporary,path+".bak");
        else File.Replace(temporary,path+".bak",null);
    }
    private void SaveFailed(DateTime now)
    {
        StorageError="历史保存或备份失败，待重试"+(dirty?" · 新记录仍在内存":"");
        retryAt=now.AddSeconds(RetrySeconds);
    }
    internal string ActiveCurrency(long end)
    {
        for(int i=Points.Count-1;i>=0;i--)if(Points[i].Time<=end)return Points[i].Currency;
        return null;
    }
    internal decimal? Sum(long start,long end)
    {
        return Sum(start,end,ActiveCurrency(end));
    }
    internal decimal? Sum(long start,long end,string active)
    {
        if(active==null)return null;
        decimal sum=0;bool any=false;
        for(int i=1;i<Points.Count;i++)
        {
            DeepSeekPoint a=Points[i-1],b=Points[i];
            if(a.Time<start || b.Time>end)continue;
            if(!String.Equals(b.Currency,active,StringComparison.Ordinal) || !String.Equals(a.Currency,active,StringComparison.Ordinal))continue;
            if(b.Time<=a.Time || b.Time-a.Time>MaxGapSeconds)continue;
            any=true;
            decimal drop=a.Balance-b.Balance;
            if(drop>0)sum+=drop;
        }
        return any ? (decimal?)sum : null;
    }
    internal long Observed(long start,long end)
    {
        return Observed(start,end,ActiveCurrency(end));
    }
    internal long Observed(long start,long end,string active)
    {
        if(active==null)return 0;
        long seconds=0;
        for(int i=1;i<Points.Count;i++)
        {
            DeepSeekPoint a=Points[i-1],b=Points[i];
            if(a.Time<start || b.Time>end)continue;
            if(!String.Equals(b.Currency,active,StringComparison.Ordinal) || !String.Equals(a.Currency,active,StringComparison.Ordinal))continue;
            if(b.Time<=a.Time || b.Time-a.Time>MaxGapSeconds)continue;
            seconds+=b.Time-a.Time;
        }
        return seconds;
    }
    internal decimal? HourRate(long now)
    {
        return HourRate(now,ActiveCurrency(now));
    }
    internal decimal? HourRate(long now,string currency)
    {
        decimal? sum=Sum(now-3600,now,currency);
        long seconds=Observed(now-3600,now,currency);
        if(!sum.HasValue || seconds<300)return null;
        return sum.Value*3600m/seconds;
    }
    internal static long DayStart(long now)
    {
        DateTimeOffset beijing=DockDrawing.BeijingTime(now);
        DateTimeOffset midnight=new DateTimeOffset(beijing.Year,beijing.Month,beijing.Day,0,0,0,beijing.Offset);
        return (long)(midnight.UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
    }
}
