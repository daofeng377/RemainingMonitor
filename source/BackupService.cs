using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class BackupFile
{
    public long Bytes;
    public string Sha256;
}
internal sealed class BackupManifest
{
    public int Format=1;
    public string CreatedAt,ApplicationHash,ApplicationVersion;
    public Dictionary<string,int> ApprovedIntervals;
    public bool DataValid;
    public int DailyDates,TrendRows,TokenRecords;
    public string FirstDate,LastDate;
    public Dictionary<string,BackupFile> Files=new Dictionary<string,BackupFile>(StringComparer.Ordinal);
    [ScriptIgnore] internal string ManifestHash;
    internal string Summary {get{var text="备份时间："+CreatedAt+"\r\n程序构建："+(ApplicationVersion??"未知")+" · "+Files.Count+" 个数据文件\r\n累计 "+DailyDates+" 天 · 趋势 "+TrendRows+" 条 · Token "+TokenRecords+" 条\r\n日期范围："+(FirstDate??"暂无")+"—"+(LastDate??"暂无");if(ApprovedIntervals!=null)foreach(var rate in ApprovedIntervals)text+="\r\n"+rate.Key+"间隔："+rate.Value+"秒";return text;}}
}
internal sealed class RestoreJournal
{
    public string OriginalFolder,ManifestHash;
}
internal sealed partial class BackupService
{
    internal static readonly string[] Names={"settings.ini","daily-refresh.json","daily-refresh.json.bak","refresh-rates.json","usage-cache.json","usage-history.json","usage-history.json.bak","deepseek-cache.json","deepseek-history.json","deepseek-history.json.bak","token-history.json","token-history.json.scan.json","daily-trends.json","daily-trends.json.bak"};
#if PORTABLE_PREVIEW
    internal static string DefaultRoot { get { return PortablePreview.DataFile("backups"); } }
#else
    internal const string DefaultRoot=InstallationDefaults.UserBackupDirectory;
#endif
    internal readonly string Root,BackupRoot;
    private readonly Action<string> beforePublish;
    private string Journal {get{return Path.Combine(Root,"restore-journal.json");}}
    internal BackupService(string root,string backups,Action<string> fault=null){Root=Path.GetFullPath(root);BackupRoot=Path.GetFullPath(backups);beforePublish=fault;}
    internal static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");}
    private static JavaScriptSerializer Json(){return new JavaScriptSerializer {MaxJsonLength=33554432};}
    private static byte[] Read(string path)
    {
        NoLinks(path);var info=new FileInfo(path);if(info.Length>33554432)throw new InvalidDataException("数据文件过大："+info.Name);
        return File.ReadAllBytes(path);
    }
    internal static void NoLinks(string path)
    {
        string current=Path.GetFullPath(path);
        while(!String.IsNullOrEmpty(current))
        {
            if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("不支持链接目录或链接文件");
            string parent=Path.GetDirectoryName(current);if(parent==current)break;current=parent;
        }
    }
    private Dictionary<string,byte[]> Capture()
    {
        var bytes=new Dictionary<string,byte[]>(StringComparer.Ordinal);long total=0;
        foreach(string name in Names){string path=Path.Combine(Root,name);if(!File.Exists(path))continue;var data=Read(path);total+=data.Length;if(total>134217728)throw new InvalidDataException("备份总大小超过限制");bytes[name]=data;}
        return bytes;
    }
    private static string Text(byte[] bytes){return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');}
    private static void RequiredRows(byte[] bytes,string[] names)
    {
        var rows=Json().DeserializeObject(Text(bytes)) as object[];if(rows==null)throw new InvalidDataException("记录列表格式无效");
        foreach(var item in rows){var fields=item as Dictionary<string,object>;if(fields==null)throw new InvalidDataException("记录格式无效");foreach(string name in names)if(!fields.ContainsKey(name)||fields[name]==null)throw new InvalidDataException("记录缺少字段："+name);}
    }
    private static void Validate(Dictionary<string,byte[]> data)
    {
        foreach(var entry in data)if(entry.Key!="settings.ini")
        {
            object parsed=Json().DeserializeObject(Text(entry.Value));
            if(!(parsed is Dictionary<string,object>)&&!(parsed is object[]))throw new InvalidDataException("数据格式无效："+entry.Key);
        }
        bool main=data.ContainsKey("token-history.json"),scan=data.ContainsKey("token-history.json.scan.json");
        if(main!=scan)throw new InvalidDataException("Token缓存与进度不成对，请等待完整同步");
        if(main)
        {
            var snapshot=Json().Deserialize<TokenSnapshot>(Text(data["token-history.json"]));var checkpoint=Json().Deserialize<TokenScanCheckpoint>(Text(data["token-history.json.scan.json"]));
            if(snapshot==null||snapshot.Points==null||snapshot.ReadAt<=0||snapshot.Partial||String.IsNullOrEmpty(snapshot.ScanGeneration)||checkpoint==null||checkpoint.Version!=2||checkpoint.Generation!=snapshot.ScanGeneration||checkpoint.Files==null)throw new InvalidDataException("Token缓存尚未完整配对，请等待下一次正常同步");
            foreach(var point in snapshot.Points)if(point==null||point.Time<=0||String.IsNullOrEmpty(point.Key)||point.Input<0||point.Cached<0||point.Cached>point.Input||point.Output<0||point.Total<0)throw new InvalidDataException("Token记录无效");
        }
        foreach(string name in new[]{"daily-refresh.json","daily-refresh.json.bak"})if(data.ContainsKey(name))
        {var value=Json().Deserialize<DailyRefreshData>(Text(data[name]));if(value==null||value.Days==null||value.Approved==null)throw new InvalidDataException("每日统计无效");}
        foreach(string name in new[]{"deepseek-history.json","deepseek-history.json.bak"})if(data.ContainsKey(name))
        {RequiredRows(data[name],new[]{"Time","Balance","Currency"});var points=Json().Deserialize<List<DeepSeekPoint>>(Text(data[name]));if(points==null)throw new InvalidDataException("余额历史无效");foreach(var point in points)if(point==null||point.Time<=0||point.Balance<0||String.IsNullOrWhiteSpace(point.Currency))throw new InvalidDataException("余额记录无效");}
        foreach(string name in new[]{"daily-trends.json","daily-trends.json.bak"})if(data.ContainsKey(name))
        {RequiredRows(data[name],new[]{"Date","Source","Currency","From","Until","Input","Cached","Output","Records","ObservedSeconds","Total","Complete"});var rows=Json().Deserialize<List<TrendDay>>(Text(data[name]));if(rows==null)throw new InvalidDataException("趋势历史无效");foreach(var row in rows){DateTime day;if(row==null||!DateTime.TryParseExact(row.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day)||row.From<=0||row.Until<=row.From||row.Until-row.From>86400||row.Total<0||(row.Source!="Codex"&&row.Source!="DeepSeek")||row.Input<0||row.Output<0||row.Cached<0||row.Cached>row.Input||row.Records<0||row.ObservedSeconds<0||row.ObservedSeconds>86400)throw new InvalidDataException("趋势记录无效");}}
    }
    private string Store(Dictionary<string,byte[]> data,bool valid,string prefix)
    {
        NoLinks(BackupRoot);Directory.CreateDirectory(BackupRoot);
        string directory=Path.Combine(BackupRoot,prefix+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));Directory.CreateDirectory(directory);
        var manifest=new BackupManifest {CreatedAt=DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),DataValid=valid};
        string exe=Path.Combine(Root,"MouseBattery.exe");if(File.Exists(exe)){manifest.ApplicationHash=Hash(Read(exe));manifest.ApplicationVersion=File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm");}
        foreach(var entry in data){File.WriteAllBytes(Path.Combine(directory,entry.Key),entry.Value);manifest.Files[entry.Key]=new BackupFile {Bytes=entry.Value.Length,Sha256=Hash(entry.Value)};}
        if(valid)
        {
            var dates=new SortedSet<string>(StringComparer.Ordinal);
            if(data.ContainsKey("daily-refresh.json")){var daily=Json().Deserialize<DailyRefreshData>(Text(data["daily-refresh.json"]));manifest.DailyDates=daily.Days.Count;manifest.ApprovedIntervals=daily.Approved;foreach(string date in daily.Days.Keys)dates.Add(date);}
            if(data.ContainsKey("daily-trends.json")){var rows=Json().Deserialize<List<TrendDay>>(Text(data["daily-trends.json"]));manifest.TrendRows=rows.Count;foreach(var row in rows)dates.Add(row.Date);}
            if(data.ContainsKey("token-history.json"))manifest.TokenRecords=Json().Deserialize<TokenSnapshot>(Text(data["token-history.json"])).Points.Count;
            if(dates.Count>0){manifest.FirstDate=dates.Min;manifest.LastDate=dates.Max;}
        }
        File.WriteAllText(Path.Combine(directory,"manifest.json"),Json().Serialize(manifest),new UTF8Encoding(true));return directory;
    }
    internal string Create()
    {var data=Capture();if(data.Count==0)throw new InvalidDataException("暂无可备份数据");Validate(data);return Store(data,true,"backup-");}
    private BackupManifest Load(string directory,string expected,bool allowRaw,out Dictionary<string,byte[]> data)
    {
        NoLinks(directory);byte[] bytes=Read(Path.Combine(directory,"manifest.json"));string hash=Hash(bytes);
        if(!String.IsNullOrEmpty(expected)&&hash!=expected)throw new InvalidDataException("备份在确认后发生变化，请重新查看");
        var fields=Json().DeserializeObject(Text(bytes)) as Dictionary<string,object>;
        if(fields==null||!fields.ContainsKey("Format")||!fields.ContainsKey("DataValid")||!fields.ContainsKey("Files")||!fields.ContainsKey("CreatedAt"))throw new InvalidDataException("备份清单缺少必要字段");
        var manifest=Json().Deserialize<BackupManifest>(Text(bytes));DateTimeOffset created;
        if(manifest==null||manifest.Format!=1||manifest.Files==null||(!allowRaw&&manifest.Files.Count==0)||manifest.Files.Count>Names.Length||(!allowRaw&&!manifest.DataValid)||!DateTimeOffset.TryParse(manifest.CreatedAt,out created))throw new InvalidDataException("不支持或未完成的备份");
        data=new Dictionary<string,byte[]>(StringComparer.Ordinal);long total=0;
        foreach(var entry in manifest.Files)
        {
            if(Array.IndexOf(Names,entry.Key)<0||entry.Value==null)throw new InvalidDataException("备份包含未支持的文件名");
            byte[] value=Read(Path.Combine(directory,entry.Key));total+=value.Length;
            if(total>134217728||value.LongLength!=entry.Value.Bytes||Hash(value)!=entry.Value.Sha256)throw new InvalidDataException("备份文件缺失或校验失败："+entry.Key);
            data[entry.Key]=value;
        }
        if(!allowRaw)Validate(data);manifest.ManifestHash=hash;return manifest;
    }
    internal BackupManifest Inspect(string directory){Dictionary<string,byte[]> data;return Load(directory,null,false,out data);}
    private static void Write(string path,byte[] bytes)
    {
        NoLinks(path);string temp=path+".restore.tmp";NoLinks(temp);File.WriteAllBytes(temp,bytes);
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
    }
    private void Apply(Dictionary<string,byte[]> bytes,bool inject)
    {
        NoLinks(Root);Directory.CreateDirectory(Root);
        // A pre-restore interrupted save must never supersede the explicitly restored snapshot.
        foreach(string suffix in new[]{".tmp",".tmp.writing"}){
            string staged=Path.Combine(Root,"usage-history.json"+suffix);
            if(File.Exists(staged)){NoLinks(staged);File.Move(staged,staged+".before-restore-"+Guid.NewGuid().ToString("N"));}
        }
        foreach(string name in Names)
        {
            if(inject&&beforePublish!=null)beforePublish(name);
            string path=Path.Combine(Root,name);NoLinks(path);
            if(bytes.ContainsKey(name))Write(path,bytes[name]);else if(File.Exists(path))File.Delete(path);
        }
    }
    internal void Restore(string directory,string expected)
    {
        if(File.Exists(Journal))throw new InvalidDataException("上次恢复尚待处理，请重新启动组件");
        Dictionary<string,byte[]> selected;Load(directory,expected,false,out selected);
        var original=Capture();bool valid=original.Count>0;
        try {Validate(original);}catch(ArgumentException){valid=false;}catch(InvalidOperationException){valid=false;}catch(IOException){valid=false;}
        string previous=Store(original,valid,"before-restore-");
        var journal=new RestoreJournal {OriginalFolder=previous,ManifestHash=Hash(Read(Path.Combine(previous,"manifest.json")))};
        Write(Journal,Encoding.UTF8.GetBytes(Json().Serialize(journal)));
        try {Apply(selected,true);File.Delete(Journal);}
        catch {Apply(original,false);File.Delete(Journal);throw;}
    }
    internal bool RecoverInterrupted()
    {
        if(!File.Exists(Journal))return false;
        var request=Json().Deserialize<RestoreJournal>(Text(Read(Journal)));
        if(request==null||String.IsNullOrEmpty(request.ManifestHash)||request.ManifestHash.Length!=64||String.IsNullOrEmpty(request.OriginalFolder)||!Path.GetFullPath(request.OriginalFolder).StartsWith(BackupRoot.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("恢复记录路径无效");
        Dictionary<string,byte[]> original;Load(request.OriginalFolder,request.ManifestHash,true,out original);Apply(original,false);File.Delete(Journal);return true;
    }
    internal void RecordStatus(string text)
    {try {File.WriteAllText(Path.Combine(Root,"backup-status.txt"),DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")+" "+text,Encoding.UTF8);}catch(IOException){}catch(UnauthorizedAccessException){}}
}
