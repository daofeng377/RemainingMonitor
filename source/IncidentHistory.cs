using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal enum IncidentKind
{
    Network = 1, BatteryRead, CodexRead, DeepSeekRead, NbaRead,
    TokenStorage, DeepSeekStorage, TrendStorage, DailyStorage, SettingsStorage, PremierLeagueRead
}

internal sealed class IncidentRecord
{
    public IncidentKind Kind;
    public long Started, LastFailed, Recovered;
    public int Failures;
}

internal sealed class IncidentHistory
{
    internal const string FileName = "incident-history.json";
    private const int RetentionDays = 90;
    private const int RecordLimit = 300;
    private readonly string file;
    private readonly List<IncidentRecord> records = new List<IncidentRecord>();
    private readonly Dictionary<IncidentKind, IncidentRecord> open = new Dictionary<IncidentKind, IncidentRecord>();
    private readonly HashSet<IncidentKind> seenThisRun = new HashSet<IncidentKind>();
    private bool dirty, readBlocked, preserveUnusableFile;
    private DateTime due = DateTime.MaxValue, retryAfter = DateTime.MinValue;
    private string readNotice = "", writeNotice = "";
    internal string Notice { get { return writeNotice.Length > 0 ? writeNotice : readNotice; } }
    internal bool Pending { get { return dirty; } }
    internal int Revision { get; private set; }

    internal IncidentHistory(string path, DateTime now)
    {
        file = path;
        try
        {
            if (new FileInfo(file).Length > 262144) throw new InvalidDataException();
            var saved = new JavaScriptSerializer().Deserialize<List<IncidentRecord>>(File.ReadAllText(file));
            if (saved == null || saved.Count > RecordLimit) throw new InvalidDataException();
            var active = new HashSet<IncidentKind>();
            foreach (var item in saved)
            {
                if (item == null || !Enum.IsDefined(typeof(IncidentKind), item.Kind) ||
                    item.Failures <= 0 || item.Started <= 0 || item.LastFailed < item.Started ||
                    item.LastFailed > DateTime.MaxValue.Ticks || item.Recovered > DateTime.MaxValue.Ticks ||
                    (item.Recovered != 0 && item.Recovered < item.LastFailed) ||
                    (item.Recovered == 0 && !active.Add(item.Kind))) throw new InvalidDataException();
            }
            records.AddRange(saved);
            foreach (var item in saved) if (item.Recovered == 0) open.Add(item.Kind, item);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (InvalidDataException) { MarkUnusable(); }
        catch (ArgumentException) { MarkUnusable(); }
        catch (InvalidOperationException) { MarkUnusable(); }
        catch (OverflowException) { MarkUnusable(); }
        catch (IOException) { BlockWrites(); }
        catch (UnauthorizedAccessException) { BlockWrites(); }
        if (Prune(now)) Changed(now, true);
    }

    private void MarkUnusable()
    {
        preserveUnusableFile = true;
        readNotice = "旧的异常记录无法读取。下次保存时会保留原件。";
    }

    private void BlockWrites()
    {
        readBlocked = true;
        readNotice = "旧记录暂时无法打开。本次运行的新记录仅保存在内存，请解除文件占用后重启组件。";
    }

    internal void Observe(IncidentKind kind, bool failed, DateTime now, bool countRetry = true)
    {
        IncidentRecord item;
        bool exists = open.TryGetValue(kind, out item);
        if (failed)
        {
            bool newlyObserved = seenThisRun.Add(kind);
            if (!exists)
            {
                item = new IncidentRecord { Kind = kind, Started = now.Ticks, LastFailed = now.Ticks, Failures = 1 };
                open.Add(kind, item);
                records.Add(item);
                Prune(now);
                Changed(now, true);
            }
            else if (countRetry || newlyObserved)
            {
                if (item.Failures < Int32.MaxValue) item.Failures++;
                item.LastFailed = Math.Max(item.LastFailed, now.Ticks);
                Changed(now, newlyObserved);
            }
            return;
        }
        if (!exists) return;
        item.Recovered = Math.Max(now.Ticks, item.LastFailed);
        open.Remove(kind);
        seenThisRun.Remove(kind);
        Prune(now);
        Changed(now, true);
    }

    internal void Pause(IncidentKind kind)
    {
        if (seenThisRun.Remove(kind)) Revision++;
    }

    internal string State(IncidentRecord item)
    {
        if (item.Recovered != 0) return "已恢复";
        return seenThisRun.Contains(item.Kind) ? "待恢复" : "待复核";
    }

    internal List<IncidentRecord> Latest()
    {
        var result = new List<IncidentRecord>(records);
        result.Sort(delegate(IncidentRecord a, IncidentRecord b)
        {
            int status = (a.Recovered != 0).CompareTo(b.Recovered != 0);
            if (status != 0) return status;
            return Math.Max(b.Recovered, b.LastFailed).CompareTo(Math.Max(a.Recovered, a.LastFailed));
        });
        return result;
    }

    private bool Prune(DateTime now)
    {
        long cutoff = now.AddDays(-RetentionDays).Ticks;
        bool changed = records.RemoveAll(item => item.Recovered != 0 && item.Recovered < cutoff) > 0;
        while (records.Count > RecordLimit)
        {
            int oldest = -1;
            for (int i = 0; i < records.Count; i++)
                if (records[i].Recovered != 0 && (oldest < 0 || records[i].Recovered < records[oldest].Recovered)) oldest = i;
            if (oldest < 0) break;
            records.RemoveAt(oldest);
            changed = true;
        }
        return changed;
    }

    private void Changed(DateTime now, bool transition)
    {
        dirty = true;
        Revision++;
        DateTime next = now.AddSeconds(transition ? 1 : 60);
        if (next < due) due = next;
    }

    internal void Maintain(DateTime now)
    {
        if (dirty && (now >= due || due - now > TimeSpan.FromMinutes(1)) &&
            (now >= retryAfter || retryAfter - now > TimeSpan.FromMinutes(1))) Flush(now);
    }

    internal void Flush(DateTime now)
    {
        if (!dirty || readBlocked) return;
        Prune(now);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(records));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }
            if (File.Exists(file))
            {
                string original = preserveUnusableFile ? file + ".unreadable-" + Guid.NewGuid().ToString("N") : null;
                File.Replace(temp, file, original);
                if (original != null) readNotice = "已开始新的异常记录，无法读取的旧文件已保留。";
            }
            else if (Directory.Exists(file)) throw new IOException();
            else File.Move(temp, file);
            preserveUnusableFile = false;
            dirty = false;
            due = DateTime.MaxValue;
            retryAfter = DateTime.MinValue;
            writeNotice = "";
            Revision++;
        }
        catch (IOException) { SaveFailed(now); }
        catch (UnauthorizedAccessException) { SaveFailed(now); }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void SaveFailed(DateTime now)
    {
        if (writeNotice.Length == 0) Revision++;
        writeNotice = "异常记录暂未保存，仍可在本窗口查看。组件会稍后重试。";
        retryAfter = now.AddSeconds(60);
    }

    internal static string Title(IncidentKind kind)
    {
        switch (kind)
        {
            case IncidentKind.Network: return "网络连接";
            case IncidentKind.BatteryRead: return "鼠标电量";
            case IncidentKind.CodexRead: return "Codex 额度";
            case IncidentKind.DeepSeekRead: return "DeepSeek 余额";
            case IncidentKind.NbaRead: return "NBA 赛程";
            case IncidentKind.PremierLeagueRead: return "英超赛程";
            case IncidentKind.TokenStorage: return "Token 历史";
            case IncidentKind.DeepSeekStorage: return "DeepSeek 历史";
            case IncidentKind.TrendStorage: return "长期趋势";
            case IncidentKind.DailyStorage: return "每日统计";
            default: return "设置文件";
        }
    }

    internal static string Reason(IncidentKind kind)
    {
        switch (kind)
        {
            case IncidentKind.Network: return "Windows 报告网络不可用。";
            case IncidentKind.BatteryRead: return "鼠标已连接，Windows 未返回有效电量。";
            case IncidentKind.CodexRead: return "额度刷新未取得有效结果。";
            case IncidentKind.DeepSeekRead: return "客户端已启动，刷新未取得有效余额。";
            case IncidentKind.NbaRead:
            case IncidentKind.PremierLeagueRead: return "赛程刷新未取得有效结果。";
            default: return "运行数据读取、保存或副本写入报告异常。";
        }
    }

    internal static string Beijing(long ticks)
    {
        if (ticks <= 0) return "—";
        var utc = new DateTime(ticks, DateTimeKind.Utc);
        if (utc > DateTime.MaxValue.AddHours(-8)) return "无效时间";
        return utc.AddHours(8).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
