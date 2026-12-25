using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class TokenPoint
{
    public string Key;
    public long Time,Input,Cached,Output,Total;
}
internal sealed class TokenSnapshot
{
    public long ReadAt,CoverageStart;
    public string ScanGeneration;
    public bool Available,Partial;
    [ScriptIgnore] public string ReadIssue;
    public List<TokenPoint> Points=new List<TokenPoint>();
    // Explicit temporal coverage avoids treating the old 24-hour cache as a complete week.
    internal long CoveredFrom { get { return CoverageStart>0?CoverageStart:Math.Max(1,ReadAt-86400); } }
    internal long CoveredUntil { get { return ReadAt>0?ReadAt+1:0; } }
    internal double? SumCovered(long start,long end)
    {
        if(ReadAt<=0 || Partial || start<CoveredFrom || end>CoveredUntil || end<start)return null;
        return Sum(start,end);
    }
    internal double? Sum(long start,long end)
    {
        if(!Available && Points.Count==0)return null;
        if(ReadAt<start)return null;
        double total=0;bool any=false;
        foreach(TokenPoint point in Points)if(point.Time>=start && point.Time<end){total+=point.Total;any=true;}
        return Partial&&!any?(double?)null:total;
    }
    internal double? ObservedRate(UsageHistory history,bool weekly,long now)
    {
        if(Partial || (!Available && Points.Count==0))return null;
        long seconds=0;double sum=0;
        for(int i=1;i<history.Points.Count;i++)
        {
            UsagePoint a=history.Points[i-1],b=history.Points[i];
            if(a.Time<now-3600 || b.Time>now || !UsageHistory.Delta(a,b,weekly).HasValue)continue;
            double? tokens=Sum(a.Time+1,b.Time+1);
            if(tokens.HasValue){sum+=tokens.Value;seconds+=b.Time-a.Time;}
        }
        return seconds>=300?(double?)(sum*3600/seconds):null;
    }
    internal static string Exact(double? value)
    {return value.HasValue?Math.Round(value.Value).ToString("#,0",CultureInfo.InvariantCulture):"--";}
    internal static string Compact(double? value)
    {
        if(!value.HasValue)return "--";
        double n=value.Value;
        if(n>=1000000000)return (n/1000000000).ToString("0.#",CultureInfo.InvariantCulture)+"B";
        if(n>=1000000)return (n/1000000).ToString("0.#",CultureInfo.InvariantCulture)+"M";
        if(n>=1000)return (n/1000).ToString("0.#",CultureInfo.InvariantCulture)+"K";
        return Math.Round(n).ToString("0",CultureInfo.InvariantCulture);
    }
}
internal sealed class TokenFileState
{
    internal long Offset,FirstCanonical=Int64.MaxValue,Length,WriteTicks;
    internal bool SkipLine;
    internal string Provider="";
    internal TokenPoint Previous;
    internal readonly List<TokenPoint> Canonical=new List<TokenPoint>(),Legacy=new List<TokenPoint>();
}
internal sealed class TokenScanFile
{
    public string Path {get;set;}
    public long Offset {get;set;}
    public long Length {get;set;}
    public long WriteTicks {get;set;}
    public string Provider {get;set;}
    public bool HasPrevious {get;set;}
    public long PreviousInput {get;set;}
    public long PreviousCached {get;set;}
    public long PreviousOutput {get;set;}
    public long PreviousTotal {get;set;}
    public long FirstCanonical {get;set;}
    public bool SkipLine {get;set;}
    public List<TokenPoint> PendingCanonical {get;set;}
    public List<TokenPoint> PendingLegacy {get;set;}
}
internal sealed class TokenScanCheckpoint
{
    public int Version {get;set;}
    public string Generation {get;set;}
    public string Home {get;set;}
    public List<TokenScanFile> Files {get;set;}
}
internal sealed class TokenHistoryReader
{
    internal const long RetentionSeconds=7*86400;
    private const long MaxCatchupBytes=16*1024*1024;
    private readonly string home,cache,scanCache;
    private readonly Dictionary<string,TokenFileState> files=new Dictionary<string,TokenFileState>(StringComparer.OrdinalIgnoreCase);
    private readonly List<TokenPoint> carry=new List<TokenPoint>();
    private readonly Dictionary<string,TokenScanFile> saved=new Dictionary<string,TokenScanFile>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,TokenPoint> committed=new Dictionary<string,TokenPoint>();
    private bool rebuild=true,checkpointDirty=true,committedPartial;
    private long lastSaveTicks;
    private volatile string storageError="";
    internal string StorageError {get{return storageError;}}
    internal bool SavedInThisRun { get; private set; }
    internal string StorageStatus {get{return storageError.Length>0?storageError:lastSaveTicks>0?"缓存与扫描进度已配对保存":"等待首次有效保存";}}
    internal TokenSnapshot Snapshot;
    internal TokenHistoryReader():this(PortablePreview.Active?PortablePreview.DataDirectory:FindHome(),PortablePreview.DataFile("token-history.json")){}
    internal TokenHistoryReader(string source,string destination)
    {
        home=source;cache=destination;scanCache=destination+".scan.json";
        Snapshot=Load(destination);
        if(Snapshot.Points!=null)carry.AddRange(Snapshot.Points);
        if(LoadScanState())
        {
            rebuild=false;checkpointDirty=false;Remember(Snapshot);
            try {lastSaveTicks=File.GetLastWriteTimeUtc(cache).Ticks;}
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
    }
    internal static string FindHome()
    {
        string path=Environment.GetEnvironmentVariable("CODEX_HOME");
        if(String.IsNullOrEmpty(path))path=Environment.GetEnvironmentVariable("CODEX_HOME",EnvironmentVariableTarget.User);
        return String.IsNullOrEmpty(path)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"):path;
    }
    private static TokenSnapshot Load(string path)
    {
        try
        {
            var value=new JavaScriptSerializer {MaxJsonLength=16777216}.Deserialize<TokenSnapshot>(File.ReadAllText(path,Encoding.UTF8));
            if(value==null || value.Points==null || value.ReadAt<=0 || value.ReadAt>UsageHistory.Now()+60)throw new InvalidDataException();
            foreach(TokenPoint point in value.Points)if(!Valid(point))throw new InvalidDataException();
            if(value.CoverageStart<0 || value.CoverageStart>value.ReadAt)throw new InvalidDataException();
            if(value.CoverageStart==0)value.CoverageStart=Math.Max(1,value.ReadAt-86400);
            value.Available=false;value.ReadIssue="最近缓存，等待原计划同步";return value;
        }
        catch {return new TokenSnapshot();}
    }
    private static bool Valid(TokenPoint p)
    {return p!=null && p.Time>0 && !String.IsNullOrEmpty(p.Key) && p.Input>=0 && p.Output>=0 && p.Cached>=0 && p.Cached<=p.Input && p.Total>=0;}
    private string SourceIdentity() {return Path.GetFullPath(home).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);}
    private bool LoadScanState()
    {
        try
        {
            var checkpoint=new JavaScriptSerializer {MaxJsonLength=4194304}.Deserialize<TokenScanCheckpoint>(File.ReadAllText(scanCache,Encoding.UTF8));
            if(checkpoint==null || checkpoint.Version!=2 || checkpoint.Files==null || Snapshot.ReadAt<=0 ||
                String.IsNullOrEmpty(Snapshot.ScanGeneration) || checkpoint.Generation!=Snapshot.ScanGeneration ||
                !String.Equals(checkpoint.Home,SourceIdentity(),StringComparison.OrdinalIgnoreCase))return false;
            foreach(TokenScanFile entry in checkpoint.Files)
            {
                if(entry==null || String.IsNullOrEmpty(entry.Path) || entry.Offset<0 || entry.Length<entry.Offset || entry.WriteTicks<0 ||
                    (entry.HasPrevious && (entry.PreviousInput<0 || entry.PreviousOutput<0 || entry.PreviousCached<0 || entry.PreviousCached>entry.PreviousInput || entry.PreviousTotal<0)))return false;
                if(!ValidPending(entry.PendingCanonical) || !ValidPending(entry.PendingLegacy))return false;
            }
            foreach(TokenScanFile entry in checkpoint.Files)saved[entry.Path]=entry;
            return true;
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(ArgumentException) { }
        catch(InvalidOperationException) { }
        return false;
    }
    private bool ValidPending(List<TokenPoint> points)
    {
        if(points!=null)foreach(TokenPoint point in points)if(!Valid(point) || point.Time<=Snapshot.ReadAt+1)return false;
        return true;
    }
    private static void ApplySaved(TokenFileState state,TokenScanFile entry)
    {
        state.Offset=Math.Max(0,entry.Offset);
        state.Length=entry.Length;
        state.WriteTicks=entry.WriteTicks;
        state.SkipLine=entry.SkipLine;
        state.Provider=entry.Provider??"";
        if(entry.FirstCanonical>0)state.FirstCanonical=entry.FirstCanonical;
        if(entry.HasPrevious)state.Previous=new TokenPoint {Input=entry.PreviousInput,Cached=entry.PreviousCached,Output=entry.PreviousOutput,Total=entry.PreviousTotal};
        if(entry.PendingCanonical!=null)state.Canonical.AddRange(entry.PendingCanonical);
        if(entry.PendingLegacy!=null)state.Legacy.AddRange(entry.PendingLegacy);
    }
    private TokenScanCheckpoint Checkpoint(string generation)
    {
            var list=new List<TokenScanFile>(files.Count);
            foreach(KeyValuePair<string,TokenFileState> pair in files)
            {
                TokenFileState state=pair.Value;
                list.Add(new TokenScanFile {Path=pair.Key,Offset=state.Offset,Length=state.Length,WriteTicks=state.WriteTicks,Provider=state.Provider??"",HasPrevious=state.Previous!=null,
                    PreviousInput=state.Previous==null?0:state.Previous.Input,PreviousCached=state.Previous==null?0:state.Previous.Cached,
                    PreviousOutput=state.Previous==null?0:state.Previous.Output,PreviousTotal=state.Previous==null?0:state.Previous.Total,
                    FirstCanonical=state.FirstCanonical,SkipLine=state.SkipLine,
                    PendingCanonical=state.Canonical.FindAll(delegate(TokenPoint p){return p.Time>Snapshot.ReadAt+1;}),
                    PendingLegacy=state.Legacy.FindAll(delegate(TokenPoint p){return p.Time>Snapshot.ReadAt+1;})});
            }
            return new TokenScanCheckpoint {Version=2,Generation=generation,Home=SourceIdentity(),Files=list};
    }
    private static void Reset(TokenFileState state)
    {
        state.Offset=0;state.Previous=null;state.Provider="";state.SkipLine=false;
        state.Canonical.Clear();state.Legacy.Clear();state.FirstCanonical=Int64.MaxValue;
    }
    internal TokenSnapshot Read(long now)
    {
        long cutoff=now-RetentionSeconds;
        var next=new TokenSnapshot {ReadAt=now,CoverageStart=cutoff,Available=true};
        bool exists=false;
        // Old/unpaired checkpoints are rebuilt once. Only a verified pair may skip bytes.
        long budget=rebuild?long.MaxValue:MaxCatchupBytes;
        string[] directories=new[]{Path.Combine(home,"sessions"),Path.Combine(home,"archived_sessions")};
        var candidates=new List<FileInfo>();
        try
        {
            foreach(string directory in directories)
            {
                if(SourceReadContext.Stopped)return Snapshot;
                var directoryInfo=new DirectoryInfo(directory);
                if(!directoryInfo.Exists)continue;
                exists=true;
                foreach(var candidate in directoryInfo.EnumerateFiles("*.jsonl",SearchOption.AllDirectories))
                {
                    if(SourceReadContext.Stopped)return Snapshot;
                    candidates.Add(candidate);
                }
            }
            foreach(FileInfo info in candidates)
            {
                if(SourceReadContext.Stopped)return Snapshot;
                string path=info.FullName;
                if(info.LastWriteTimeUtc<new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(cutoff-3600))continue;
                    TokenFileState state;
                    if(!files.TryGetValue(path,out state))
                    {
                        state=new TokenFileState();
                        TokenScanFile stored;
                        if(saved.TryGetValue(path,out stored))ApplySaved(state,stored);
                        files[path]=state;
                    }
                    if(state.Offset>info.Length || info.Length<state.Length || (state.Length==info.Length && state.WriteTicks!=info.LastWriteTimeUtc.Ticks))
                    {
                        Reset(state);
                    }
                    if(!state.SkipLine && state.Offset==info.Length && state.Length==info.Length && state.WriteTicks==info.LastWriteTimeUtc.Ticks)continue;
                    if(budget<=0){next.Partial=true;next.ReadIssue="本机记录正在补齐，以下为已读取部分";break;}
                    try
                    {
                        if(!Scan(path,state,cutoff,ref budget)){next.Partial=true;next.ReadIssue="本机记录尚未读完，以下为已读取部分";}
                        state.WriteTicks=info.LastWriteTimeUtc.Ticks;
                    }
                    catch(IOException){next.Partial=true;next.ReadIssue="部分本机文件暂时无法完整读取";}
                    catch(UnauthorizedAccessException){next.Partial=true;next.ReadIssue="部分本机文件没有读取权限";}
            }
            if(!exists)throw new DirectoryNotFoundException();
            var unique=new Dictionary<string,TokenPoint>();
            foreach(TokenPoint point in carry)if(point!=null && point.Time>=cutoff && point.Time<=now+1)unique[point.Key]=point;
            var canonicalCounts=new HashSet<string>();
            foreach(TokenFileState state in files.Values)
            {
                state.Canonical.RemoveAll(delegate(TokenPoint p){return p.Time<cutoff;});
                state.Legacy.RemoveAll(delegate(TokenPoint p){return p.Time<cutoff;});
                foreach(TokenPoint point in state.Canonical)
                    if(point.Time<=now+1)
                    {
                        unique[point.Key]=point;
                        for(int delta=-1;delta<=1;delta++)canonicalCounts.Add(CounterKey(point,point.Time+delta));
                    }
            }
            foreach(TokenFileState state in files.Values)
                foreach(TokenPoint point in state.Legacy)
                    if(point.Time<state.FirstCanonical-1 && point.Time<=now+1 && !canonicalCounts.Contains(CounterKey(point,point.Time)))
                        unique[point.Key]=point;
            next.Points.AddRange(unique.Values);
            next.Points.Sort(delegate(TokenPoint a,TokenPoint b){return a.Time.CompareTo(b.Time);});
            if(SourceReadContext.Stopped)return Snapshot;
            Snapshot=next;
            carry.Clear();carry.AddRange(next.Points);
            rebuild=false;
            Save(next);return next;
        }
        catch(DirectoryNotFoundException){Snapshot.Available=false;Snapshot.Partial=true;Snapshot.ReadIssue="未找到本机记录目录";return Snapshot;}
        catch(IOException){Snapshot.Available=false;Snapshot.Partial=true;Snapshot.ReadIssue="本机记录暂时无法完整读取";return Snapshot;}
        catch(UnauthorizedAccessException){Snapshot.Available=false;Snapshot.Partial=true;Snapshot.ReadIssue="本机记录没有读取权限";return Snapshot;}
    }
    private bool Scan(string path,TokenFileState state,long cutoff,ref long budget)
    {
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        {
            long limit=stream.Length;
            if(state.Offset>limit)Reset(state);
            state.Length=limit;
            if(state.Offset==limit)return !state.SkipLine;
            stream.Position=state.Offset;
            byte[] buffer=new byte[65536];long position=state.Offset,complete=state.Offset;
            using(var line=new MemoryStream())
            {
                bool oversized=state.SkipLine;
                while(position<limit && budget>0 && !SourceReadContext.Stopped)
                {
                    int request=(int)Math.Min(buffer.Length,Math.Min(limit-position,budget));
                    if(request<=0)break;
                    int read=stream.Read(buffer,0,request);
                    if(read==0)break;
                    budget-=read;
                    for(int i=0;i<read;i++)
                    {
                        byte b=buffer[i];position++;
                        if(b==10)
                        {
                            if(!oversized)
                            {
                                string text=Encoding.UTF8.GetString(line.GetBuffer(),0,(int)line.Length).TrimStart('\uFEFF');
                                ProcessLine(text,state,cutoff);
                            }
                            line.SetLength(0);oversized=false;complete=position;
                        }
                        else if(!oversized)
                        {
                            if(line.Length<2097152)line.WriteByte(b);
                            else {oversized=true;line.SetLength(0);}
                        }
                    }
                }
                // Oversized lines are already excluded by the parser; resume discarding
                // them across budgets instead of rereading the same 16 MB forever.
                state.SkipLine=oversized;
                state.Offset=oversized?position:complete;
            }
            return state.Offset==limit && !state.SkipLine;
        }
    }
    internal static void ProcessLine(string text,TokenFileState state,long cutoff)
    {
        bool candidate=text.IndexOf("\"token_usage_record\"",StringComparison.Ordinal)>=0 ||
            text.IndexOf("\"token_count\"",StringComparison.Ordinal)>=0 || text.IndexOf("\"session_meta\"",StringComparison.Ordinal)>=0;
        if(!candidate)return;
        try
        {
            var root=Obj(new JavaScriptSerializer {MaxJsonLength=2097152}.DeserializeObject(text));
            string type=Str(Get(root,"type"));var payload=Obj(Get(root,"payload"));
            if(type=="session_meta"){state.Provider=Str(Get(payload,"model_provider"));return;}
            if(state.Provider.Length>0 && state.Provider!="openai")return;
            DateTimeOffset timestamp;
            if(!DateTimeOffset.TryParse(Str(Get(root,"timestamp")),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out timestamp))return;
            long at=(long)(timestamp.ToUniversalTime()-new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero)).TotalSeconds;
            if(type=="token_usage_record")
            {
                TokenPoint point=Usage(Obj(Get(payload,"usage")),at);
                if(point==null)return;
                state.FirstCanonical=Math.Min(state.FirstCanonical,at);
                string response=Str(Get(payload,"response_id"));
                point.Key=Hash(response.Length>0?"response:"+response:Fingerprint(timestamp,point));
                if(at>=cutoff)state.Canonical.Add(point);
            }
            else if(type=="event_msg" && Str(Get(payload,"type"))=="token_count")
            {
                var info=Obj(Get(payload,"info"));
                TokenPoint total=Usage(Obj(Get(info,"total_token_usage")),at);
                if(total==null)return;
                TokenPoint delta=null,previous=state.Previous;
                if(previous!=null && total.Total>=previous.Total && total.Input>=previous.Input && total.Output>=previous.Output && total.Cached>=previous.Cached)
                    delta=new TokenPoint {Time=at,Input=total.Input-previous.Input,Cached=total.Cached-previous.Cached,Output=total.Output-previous.Output,Total=total.Total-previous.Total};
                else delta=Usage(Obj(Get(info,"last_token_usage")),at);
                state.Previous=total;
                if(delta!=null && delta.Total>0 && at>=cutoff)
                {delta.Key=Hash(Fingerprint(timestamp,delta));state.Legacy.Add(delta);}
            }
        }
        catch(ArgumentException){}catch(InvalidOperationException){}catch(FormatException){}catch(OverflowException){}
    }
    private static string CounterKey(TokenPoint p,long at)
    {return at+"|"+p.Input+"|"+p.Cached+"|"+p.Output+"|"+p.Total;}
    private static string Fingerprint(DateTimeOffset at,TokenPoint p)
    {return at.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture)+"|"+p.Input+"|"+p.Cached+"|"+p.Output+"|"+p.Total;}
    private static string Hash(string value)
    {using(var sha=SHA256.Create()){return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");}}
    private static TokenPoint Usage(Dictionary<string,object> usage,long at)
    {
        long input,output,cached,total;
        if(!Number(Get(usage,"input_tokens"),out input)||!Number(Get(usage,"output_tokens"),out output))return null;
        if(!Number(Get(usage,"cached_input_tokens"),out cached))cached=0;
        if(!Number(Get(usage,"total_tokens"),out total))total=checked(input+output);
        var point=new TokenPoint {Time=at,Input=input,Cached=cached,Output=output,Total=total};
        return input>=0&&output>=0&&cached>=0&&cached<=input&&total>=0?point:null;
    }
    private static bool Number(object value,out long result)
    {return Int64.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.Integer,CultureInfo.InvariantCulture,out result);}
    private static Dictionary<string,object> Obj(object value)
    {return value as Dictionary<string,object>??new Dictionary<string,object>();}
    private static object Get(Dictionary<string,object> value,string key)
    {object result;return value.TryGetValue(key,out result)?result:null;}
    private static string Str(object value){return Convert.ToString(value,CultureInfo.InvariantCulture)??"";}
    private static TokenPoint CopyPoint(TokenPoint p)
    {return new TokenPoint {Key=p.Key,Time=p.Time,Input=p.Input,Cached=p.Cached,Output=p.Output,Total=p.Total};}
    private void Remember(TokenSnapshot value)
    {
        committed.Clear();
        foreach(TokenPoint point in value.Points)committed[point.Key]=CopyPoint(point);
        committedPartial=value.Partial;
    }
    private bool Unchanged(TokenSnapshot value)
    {
        if(value.Partial!=committedPartial || value.Points.Count!=committed.Count)return false;
        foreach(TokenPoint point in value.Points)
        {
            TokenPoint old;
            if(!committed.TryGetValue(point.Key,out old) || old.Time!=point.Time || old.Input!=point.Input ||
                old.Cached!=point.Cached || old.Output!=point.Output || old.Total!=point.Total)return false;
        }
        return true;
    }
    private static void ReplaceText(string path,string text)
    {
        string temp=path+".tmp";
        File.WriteAllText(temp,text,Encoding.UTF8);
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
    }
    private void Save(TokenSnapshot value)
    {
        long nowTicks=DateTime.UtcNow.Ticks,elapsed=nowTicks-lastSaveTicks;
        if(!checkpointDirty && File.Exists(cache) && File.Exists(scanCache) && Unchanged(value) &&
            elapsed>=0 && elapsed<TimeSpan.TicksPerMinute*5)return;
        checkpointDirty=true;
        try
        {
            value.ScanGeneration=Guid.NewGuid().ToString("N");
            string snapshotJson=new JavaScriptSerializer {MaxJsonLength=16777216}.Serialize(value);
            string scanJson=new JavaScriptSerializer {MaxJsonLength=4194304}.Serialize(Checkpoint(value.ScanGeneration));
            // Publish the counts first. A failure between these atomic replacements
            // leaves mismatched generations, which restart recovers by rescanning.
            ReplaceText(cache,snapshotJson);
            ReplaceText(scanCache,scanJson);
            Remember(value);lastSaveTicks=nowTicks;checkpointDirty=false;storageError="";SavedInThisRun=true;
        }
        catch(IOException){storageError="Token历史保存失败，等待原计划同步重试";return;}
        catch(UnauthorizedAccessException){storageError="Token历史无法写入，等待原计划同步重试";return;}
        catch(ArgumentException){storageError="Token缓存保存失败，等待原计划同步重试";return;}
        catch(InvalidOperationException){storageError="Token缓存保存失败，等待原计划同步重试";return;}
        try
        {
            string report=DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")+
                "\r\n本机Codex Token（含缓存输入，输出含推理；不重复相加）；按响应去重，非账户额度换算。"+
                "\r\n近1小时："+TokenSnapshot.Compact(value.Sum(value.ReadAt-3600,value.ReadAt+1))+
                " Token；近24小时："+TokenSnapshot.Compact(value.Sum(value.ReadAt-86400,value.ReadAt+1))+
                " Token\r\n统计状态："+(value.Partial?"部分本机记录":"本机记录读取正常")+
                "\r\n来源："+home+"\r\n有效响应记录："+value.Points.Count;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(cache),"token-status.txt"),report,Encoding.UTF8);
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
