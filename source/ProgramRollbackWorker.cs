using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class ProgramRollbackWorker
{
    private delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint msg, IntPtr wparam,
        IntPtr lparam, uint flags, uint timeout, out IntPtr result);

    [STAThread]
    private static void Main(string[] args)
    {
        bool first;
        using (var gate = new Mutex(true, "Local\\MouseBattery_ProgramRollback_8b4e3792", out first))
        {
            if (!first)
            {
                if (args.Length > 0) Environment.ExitCode = 1;
                return;
            }
            string root = AppDomain.CurrentDomain.BaseDirectory;
            var service = new ProgramRollback(root, ProgramRollback.DefaultVault);
            if (args.Length > 0)
            {
                Environment.ExitCode = args.Length == 1 && args[0] == "--prepare-update" && PrepareUpdate(service) ? 0 : 1;
                return;
            }
            try
            {
                RollbackRelease release = service.Inspect();
                if (service.Interrupted)
                {
                    if (Confirm("上次程序切换未完成。现在恢复到切换前的程序？"))
                    {
                        if (!RequestExit(service.Installed))
                            throw new IOException("请先从托盘彻底退出余量监控，再打开本工具恢复。");
                        service.UndoInterrupted(release, () => Stopped(service.Installed), StartChecked);
                        Notify("已恢复切换前的程序，并验证窗口响应。");
                    }
                    return;
                }
                service.CheckInstalled(release);
                service.CheckData();
                if (!Confirm("将切换到 " + release.PreviousBuild + " 的上一可用版本。\r\n\r\n当前数据会先备份到 D 盘。若旧版窗口无法正常启动，工具会恢复当前程序。\r\n\r\n现在回退并重启组件？")) return;
                string backup = "";
                bool changed = service.Switch(release, () => RequestExit(service.Installed), () => Stopped(service.Installed),
                    StartChecked, path => backup = path);
                Notify((changed ? "已切回上一版，并验证窗口响应。" : "上一版启动检查未通过，已恢复原程序并验证窗口响应。") +
                    "\r\n回退前数据副本：\r\n" + backup);
            }
            catch (Exception error)
            {
                Notify("程序回退未完成。\r\n" + error.Message, MessageBoxIcon.Warning);
            }
        }
    }

    private static bool PrepareUpdate(ProgramRollback service)
    {
        try
        {
            return !service.Interrupted && ProgramRollback.HashFile(service.Installed) == ProgramRollback.KnownPreviousSha256 &&
                RequestExit(service.Installed);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool Confirm(string prompt)
    {
        return MessageBox.Show(prompt, "回退上一版", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private static void Notify(string text, MessageBoxIcon icon = MessageBoxIcon.Information)
    { MessageBox.Show(text, "回退上一版", MessageBoxButtons.OK, icon); }

    private static Process FindWidget(string exe)
    {
        Process match = null;
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            bool keep = false;
            try
            {
                if (!process.HasExited && String.Equals(process.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    if (match != null)
                    {
                        match.Dispose();
                        throw new IOException("发现多个组件进程，请退出后重试。");
                    }
                    match = process;
                    keep = true;
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception)
            {
                if (!process.HasExited && process.SessionId == Process.GetCurrentProcess().SessionId)
                {
                    if (match != null) match.Dispose();
                    throw new IOException("无法确认组件是否退出，请以平常启动组件的账户运行。");
                }
            }
            finally { if (!keep) process.Dispose(); }
        }
        return match;
    }

    private static bool Stopped(string exe)
    { using (Process process = FindWidget(exe)) return process == null; }

    private static bool RequestExit(string exe)
    {
        using (Process process = FindWidget(exe))
        {
            if (process == null) return true;
            IntPtr window = WidgetWindow(process.Id);
            if (window == IntPtr.Zero) return false;
            using (Process self = Process.GetCurrentProcess())
                if (!Native.PostMessage(window, ProgramRollback.ExitMessage, new IntPtr(self.Id), IntPtr.Zero)) return false;
            return process.WaitForExit(20000);
        }
    }

    internal static IntPtr WidgetWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr unused)
        {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != (uint)pid) return true;
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            if (!name.ToString().StartsWith("WindowsForms10.", StringComparison.Ordinal)) return true;
            name.Clear();
            GetWindowText(window, name, name.Capacity);
            if (name.ToString() != Program.DisplayName) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    internal static bool StartChecked(string exe)
    {
        Process started = null;
        bool good = false;
        try
        {
            started = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            });
            if (started == null) return false;
            var watch = Stopwatch.StartNew();
            long since = -1;
            while (!started.HasExited && watch.ElapsedMilliseconds < 12000)
            {
                IntPtr window = WidgetWindow(started.Id);
                IntPtr result;
                if (window != IntPtr.Zero && SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 400, out result) != IntPtr.Zero)
                {
                    if (since < 0) since = watch.ElapsedMilliseconds;
                    if (watch.ElapsedMilliseconds - since >= 2000) { good = true; return true; }
                }
                else since = -1;
                Thread.Sleep(200);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally
        {
            if (started != null)
            {
                using (started)
                {
                    if (!good && !started.HasExited)
                    {
                        started.Kill();
                        started.WaitForExit(5000);
                    }
                }
            }
        }
        return false;
    }
}
