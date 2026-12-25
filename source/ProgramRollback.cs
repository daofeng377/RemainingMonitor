using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class RollbackRelease
{
    public string CurrentSha256 { get; set; }
    public string PreviousSha256 { get; set; }
    public string DataFormat { get; set; }
    public string PreviousBuild { get; set; }
}

internal sealed class RollbackAttempt
{
    public string Id, CurrentSha256, PreviousSha256;
}

internal sealed partial class BackupService
{
    private Dictionary<string,byte[]> CaptureProgramRollbackData()
    {
        if (File.Exists(Journal)) throw new InvalidDataException("正在等待完成上一次数据恢复，请先启动组件处理。");
        var data = Capture();
        if (!data.ContainsKey("settings.ini")) throw new InvalidDataException("设置文件缺失，无法建立完整的回退前副本。");
        bool hasX = false, hasY = false;
        foreach (string line in Text(data["settings.ini"]).Split('\n'))
        {
            int coordinate;
            if (line.StartsWith("X=", StringComparison.Ordinal)) hasX = Int32.TryParse(line.Substring(2), out coordinate);
            if (line.StartsWith("Y=", StringComparison.Ordinal)) hasY = Int32.TryParse(line.Substring(2), out coordinate);
        }
        if (!hasX || !hasY) throw new InvalidDataException("设置文件的窗口坐标未通过兼容性检查。");
        DiagnosticSchema(data);
        Validate(data);
        return data;
    }

    internal void CheckProgramRollbackData() { CaptureProgramRollbackData(); }

    internal string CreateProgramRollbackBackup()
    {
        string destination = Store(CaptureProgramRollbackData(), true, "backup-");
        string incidents = Path.Combine(Root, IncidentHistory.FileName);
        if (File.Exists(incidents))
            File.WriteAllBytes(Path.Combine(destination, IncidentHistory.FileName), Read(incidents));
        string display = Path.Combine(Root, DisplayItems.FileName);
        if (File.Exists(display))
            File.WriteAllBytes(Path.Combine(destination, DisplayItems.FileName), Read(display));
        string peripheral = Path.Combine(Root, PeripheralCache.FileName);
        if (File.Exists(peripheral))
            File.WriteAllBytes(Path.Combine(destination, PeripheralCache.FileName), Read(peripheral));
        return destination;
    }
}

internal sealed class ProgramRollback
{
    internal const string HelperName = "回退上一版.exe";
    internal const string DataFormat = "mousebattery-2026-11-19";
    internal const string KnownPreviousSha256 = InstallationDefaults.PreviousReleaseSha256;
#if PORTABLE_PREVIEW
    internal static string DefaultVault { get { return PortablePreview.DataFile("program-rollback"); } }
#else
    internal const string DefaultVault = InstallationDefaults.RollbackDirectory;
#endif
    internal static readonly uint ExitMessage = Native.RegisterWindowMessage("MouseBattery_PrepareProgramRollback_8b4e3792");
    private readonly string root, vault, previousHash;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8192 };
    internal string Installed { get { return Path.Combine(root, "MouseBattery.exe"); } }
    private string Previous { get { return Path.Combine(vault, "previous", "MouseBattery.exe"); } }
    private string Pending { get { return Path.Combine(vault, "pending.json"); } }
    internal bool Interrupted { get { return File.Exists(Pending); } }

    internal ProgramRollback(string root, string vault, string previousHash = KnownPreviousSha256)
    {
        this.root = Path.GetFullPath(root);
        this.vault = Path.GetFullPath(vault);
        this.previousHash = previousHash;
    }

    internal static string HashFile(string path)
    {
        BackupService.NoLinks(path);
        using (var file = File.OpenRead(path))
        using (var sha = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    private T Read<T>(string file)
    {
        BackupService.NoLinks(file);
        if (new FileInfo(file).Length > 8192) throw new InvalidDataException("程序回退清单无效。");
        return json.Deserialize<T>(File.ReadAllText(file, Encoding.UTF8));
    }

    private static bool IsHash(string value)
    { return value != null && System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9A-F]{64}\z"); }

    internal RollbackRelease Inspect()
    {
        var release = Read<RollbackRelease>(Path.Combine(vault, "release.json"));
        if (release == null || release.PreviousSha256 != previousHash || release.DataFormat != DataFormat || String.IsNullOrWhiteSpace(release.PreviousBuild) ||
            !IsHash(release.CurrentSha256) || release.CurrentSha256 == previousHash)
            throw new InvalidDataException("该版本组合未通过数据兼容性验证。");
        if (HashFile(Previous) != previousHash) throw new InvalidDataException("上一版程序校验不通过。");
        return release;
    }

    internal void CheckInstalled(RollbackRelease release)
    {
        string hash = HashFile(Installed);
        if (hash == previousHash) throw new InvalidDataException("目前已经是上一可用版本。");
        if (hash != release.CurrentSha256) throw new InvalidDataException("当前安装的程序与回退清单不匹配。");
    }

    internal void CheckData()
    { new BackupService(root, BackupService.DefaultRoot).CheckProgramRollbackData(); }

    private static void Replace(string file, string source, string expected)
    {
        BackupService.NoLinks(file);
        BackupService.NoLinks(source);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using (var input = File.OpenRead(source)) input.CopyTo(output);
                output.Flush(true);
            }
            if (HashFile(temp) != expected) throw new InvalidDataException("待切换的程序校验失败。");
            File.Replace(temp, file, null);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    internal bool Switch(RollbackRelease release, Func<bool> quit, Func<bool> verifyStopped, Func<string, bool> start, Action<string> publishBackup)
    {
        CheckInstalled(release);
        if (Interrupted) throw new InvalidDataException("有一笔尚未处理的程序回退。");
        if (!quit() || !verifyStopped()) throw new IOException("组件尚未完成退出，请关闭组件后重试。");
        bool replaced = false;
        string original = null;
        try
        {
            CheckInstalled(release);
            if (HashFile(Previous) != previousHash) throw new InvalidDataException("上一版程序校验不通过。");
            string id = Guid.NewGuid().ToString("N");
            string directory = Path.Combine(vault, "attempt-" + id);
            var dataBackup = new BackupService(root, Path.Combine(directory, "data"));
            publishBackup(dataBackup.CreateProgramRollbackBackup());
            original = Path.Combine(directory, "MouseBattery.exe");
            File.Copy(Installed, original);
            if (HashFile(original) != release.CurrentSha256) throw new IOException("回退前程序副本校验失败。");
            WritePending(new RollbackAttempt { Id = id, CurrentSha256 = release.CurrentSha256, PreviousSha256 = previousHash });
            if (!verifyStopped()) throw new IOException("组件已重新启动，请关闭后再操作。");
            Replace(Installed, Previous, previousHash);
            replaced = true;
        }
        catch
        {
            if (!replaced && verifyStopped() && HashFile(Installed) == release.CurrentSha256)
            {
                if (Interrupted) File.Delete(Pending);
                if (!start(Installed)) throw new IOException("回退前检查未通过，原程序也未能自动启动。请从原快捷方式启动。");
            }
            throw;
        }
        if (start(Installed))
        {
            File.Delete(Pending);
            return true;
        }
        RestoreCurrent(original, release.CurrentSha256, verifyStopped, start);
        return false;
    }

    internal void UndoInterrupted(RollbackRelease release, Func<bool> verifyStopped, Func<string, bool> start)
    {
        var attempt = Read<RollbackAttempt>(Pending);
        Guid id;
        if (attempt == null || !Guid.TryParseExact(attempt.Id, "N", out id) ||
            attempt.CurrentSha256 != release.CurrentSha256 || attempt.PreviousSha256 != previousHash)
            throw new InvalidDataException("未完成的回退清单无法核对，请保留备份。");
        string hash = HashFile(Installed);
        if (hash != release.CurrentSha256 && hash != previousHash) throw new InvalidDataException("当前程序已变化，请保留备份。");
        string original = Path.Combine(vault, "attempt-" + id.ToString("N"), "MouseBattery.exe");
        RestoreCurrent(original, release.CurrentSha256, verifyStopped, start);
    }

    private void RestoreCurrent(string original, string expected, Func<bool> verifyStopped, Func<string, bool> start)
    {
        if (!verifyStopped()) throw new IOException("原程序恢复等待组件退出。请从托盘彻底退出后，重新打开回退工具。");
        if (HashFile(original) != expected) throw new InvalidDataException("回退前程序副本校验失败，请保留备份。");
        if (HashFile(Installed) != expected) Replace(Installed, original, expected);
        if (!start(Installed)) throw new IOException("已恢复原程序文件，但未能验证窗口启动。请保留备份并重新启动组件。");
        File.Delete(Pending);
    }

    private void WritePending(RollbackAttempt attempt)
    {
        string temp = Pending + "." + attempt.Id + ".tmp";
        bool created = false;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(attempt));
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            File.Move(temp, Pending);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    internal static bool IsHelper(int pid, string root)
    {
        if (pid <= 0) return false;
        try
        {
            using (var process = Process.GetProcessById(pid))
                return !process.HasExited && String.Equals(process.MainModule.FileName, Path.Combine(root, HelperName), StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
