using System;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("余量监控")]
[assembly: System.Reflection.AssemblyDescription("桌面额度、余额与电量监控")]
[assembly: System.Reflection.AssemblyProduct("余量监控")]

internal static class Program
{
    internal const string DisplayName = "余量监控";
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "--probe")
        {
            BatteryReading reading = DeviceBattery.Read();
            string report = reading.Report();
            if (args.Length > 1) File.WriteAllText(args[1], report, Encoding.UTF8);
            Environment.ExitCode = reading.Level.HasValue ? 0 : 2;
            return;
        }
        if (args.Length > 1 && args[0] == "--assets")
        {
            Directory.CreateDirectory(args[1]);
            Drawing.WriteAppIcon(Path.Combine(args[1], "MouseBattery.ico"));
            using (Bitmap app=Drawing.RenderAppIcon(256)) app.Save(Path.Combine(args[1],"app-icon.png"),ImageFormat.Png);
            using (Bitmap bitmap = new Bitmap(800, 320))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.ScaleTransform(2, 2);
                Drawing.PaintBadge(graphics, 86, false, false, true, CodexUsageReader.LoadCache(), "Codex 剩余用量", DateTime.Now, "蓝牙已连接");
                bitmap.Save(Path.Combine(args[1], "preview.png"), ImageFormat.Png);
            }
            return;
        }
        bool created;
        bool restoring=args.Length>0&&args[0]=="--restore-backup";
        if(restoring)
        {
            int previous;
            if(args.Length!=6||args[2]!="--manifest"||args[4]!="--wait-pid"||!Int32.TryParse(args[5],out previous)||previous<=0||previous==Process.GetCurrentProcess().Id)
            {MessageBox.Show("恢复启动参数无效，未修改数据。",DisplayName);return;}
            try {using(var old=Process.GetProcessById(previous))if(!old.WaitForExit(15000)){MessageBox.Show("原组件尚未退出，恢复未执行。",DisplayName);return;}}
            catch(ArgumentException) { }
        }
        using (Mutex mutex = new Mutex(true, InstallationDefaults.ProgramMutex, out created))
        {
            if (!created)
            {
                if(restoring){MessageBox.Show("组件仍在运行，恢复未执行。",DisplayName);return;}
                Native.PostMessage(Native.HWND_BROADCAST, Native.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            StartupTrace.Current=new StartupTrace(AppDomain.CurrentDomain.BaseDirectory);
            StartupTrace.Current.Start(args);
            var backups=new BackupService(AppDomain.CurrentDomain.BaseDirectory,BackupService.DefaultRoot);
            try
            {
                if(backups.RecoverInterrupted())backups.RecordStatus("已恢复上次中断前的数据。");
                if(restoring){backups.Restore(args[1],args[3]);backups.RecordStatus("恢复完成，恢复前数据已自动备份。");}
            }
            catch(Exception error)
            {
                MessageBox.Show("数据恢复未完成："+error.Message+"\r\n请保留备份目录。",DisplayName,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                if(File.Exists(Path.Combine(backups.Root,"restore-journal.json")))return;
            }
            if(WelcomeFlow.Start())Application.Run(new BatteryWidget());
            StartupTrace.Current.Expected("正常退出");
        }
    }
}

internal static class Native
{
    internal static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
    internal static readonly uint ShowMessage = RegisterWindowMessage(InstallationDefaults.ShowWindowMessage);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screenDc, ref Point position, ref Size size, IntPtr sourceDc, ref Point sourcePosition, uint key, ref BlendFunction blend, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(IntPtr window, int index, int value);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal uint HeaderSize;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, ImageSize;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant, FirstColor;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        internal byte Operation, Flags, ConstantAlpha, AlphaFormat;
    }

    internal static void PresentLayered(IntPtr window, Bitmap bitmap, Point location)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr sourceDc = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            if (screenDc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            sourceDc = CreateCompatibleDC(screenDc);
            if (sourceDc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            BitmapInfo info = new BitmapInfo();
            info.HeaderSize = 40;
            info.Width = bitmap.Width;
            info.Height = -bitmap.Height;
            info.Planes = 1;
            info.BitCount = 32;
            IntPtr pixels;
            dib = CreateDIBSection(screenDc, ref info, 0, out pixels, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            BitmapData data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row = new byte[bitmap.Width * 4];
                for (int y = 0; y < bitmap.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    Marshal.Copy(row, 0, IntPtr.Add(pixels, y * row.Length), row.Length);
                }
            }
            finally { bitmap.UnlockBits(data); }
            previous = SelectObject(sourceDc, dib);
            Point sourcePosition = Point.Empty;
            Size size = bitmap.Size;
            BlendFunction blend = new BlendFunction();
            blend.ConstantAlpha = 255;
            blend.AlphaFormat = 1;
            if (!UpdateLayeredWindow(window, screenDc, ref location, ref size, sourceDc, ref sourcePosition, 0, ref blend, 2))
            {
                int error = Marshal.GetLastWin32Error();
                uint key, flags; byte alpha;
                // Form.Opacity/SetLayeredWindowAttributes blocks per-pixel updates until
                // WS_EX_LAYERED is reset. Recover only this known conflict, once.
                if (error == 87 && GetLayeredWindowAttributes(window, out key, out alpha, out flags))
                {
                    int style = GetWindowLong(window, -20);
                    SetWindowLong(window, -20, style & ~0x00080000);
                    SetWindowLong(window, -20, style | 0x00080000);
                    if (UpdateLayeredWindow(window, screenDc, ref location, ref size, sourceDc, ref sourcePosition, 0, ref blend, 2)) return;
                    error = Marshal.GetLastWin32Error();
                }
                throw new System.ComponentModel.Win32Exception(error);
            }
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(sourceDc, previous);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (sourceDc != IntPtr.Zero) DeleteDC(sourceDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    internal static readonly uint TaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");

    [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarList { }

    [ComImport, Guid("56FDF342-FD6D-11D0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
        void ActivateTab(IntPtr window);
        void SetActiveAlt(IntPtr window);
    }

    internal static bool IsTopmost(IntPtr window)
    { return (GetWindowLong(window,-20)&0x00000008)!=0; }

    internal static bool SetTaskbarVisible(IntPtr window, bool visible)
    {
        object shell = null;
        try
        {
            shell = new TaskbarList();
            ITaskbarList taskbar = (ITaskbarList)shell;
            taskbar.HrInit();
            if (visible) taskbar.AddTab(window);
            else taskbar.DeleteTab(window);
            return true;
        }
        catch (COMException) { return false; }
        catch (NotImplementedException) { return false; }
        finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
    }

    [DllImport("cfgmgr32.dll")] internal static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] internal static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] internal static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] internal static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] internal static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref uint length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        internal Guid Format;
        internal uint Id;
        internal PropertyKey(string format, uint id) { Format = new Guid(format); Id = id; }
    }
}

internal sealed class BatteryReading
{
    internal int? Level;
    internal bool? Connected;
    internal bool Charging;
    internal bool Present;
    internal string DeviceId;
    internal string Error;
    internal DateTime QueriedAt = DateTime.Now;
    internal string Report()
    {
        return "Device: " + DeviceBattery.DeviceName + "\r\nBattery: " + (Level.HasValue ? Level.Value + "%" : "unknown")
            + "\r\nConnected: " + (Connected.HasValue ? Connected.Value.ToString() : "unknown")
            + "\r\nCharging: " + Charging + "\r\nPresent: " + Present
            + "\r\nQuery: " + QueriedAt.ToString("yyyy-MM-dd HH:mm:ss zzz")
            + "\r\nDeviceId: " + (DeviceId ?? "") + "\r\nError: " + (Error ?? "") + "\r\n";
    }
}

internal static class DeviceBattery
{
    internal const string DeviceName = InstallationDefaults.MouseName;
    private const string DeviceAddress = InstallationDefaults.MouseAddress;
    private static string cachedId = InstallationDefaults.MouseInstance;
    private const string BatteryKey = "104EA319-6EE2-4701-BD47-8DDBF425BBE5";


    internal static BatteryReading Read()
    {
        BatteryReading reading = new BatteryReading();
        if (String.IsNullOrEmpty(DeviceAddress)) return reading;
        try
        {
            uint node;
            if (Native.CM_Locate_DevNodeW(out node, cachedId, 0) != 0)
            {
                string found = FindDevice();
                if (found != null) cachedId = found;
                if (Native.CM_Locate_DevNodeW(out node, cachedId, 0) != 0)
                {
                    reading.Error = "设备未连接或未向 Windows 提供电量";
                    return reading;
                }
            }
            reading.Present = true;
            reading.DeviceId = cachedId;
            uint type;
            reading.Level=WindowsPeripherals.DecodeBatteryValue(node);
            PopulateConnection(node, reading);
            byte[] value = ReadProperty(node, BatteryKey, 3, out type);
            if (value != null && type == 17 && value.Length > 0) reading.Charging = value[0] != 0;
            if (!reading.Level.HasValue) reading.Error = "Windows 暂无电量记录";
        }
        catch (Exception ex) { reading.Error = ex.Message; }
        return reading;
    }

    internal static bool? ConnectionFromStatus(uint status, uint problem)
    {
        if ((status & 0x02000000) != 0 || problem != 0 || (status & 0x00000400) != 0) return false;
        return (status & 0x00000008) != 0 ? (bool?)true : null;
    }

    private static void PopulateConnection(uint node, BatteryReading reading)
    {
        uint status, problem;
        if (Native.CM_Get_DevNode_Status(out status, out problem, node, 0) == 0)
            reading.Connected = ConnectionFromStatus(status, problem);
    }

    internal static BatteryReading ReadConnection()
    {
        BatteryReading result = new BatteryReading();
        if (String.IsNullOrEmpty(DeviceAddress)) return result;
        try
        {
            uint node;
            if (Native.CM_Locate_DevNodeW(out node, cachedId, 0) != 0) return result;
            result.Present = true;
            PopulateConnection(node, result);
        }
        catch (Exception ex) { result.Error = ex.Message; }
        return result;
    }

    private static byte[] ReadProperty(uint node, string guid, uint id, out uint type)
    {
        Native.PropertyKey key = new Native.PropertyKey(guid, id);
        byte[] buffer = new byte[64];
        uint size = (uint)buffer.Length;
        uint result = Native.CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0);
        if (result != 0 || size == 0 || size > buffer.Length) return null;
        byte[] value = new byte[size];
        Array.Copy(buffer, value, (int)size);
        return value;
    }

    private static string FindDevice()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint size;
            const uint presentOnBus=0x100|0x01;
            if (Native.CM_Get_Device_ID_List_SizeW(out size, "BTHLE", presentOnBus) != 0 || size == 0 || size > 1048576) return null;
            char[] buffer = new char[size];
            if (Native.CM_Get_Device_ID_ListW("BTHLE", buffer, size, presentOnBus) != 0) continue;
            foreach (string id in new string(buffer).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (id.StartsWith("BTHLE\\DEV_", StringComparison.OrdinalIgnoreCase)
                    && id.IndexOf(DeviceAddress, StringComparison.OrdinalIgnoreCase) >= 0) return id;
            }
            return null;
        }
        return null;
    }
}

internal sealed class UsageWindow
{
    public int WindowDurationMins;
    public double RemainingPercent;
    public long? ResetsAt;

    public UsageWindow() { }

    internal string PercentText()
    {
        return Math.Round(RemainingPercent, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    internal string ResetText(bool weekly)
    {
        if (!HasResetTime) return "--";
        try
        {
            DateTime reset = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ResetsAt.Value).ToLocalTime();
            return reset.ToString(weekly ? "M月d日" : "HH:mm", CultureInfo.InvariantCulture);
        }
        catch { return "--"; }
    }

    private bool HasResetTime { get { return ResetsAt > 0 && ResetsAt <= 253402300799L; } }

    internal string ResetCountdown(long now)
    {
        if (!HasResetTime) return "重置";
        long seconds = ResetsAt.Value - now;
        if (seconds <= 0) return "待更新";
        if (seconds < 60) return "即将重置";
        if (seconds < 3600) return (seconds / 60) + " 分后重置";
        if (seconds < 86400) return "约 " + ((seconds + 1800) / 3600) + " 小时后重置";
        return "约 " + ((seconds + 43200) / 86400) + " 天后重置";
    }

    internal bool ResetPassed(long previous,long now)
    {
        return HasResetTime && (previous < ResetsAt.Value) != (now < ResetsAt.Value);
    }
}

internal sealed class UsageSnapshot
{
    public UsageWindow FiveHour;
    public UsageWindow Weekly;
    public long QueriedAt;
    [ScriptIgnore] public bool Unavailable;

    public UsageSnapshot() { }

    internal static string PercentText(UsageWindow window)
    {
        return window == null ? "--%" : window.PercentText();
    }
}

internal sealed class CodexUsageReader : IDisposable
{
    private readonly object sync = new object();
    private Process activeProcess;
    private bool disposed;
    private static readonly string CacheFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "usage-cache.json");

    private static string FindCodex()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        string newest = null;
        DateTime newestTime = DateTime.MinValue;
        if (Directory.Exists(root))
        {
            foreach (string directory in Directory.GetDirectories(root))
            {
                string candidate = Path.Combine(directory, "codex.exe");
                if (File.Exists(candidate) && File.GetLastWriteTimeUtc(candidate) > newestTime)
                {
                    newest = candidate;
                    newestTime = File.GetLastWriteTimeUtc(candidate);
                }
            }
        }
        if (newest != null) return newest;
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim().Trim('"'), "codex.exe");
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch { }
        }
        throw new FileNotFoundException("未找到已安装的 Codex。");
    }

    internal UsageSnapshot Read(){return ReadCore(null);}
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Size,Load;
        internal ulong Total,Free,PageTotal,PageFree,VirtualTotal,VirtualFree,Extended;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus value);
    internal static bool AllowReuse(uint load,ulong free,long workingSet)
    {
        return load<80&&free>=2147483648UL&&workingSet<160L*1024*1024;
    }
    private static bool HasRoom(Process child)
    {
        try{
            var memory=new MemoryStatus{Size=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
            child.Refresh();
            return !child.HasExited&&GlobalMemoryStatusEx(ref memory)&&AllowReuse(memory.Load,memory.Free,child.WorkingSet64);
        }catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return false;}
    }
    private DateTime lastRead,nextMemoryCheck;
    internal void MaintainPortable(DateTime now)
    {
        Process release;
        lock(sync){
            if(!idlePortable||now<nextMemoryCheck)return;
            nextMemoryCheck=now.AddSeconds(5);
            if(now-lastRead<TimeSpan.FromMinutes(2)&&HasRoom(activeProcess))return;
            release=activeProcess;activeProcess=null;idlePortable=false;
        }
        StopReader(release,true);
    }
    private bool idlePortable;
    private long sessionStamp;
    private int requestBase;
    private string sessionExe;
    private static long LoginStamp()
    {
        // Metadata only. Never read the credentials or include them in the cache.
        string home=Environment.GetEnvironmentVariable("CODEX_HOME");
        if(String.IsNullOrEmpty(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        return File.GetLastWriteTimeUtc(Path.Combine(home,"auth.json")).Ticks;
    }
    internal UsageSnapshot ReadPortable(Action<string> identify)
    {
        if(!PortableQuota.Live||identify==null)throw new InvalidOperationException();
        try{return ReadCore(identify);}
        catch{CancelCurrent();throw;}
    }
    private UsageSnapshot ReadCore(Action<string> identify)
    {
        bool portable=identify!=null;
        string exe=portable?PortableQuota.Locate():FindCodex();
        if(exe==null)throw new FileNotFoundException();
        long stamp=portable?LoginStamp():0;
        Process process=null;
        int offset=0;
        if(portable){
            lock(sync){
                if(disposed||SourceReadContext.Stopped)throw new OperationCanceledException();
                if(idlePortable){
                    bool reuse=stamp==sessionStamp&&exe==sessionExe&&HasRoom(activeProcess);
                    if(reuse){
                        process=activeProcess;idlePortable=false;
                        offset=requestBase+=4;
                    }
                }
            }
            if(process==null)CancelCurrent();
        }
        bool reused=process!=null,keep=false;
        if(!reused){
            process = new Process();
            process.StartInfo = new ProcessStartInfo(exe, "app-server --listen stdio:// -c analytics.enabled=false");
            process.StartInfo.WorkingDirectory = portable?PortablePreview.DataDirectory:AppDomain.CurrentDomain.BaseDirectory;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
            process.StartInfo.RedirectStandardInput = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
        }
        bool started = reused;
        try
        {
            if(!reused){
                lock (sync)
                {
                    if (disposed||SourceReadContext.Stopped) throw new ObjectDisposedException("CodexUsageReader");
                    if (!process.Start()) throw new IOException("无法启动用量读取。");
                    started = true;
                    activeProcess = process;requestBase=0;
                }
                process.BeginErrorReadLine();
                process.StandardInput.AutoFlush = true;
                process.StandardInput.WriteLine("{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"mouse_battery_widget\",\"title\":\"Mouse Battery Widget\",\"version\":\"1.0\"}}}");
            }else{
                process.StandardInput.WriteLine("{\"method\":\"account/read\",\"id\":"+(offset+3)+",\"params\":{\"refreshToken\":false}}");
            }
            var elapsed=Stopwatch.StartNew();
            bool initialized = reused;
            string identity=null;
            UsageSnapshot response=null;
            int expected=reused?3:1;
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            while (true)
            {
                int remaining = 25000-(int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0) throw new TimeoutException("用量读取超时。");
                var lineTask = process.StandardOutput.ReadLineAsync();
                if (!lineTask.Wait(remaining)) throw new TimeoutException("用量读取超时。");
                string line = lineTask.Result;
                if (line == null) throw new IOException("用量读取已中断。");
                Dictionary<string, object> reply = serializer.DeserializeObject(line) as Dictionary<string, object>;
                object idValue;
                if (reply == null || !reply.TryGetValue("id", out idValue) || idValue == null) continue;
                int id;
                if (!int.TryParse(Convert.ToString(idValue, CultureInfo.InvariantCulture), out id)) continue;
                if(portable){
                    if(id!=offset+expected||reply.ContainsKey("method"))continue;
                    id=expected;
                }
                if(portable&&id==4&&reply.ContainsKey("error"))identify(null);
                if (reply.ContainsKey("error")) throw new IOException("读取失败，请确认 Codex 已登录且网络正常。");
                if(SourceReadContext.Stopped)throw new OperationCanceledException();
                if (id == 1 && !initialized)
                {
                    initialized = true;
                    process.StandardInput.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
                    expected=portable?3:2;
                    process.StandardInput.WriteLine(portable?"{\"method\":\"account/read\",\"id\":3,\"params\":{\"refreshToken\":false}}":"{\"method\":\"account/rateLimits/read\",\"id\":"+(offset+2)+",\"params\":{}}");
                }
                else if(portable&&(id==3||id==4)){
                    string key=PortableQuota.Identity(ObjectAt(ObjectAt(reply,"result"),"account"));
                    if(id==4){
                        if(identity!=key||stamp!=LoginStamp()){identify(null);throw new InvalidDataException();}
                        keep=identity!=null&&HasRoom(process);
                        return response;
                    }
                    identity=key;identify(key);expected=2;
                    process.StandardInput.WriteLine("{\"method\":\"account/rateLimits/read\",\"id\":"+(offset+2)+",\"params\":{}}");
                }
                else if(portable&&id==2){
                    response=Parse(line,true);expected=4;
                    process.StandardInput.WriteLine("{\"method\":\"account/read\",\"id\":"+(offset+4)+",\"params\":{\"refreshToken\":false}}");
                }
                else if (id == 2 && initialized) return Parse(line);
            }
        }
        finally
        {
            lock(sync){
                keep=keep&&!disposed&&!SourceReadContext.Stopped&&activeProcess==process;
                if(keep){idlePortable=true;lastRead=DateTime.UtcNow;sessionStamp=stamp;sessionExe=exe;}
                else if(activeProcess==process)activeProcess=null;
            }
            if(!keep){
                if(started)StopReader(process,false);
                else process.Dispose();
            }
        }
    }
    private static void StopReader(Process child,bool immediate)
    {
        try{
            if(!immediate){
                try{child.StandardInput.Close();}catch{}
                if(child.WaitForExit(2000))return;
            }
            if(!child.HasExited)child.Kill();
            if(!immediate)child.WaitForExit(2000);
        }catch{}finally{child.Dispose();}
    }

    private static Dictionary<string, object> ObjectAt(Dictionary<string, object> value, string key)
    {
        object found;
        return value != null && value.TryGetValue(key, out found) ? found as Dictionary<string, object> : null;
    }

    internal static UsageSnapshot Parse(string json){return Parse(json,false);}
    internal static UsageSnapshot Parse(string json,bool strict)
    {
        Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        Dictionary<string, object> result = ObjectAt(root, "result");
        Dictionary<string, object> map = ObjectAt(result, "rateLimitsByLimitId");
        Dictionary<string, object> bucket = ObjectAt(map, "codex") ?? (strict&&map!=null&&map.Count>0?null:ObjectAt(result, "rateLimits"));
        if (bucket == null) throw new InvalidDataException("暂无 Codex 用量数据。");
        object bucketId;
        if(strict&&bucket.TryGetValue("limitId",out bucketId)&&bucketId!=null&&Convert.ToString(bucketId)!="codex")throw new InvalidDataException();
        UsageSnapshot snapshot = new UsageSnapshot();
        foreach (string key in new string[] { "primary", "secondary" })
        {
            Dictionary<string, object> window = ObjectAt(bucket, key);
            if (window == null) continue;
            object durationValue, usedValue, resetValue;
            int duration;
            double used;
            if (!window.TryGetValue("windowDurationMins", out durationValue) || durationValue == null
                || !int.TryParse(Convert.ToString(durationValue, CultureInfo.InvariantCulture), out duration)) continue;
            if (duration != 300 && duration != 10080) continue;
            if (!window.TryGetValue("usedPercent", out usedValue) || usedValue == null
                || !double.TryParse(Convert.ToString(usedValue, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out used)
                || double.IsNaN(used) || double.IsInfinity(used)) continue;
            if(strict&&(usedValue is bool||used<0||used>100))continue;
            UsageWindow parsed = new UsageWindow();
            parsed.WindowDurationMins = duration;
            parsed.RemainingPercent = Math.Max(0, Math.Min(100, 100 - used));
            long reset;
            if (window.TryGetValue("resetsAt", out resetValue) && resetValue != null
                && long.TryParse(Convert.ToString(resetValue, CultureInfo.InvariantCulture), out reset) && reset > 0) parsed.ResetsAt = reset;
            if (duration == 300) snapshot.FiveHour = parsed;
            else snapshot.Weekly = parsed;
        }
        if (snapshot.FiveHour == null && snapshot.Weekly == null) throw new InvalidDataException("暂无这两栏用量数据。");
        snapshot.QueriedAt = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        return snapshot;
    }

    internal static UsageSnapshot LoadCache()
    {
        try
        {
            UsageSnapshot cached = new JavaScriptSerializer().Deserialize<UsageSnapshot>(File.ReadAllText(CacheFile, Encoding.UTF8));
            if (cached == null || !DataStatusText.ValidTime(DataStatusText.UnixSeconds(cached.QueriedAt),DateTimeOffset.UtcNow)) return null;
            if (!ValidWindow(cached.FiveHour, 300)) cached.FiveHour = null;
            if (!ValidWindow(cached.Weekly, 10080)) cached.Weekly = null;
            return cached.FiveHour == null && cached.Weekly == null ? null : cached;
        }
        catch { return null; }
    }

    private static bool ValidWindow(UsageWindow value, int duration)
    {
        return value != null && value.WindowDurationMins == duration && !double.IsNaN(value.RemainingPercent)
            && !double.IsInfinity(value.RemainingPercent) && value.RemainingPercent >= 0 && value.RemainingPercent <= 100;
    }

    internal static void SaveCache(UsageSnapshot snapshot)
    {
        try { File.WriteAllText(CacheFile, new JavaScriptSerializer().Serialize(snapshot), Encoding.UTF8); }
        catch { }
    }

    internal void CancelCurrent()
    {
        // Close only the private stdio reader this widget started. Never touch the user's client.
        Process child;
        bool idle;
        lock(sync){child=activeProcess;activeProcess=null;idle=idlePortable;idlePortable=false;}
        if(child==null)return;
        if(idle)StopReader(child,true);
        else try{if(!child.HasExited)child.Kill();}catch{}
    }

    public void Dispose()
    {
        lock(sync)disposed=true;
        CancelCurrent();
    }
}

internal static class Drawing
{
    internal static Color Accent(int? level, bool offline)
    {
        if (offline || !level.HasValue) return Color.FromArgb(142, 153, 171);
        if (level.Value >= 80) return Color.FromArgb(37, 181, 125);
        if (level.Value >= 50) return Color.FromArgb(245, 208, 46);
        if (level.Value >= 20) return Color.FromArgb(242, 144, 42);
        return Color.FromArgb(235, 82, 95);
    }

    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void MouseGlyph(Graphics g, Color accent, float x, float y, float scale)
    {
        GraphicsState saved = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(scale, scale);
        using (GraphicsPath mouse = Rounded(new RectangleF(0, 0, 26, 36), 12))
        using (SolidBrush fill = new SolidBrush(Color.FromArgb(24, accent)))
        using (Pen border = new Pen(accent, 2))
        {
            g.FillPath(fill, mouse);
            g.DrawPath(border, mouse);
            g.DrawLine(border, 13, 1, 13, 15);
            using (GraphicsPath wheel = Rounded(new RectangleF(10.5f, 6, 5, 8), 2))
            using (SolidBrush wheelBrush = new SolidBrush(accent)) g.FillPath(wheelBrush, wheel);
        }
        g.Restore(saved);
    }

    internal const float ExpandedBatteryNumberLeft = 50;

    private static void PaintBatteryReading(Graphics g, int? level, Color color, PeripheralGlyph glyph,
        float numberLeft, float centerY, float numberSize, float unitSize)
    {
        using (var number = Typography.Number(numberSize))
        using (var unit = Typography.Latin(unitSize))
        using (var text = new GraphicsPath())
        using (var reference = new GraphicsPath())
        using (var percent = new GraphicsPath())
        using (var format = new StringFormat(StringFormat.GenericTypographic))
        using (var brush = new SolidBrush(color))
        {
            text.AddString(level.HasValue ? level.Value.ToString(CultureInfo.InvariantCulture) : "—",
                number.FontFamily, (int)number.Style, number.Size, PointF.Empty, format);
            RectangleF textBounds = text.GetBounds();
            float glyphHeight = textBounds.Height;
            if (!level.HasValue)
            {
                reference.AddString("0", number.FontFamily, (int)number.Style, number.Size, PointF.Empty, format);
                glyphHeight = reference.GetBounds().Height;
            }
            float right = numberLeft - numberSize * .15f;
            PeripheralGlyphs.Paint(g, glyph, color, right - PeripheralGlyphs.Width(glyph, glyphHeight),
                centerY - glyphHeight / 2, glyphHeight);

            GraphicsState position = g.Save();
            g.TranslateTransform(numberLeft - textBounds.Left, centerY - textBounds.Top - textBounds.Height / 2);
            g.FillPath(brush, text);
            g.Restore(position);
            if (!level.HasValue) return;

            percent.AddString("%", unit.FontFamily, (int)unit.Style, unit.Size, PointF.Empty, format);
            RectangleF unitBounds = percent.GetBounds();
            position = g.Save();
            g.TranslateTransform(numberLeft + textBounds.Width + 3 - unitBounds.Left,
                centerY + textBounds.Height / 2 - unitBounds.Bottom);
            g.FillPath(brush, percent);
            g.Restore(position);
        }
    }

    internal static string DateText(DateTime date)
    {
        return date.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
    }

    internal static string WeekdayText(DateTime date)
    {
        return date.ToString("dddd", CultureInfo.GetCultureInfo("zh-CN"));
    }

    internal static double RemainingOpacity(double? remaining)
    {
        if (!remaining.HasValue) return 1.0;
        double visiblePercent = Math.Round(Math.Max(0, Math.Min(100, remaining.Value)), MidpointRounding.AwayFromZero);
        if (visiblePercent >= 80) return 0.6;
        if (visiblePercent >= 50) return 0.7;
        if (visiblePercent >= 20) return 0.8;
        return 0.9;
    }

    internal static double ColorOpacity(double overallOpacity)
    {
        return Math.Min(1.0, Math.Max(0, overallOpacity) + 0.20);
    }

    internal static void PaintBadge(Graphics g, int? level, bool offline, bool charging, bool dark, UsageSnapshot usage, string usageCaption, DateTime displayedDate, string mouseStatus)
    {
        for (int group = 0; group < 4; group++)
        {
            PaintBadgeLayer(g, level, offline, dark, usage, usageCaption, displayedDate, mouseStatus, group, false);
            if (group > 0) PaintBadgeLayer(g, level, offline, dark, usage, usageCaption, displayedDate, mouseStatus, group, true);
        }
    }

    internal static Bitmap RenderBadge(Size size, float scale, double overallOpacity, int? level, bool offline, bool charging, bool dark,
        UsageSnapshot usage, string usageCaption, DateTime displayedDate, string mouseStatus,
        double mouseOpacity, double fiveHourOpacity, double weeklyOpacity,bool dateWithRecommendation=false)
    {
        Bitmap result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        try
        {
            double[] opacities = new double[] { overallOpacity, mouseOpacity, fiveHourOpacity, weeklyOpacity };
            for (int group = 0; group < opacities.Length; group++)
            {
                for (int kind = 0; kind < (group == 0 ? 1 : 2); kind++)
                {
                    bool colors = kind == 1;
                    // Some companion layers contain no drawing for the current data; skip
                    // their full-size allocation and composite pass entirely.
                    if(group==0 && colors)continue;
                    if(group==1 && colors!=level.HasValue)continue;
                    if(group>=2 && colors)
                    {
                        UsageWindow row=group==2?(usage==null?null:usage.FiveHour):(usage==null?null:usage.Weekly);
                        if(row==null)continue;
                    }
                    Rectangle area=LayerArea(group,size,scale);
                    // A show or DPI transition can briefly expose only the left part of the panel.
                    if(area.Width<=0 || area.Height<=0)continue;
                    using (Bitmap layer = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb))
                    {
                        using (Graphics g = Graphics.FromImage(layer))
                        using (var transform = new Matrix(scale,0,0,scale,-area.Left,-area.Top))
                        {
                            g.Clear(Color.Transparent);
                            g.Transform = transform;
                            PaintBadgeLayer(g, level, offline, dark, usage, usageCaption, displayedDate, mouseStatus, group, colors,dateWithRecommendation);
                        }
                        double opacity=colors?ColorOpacity(opacities[group]):group==0?VisualStyle.ReadingSurfaceOpacity(opacities[group],dark):VisualStyle.ReadingTextOpacity(opacities[group]);
                        CompositeLayer(result, layer, opacity, area);
                    }
                }
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    // Badge layers only touch their own logical band; compositing the rest is wasted work.
    internal static Rectangle LayerArea(int group,Size size,float scale)
    {
        float x=0,y=0,width=400,height=205;
        if(group==1){width=180;height=85;}
        else if(group==2 || group==3)
        {
            var region=RectangleF.Inflate(WidgetLayout.Quota(group==3),1,1);
            x=region.X;y=region.Y;width=region.Width;height=region.Height;
        }
        int left=(int)Math.Floor(x*scale),top=(int)Math.Floor(y*scale);
        int right=(int)Math.Ceiling((x+width)*scale)+1,bottom=(int)Math.Ceiling((y+height)*scale)+1;
        left=Math.Max(0,Math.Min(size.Width,left));top=Math.Max(0,Math.Min(size.Height,top));
        right=Math.Max(left,Math.Min(size.Width,right));bottom=Math.Max(top,Math.Min(size.Height,bottom));
        return Rectangle.FromLTRB(left,top,right,bottom);
    }
    private static void CompositeLayer(Bitmap result, Bitmap layer, double opacity, Rectangle area)
    {
        opacity = Math.Max(0, Math.Min(1, opacity));
        BitmapData resultData = result.LockBits(area, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            BitmapData layerData = layer.LockBits(new Rectangle(0,0,layer.Width,layer.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int rowBytes = area.Width * 4;
                byte[] resultRow = new byte[rowBytes];
                byte[] layerRow = new byte[rowBytes];
                for (int y = 0; y < area.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(resultData.Scan0, y * resultData.Stride), resultRow, 0, rowBytes);
                    Marshal.Copy(IntPtr.Add(layerData.Scan0, y * layerData.Stride), layerRow, 0, rowBytes);
                    for (int x = 0; x < rowBytes; x += 4)
                    {
                        // Each foreground shape replaces the covered background.
                        // Its own target opacity is independent of every other indicator.
                        double uncovered = 1 - layerRow[x + 3] / 255.0;
                        for (int channel = 0; channel < 4; channel++)
                            resultRow[x + channel] = (byte)Math.Round(resultRow[x + channel] * uncovered + layerRow[x + channel] * opacity);
                    }
                    Marshal.Copy(resultRow, 0, IntPtr.Add(resultData.Scan0, y * resultData.Stride), rowBytes);
                }
            }
            finally { layer.UnlockBits(layerData); }
        }
        finally { result.UnlockBits(resultData); }
    }

    internal static void PaintBadgeLayer(Graphics g, int? level, bool offline, bool dark, UsageSnapshot usage, string usageCaption, DateTime displayedDate, string mouseStatus, int group, bool colors,bool dateWithRecommendation=false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color primary = dark ? Color.FromArgb(233, 237, 244) : Color.FromArgb(35, 43, 56);
        Color secondary = VisualStyle.SecondaryText(dark);
        Color accent = VisualStyle.ReadingAccent(offline ? (dark ? Color.FromArgb(202, 202, 202) : Color.FromArgb(96, 96, 96)) : Accent(level, false),dark);
        if (group == 0 && !colors)
        {
            VisualStyle.Panel(g,new RectangleF(.5f,.5f,399,199),16,dark,1,false,true);
            foreach(var frame in WidgetLayout.ClassicFrames(dateWithRecommendation))VisualStyle.Section(g,frame,dark);
            ChinaDateDrawing.PaintCard(g,WidgetLayout.DateBounds(true,dateWithRecommendation),displayedDate,dark);
            DashboardDrawing.Header(g,dark,usageCaption);
        }
        if(group==1 && colors==level.HasValue)
        {
            bool status=!String.IsNullOrEmpty(mouseStatus)&&mouseStatus!="Windows 电量记录";
            PaintBatteryReading(g,level,accent,PeripheralGlyph.Mouse,ExpandedBatteryNumberLeft,status?32:40,level==100?39:41,15);
            if(status)
            {
                using(var font=Typography.Text(9.5f))
                using(var ink=new SolidBrush(accent))
                using(var format=new StringFormat {Alignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                    g.DrawString(mouseStatus,font,ink,new RectangleF(17,53,118,16),format);
            }
        }
        if(group==2 || group==3)
            DashboardDrawing.Quota(g,usage==null?null:group==3?usage.Weekly:usage.FiveHour,group==3,dark,colors,usage==null||usage.Unavailable);
    }

    internal static void PaintPeripheralCell(Graphics g,RectangleF cell,int count,int? level,Color color,PeripheralGlyph glyph)
    {
        bool main=cell.Top==WidgetLayout.BatteryFrame.Top;
        float size=count==1?43:main?34:count==2?15:count==3?13:11;
        float height=count==1?32:main?25:count==2?14:11;
        if(glyph==PeripheralGlyph.Keyboard)height*=.73f;
        if(glyph==PeripheralGlyph.Gamepad)height*=.83f;
        float icon=PeripheralGlyphs.Width(glyph,height);
        float gap=icon==0?0:main?6:3;
        string digits=level.HasValue?level.Value.ToString(CultureInfo.InvariantCulture):"—";
        using(var font=Typography.Number(size))
        using(var unit=Typography.Text(main?size*.41f:size*.78f))
        using(var format=new StringFormat(StringFormat.GenericTypographic))
        using(var brush=new SolidBrush(color))
        {
            format.FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.NoClip;
            format.LineAlignment=StringAlignment.Center;
            float w=g.MeasureString(digits,font,PointF.Empty,format).Width;
            float total=icon+gap+w+(level.HasValue?g.MeasureString("%",unit,PointF.Empty,format).Width:0);
            float scale=Math.Min(1,(cell.Width-(main?12:3))/total);
            var state=g.Save();
            try
            {
                g.SetClip(cell,CombineMode.Intersect);
                g.TranslateTransform(cell.Left+cell.Width/2,cell.Top+cell.Height/2);
                g.ScaleTransform(scale,scale);
                float x=-total/2;
                PeripheralGlyphs.Paint(g,glyph,color,x,-height/2,height);
                x+=icon+gap;
                g.DrawString(digits,font,brush,new PointF(x,-.7f),format);
                if(level.HasValue)g.DrawString("%",unit,brush,new PointF(x+w,main?size*.17f:.7f),format);
            }
            finally{g.Restore(state);}
        }
    }

    internal static void PaintBatteryCard(Graphics g, RectangleF card, int? level, Color color, PeripheralGlyph glyph)
    {
        const float numberSize = 23;
        const float rowInset = 10;
        float numberLeft = card.Left + rowInset;
        if (glyph != PeripheralGlyph.Unknown) numberLeft += PeripheralGlyphs.Width(glyph, 18) + 4;
        PaintBatteryReading(g, level, color, glyph, numberLeft, card.Top + 35, numberSize, 11);
    }

    internal static void PaintFitValue(Graphics g, string value, Font font, Brush ink, RectangleF bounds, StringAlignment alignment,
        StringAlignment lineAlignment=StringAlignment.Near, bool typographic=false)
    {
        using (var format=typographic ? (StringFormat)StringFormat.GenericTypographic.Clone() : new StringFormat())
        {
            format.Alignment=alignment;
            format.LineAlignment=lineAlignment;
            format.FormatFlags=(format.FormatFlags & ~StringFormatFlags.LineLimit) | StringFormatFlags.NoWrap;
            float width=g.MeasureString(value,font,PointF.Empty,format).Width;
            float fit=width>bounds.Width?bounds.Width/width:1;
            var saved=g.Save();
            try
            {
                g.TranslateTransform(bounds.Left,bounds.Top);
                g.ScaleTransform(fit,1);
                g.DrawString(value,font,ink,new RectangleF(0,0,bounds.Width/fit,bounds.Height),format);
            }
            finally { g.Restore(saved); }
        }
    }


    internal static Icon FromBitmap(Bitmap bitmap)
    {
        IntPtr handle = bitmap.GetHicon();
        try { using (Icon original = Icon.FromHandle(handle)) return (Icon)original.Clone(); }
        finally { Native.DestroyIcon(handle); }
    }

    private static byte[] ReadAppIconData()
    {
        using (Stream source = typeof(Drawing).Assembly.GetManifestResourceStream("RemainingMonitor.AppIcon.ico"))
        {
            if (source == null) throw new InvalidOperationException("Missing application icon resource.");
            using (var buffer = new MemoryStream()) { source.CopyTo(buffer); return buffer.ToArray(); }
        }
    }

    internal static Bitmap RenderAppIcon(int size)
    {
        using (var stream = new MemoryStream(ReadAppIconData(), false))
        using (var icon = new Icon(stream, size, size))
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.DrawIcon(icon, new Rectangle(0, 0, size, size));
            }
            return bitmap;
        }
    }
    internal static Icon CreateAppIcon()
    {
        using (var stream = new MemoryStream(ReadAppIconData(), false))
        using (var icon = new Icon(stream, 64, 64)) return (Icon)icon.Clone();
    }
    internal static void WriteAppIcon(string path)
    { File.WriteAllBytes(path, ReadAppIconData()); }

    internal static Icon CreateTrayIcon(int? level, bool offline)
    {
        using (Bitmap bitmap = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(bitmap))
        using (Font font = Typography.Number(21))
        using (SolidBrush brush = new SolidBrush(Accent(level, offline)))
        using (StringFormat format = new StringFormat())
        {
            g.Clear(Color.Transparent);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            format.Alignment = StringAlignment.Center;
            format.LineAlignment = StringAlignment.Center;
            g.DrawString(level.HasValue ? level.Value.ToString() : "?", font, brush, new RectangleF(0, 0, 32, 32), format);
            return FromBitmap(bitmap);
        }
    }
}

internal sealed class OpacityRule
{
    internal readonly string Key;
    internal readonly string Label;
    internal bool Automatic = true;
    internal int FixedPercent = 100;
    internal readonly ToolStripMenuItem Menu;
    internal readonly ToolStripMenuItem Info = new ToolStripMenuItem();
    internal readonly ToolStripMenuItem AutomaticItem = new ToolStripMenuItem("随本项剩余量自动调整");

    internal OpacityRule(string key, string label)
    {
        Key = key;
        Label = label;
        Menu = new ToolStripMenuItem(label);
    }

    internal double Resolve(double? remaining)
    {
        return Automatic ? Drawing.RemainingOpacity(remaining) : FixedPercent / 100.0;
    }

    internal void LoadLine(string line)
    {
        bool flag;
        int value;
        string autoPrefix = Key + "AutomaticOpacity=";
        string fixedPrefix = Key + "FixedOpacity=";
        if (line.StartsWith(autoPrefix) && bool.TryParse(line.Substring(autoPrefix.Length), out flag)) Automatic = flag;
        if (line.StartsWith(fixedPrefix) && int.TryParse(line.Substring(fixedPrefix.Length), out value)
            && (value == 10 || value == 30 || value == 50 || value == 60 || value == 70 || value == 80 || value == 90 || value == 100)) FixedPercent = value;
    }

    internal string SaveText()
    {
        return Key + "AutomaticOpacity=" + Automatic + "\r\n" + Key + "FixedOpacity=" + FixedPercent + "\r\n";
    }

    internal void UpdateMenu(double opacity)
    {
        Info.Text = "普通 " + (int)Math.Round(opacity * 100) + "% · 彩色 "
            + (int)Math.Round(Drawing.ColorOpacity(opacity) * 100) + "%";
        AutomaticItem.Checked = Automatic;
        foreach (ToolStripItem item in Menu.DropDownItems)
        {
            ToolStripMenuItem choice = item as ToolStripMenuItem;
            if (choice != null && choice.Tag is int) choice.Checked = !Automatic && (int)choice.Tag == FixedPercent;
        }
    }
}

internal sealed partial class BatteryWidget : Form
{
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    private readonly ToolTip tip = new ToolTip { Active = false };
    private readonly ToolTip hoverTip = new ToolTip { ShowAlways = true };
    private readonly System.Windows.Forms.Timer hoverTipTimer = new System.Windows.Forms.Timer();
    private readonly List<WidgetTarget> sportsBadges = new List<WidgetTarget>(5);
    private bool hoverTipShown;
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
    private readonly ToolStripMenuItem cornerMenu = new ToolStripMenuItem("自定义布局");
    private readonly Dictionary<int, CornerLayoutChoice> cornerLayouts = new Dictionary<int, CornerLayoutChoice>();
    private int grabbedStripItem = -1;
    private CornerSnapGuide cornerSnapGuide;
    private Rectangle cornerGuideBounds;
    private DockCorner cornerGuideCorner;
    private readonly Font menuFont=Typography.Dialog(9.5f);
    private ToolStripItem reviewItem;
    private readonly ToolStripMenuItem statusItem = new ToolStripMenuItem();
    private readonly ToolStripMenuItem usageStatusItem = new ToolStripMenuItem();
    private readonly CodexUsageReader usageReader = new CodexUsageReader();
    private readonly Func<DesktopClientState> readDesktopClients;
    private UsageSnapshot usage = PortableQuota.Sample ? PortablePreview.ExampleUsage() : null;
    private readonly DataSourceScheduler sourceScheduler;
    private readonly ScheduledDataSource<LeagueSnapshot> sportsSource;
    private LeagueSnapshot sports { get { return sportsSource.Current; } }
    internal bool SportsRefreshBusy { get { return sportsSource.IsBusy || (footballSportsSource!=null && footballSportsSource.IsBusy); } }
    // Selection is the only switch for monitoring. Folding, dragging, and temporary
    // full-screen avoidance never change the user's choices.
    private bool Watching(DisplayItem item) { return widgetVisible && displayItems.Shows(item); }
    private bool WatchQuota {get {return widgetVisible && displayItems.HasCodex;}}
    private bool WatchBalance {get {return Watching(DisplayItem.DeepSeek);}}
    private bool WatchMouse {get {return Watching(DisplayItem.Battery);}}
    private bool WatchSports {get {return Watching(DisplayItem.Nba);}}
        private RefreshTargets AllRecoveryTargets {get{return modules.Targets(false);}}
    private DesktopClientState SelectedClients()
    {
        bool codex=WatchQuota, balance=WatchBalance;
        if(!codex&&!balance)return new DesktopClientState();
        var clients=readDesktopClients==null?DesktopClients.ReadSelected(codex,balance):readDesktopClients();
        return new DesktopClientState {GptOpen=codex&&clients.GptOpen,DeepSeekOpen=balance&&clients.DeepSeekOpen};
    }
    private int ActiveQuotaSeconds(UsageSnapshot data)
    {
        return adaptive.UsageSeconds(data,UsageHistory.Now(),Watching(DisplayItem.FiveHour),Watching(DisplayItem.Week));
    }
    private void SelectSources(DisplayItems previous,bool wasVisible)
    {
        if(alerts!=null&&!widgetVisible){alerts.Queue.Clear();CloseAlert();}
        bool initial=previous==null;
        Func<DisplayItem,bool> was=item=>!initial&&wasVisible&&previous.Shows(item);
        if(initial||was(DisplayItem.Nba)!=WatchSports)
        {
            sportsSource.SetVisible(WatchSports);
            if(footballSportsSource!=null)footballSportsSource.SetVisible(WatchSports);
            if(!WatchSports)
            {
                sportsDetail=null;sportsBadges.Clear();
                if(incidentHistory!=null){incidentHistory.Pause(IncidentKind.NbaRead);incidentHistory.Pause(IncidentKind.PremierLeagueRead);}
            }
        }
        if(initial||was(DisplayItem.Battery)!=WatchMouse)
        {
            mouseSignal.Pause(null);
            nextBatteryRefresh=nextConnectionRefresh=WatchMouse?DateTime.MinValue:DateTime.MaxValue;
            if(!WatchMouse)
            {
                adaptive.Battery.Pause();batteryNeedsRefresh=true;batteryFailures=0;
                batteryLife.Observe(BatteryLifeStore.MouseKey,null,false,0);
                if(incidentHistory!=null)incidentHistory.Pause(IncidentKind.BatteryRead);
            }
            // A hidden mouse must not leave an old percentage in the notification area.
            tray.Icon=Icon;tray.Text=Text;
            if(trayImage!=null){trayImage.Dispose();trayImage=null;}
        }
        if(initial || was(DisplayItem.FiveHour)!=Watching(DisplayItem.FiveHour) || was(DisplayItem.Week)!=Watching(DisplayItem.Week))
        {
            if(!initial)
            {
                Interlocked.Increment(ref usageEpoch);
                if(quotaRead!=null)quotaRead.Cancel();
                usageReader.CancelCurrent();
            }
            if(!Watching(DisplayItem.FiveHour))adaptive.Five.Pause();
            if(!Watching(DisplayItem.Week))adaptive.Week.Pause();
            if(!WatchQuota)
            {
                gptOpen=false;
                if(incidentHistory!=null)incidentHistory.Pause(IncidentKind.CodexRead);
            }
            else if(usage==null&&!PortablePreview.Active)usage=CodexUsageReader.LoadCache();
            usageCached=!PortablePreview.Active&&usage!=null;usageError=null;usageFailures=0;
            if(PortableQuota.Live){usage=null;DetachLog();}
            nextUsageRefresh=WatchQuota?DateTime.MinValue:DateTime.MaxValue;
            nextDesktopCheck=DateTime.MinValue;
        }
        if(initial||was(DisplayItem.DeepSeek)!=WatchBalance)
        {
            if(!initial){Interlocked.Increment(ref deepSeekEpoch);if(balanceRead!=null)balanceRead.Cancel();}
            if(!WatchBalance)
            {
                deepSeekOpen=false;adaptive.DeepSeek.Pause();
                if(incidentHistory!=null)incidentHistory.Pause(IncidentKind.DeepSeekRead);
            }
            if(deepSeek!=null)deepSeek.Waiting=true;
            nextDeepSeekRefresh=WatchBalance?DateTime.MinValue:DateTime.MaxValue;
            nextDesktopCheck=DateTime.MinValue;
        }
        if(!initial&&wasVisible!=widgetVisible)
        {
            PauseBatterySignals();
            peripheralGeneration++;nextPeripheral=widgetVisible?DateTime.MinValue:DateTime.MaxValue;
        }
        recovery.Pending&=AllRecoveryTargets;
        if(recovery.Pending==RefreshTargets.None)recovery.DueUtc=DateTime.MaxValue;
        if(!initial)
        {
            ClearHoverTarget();hoveredFrame=RectangleF.Empty;highlightedHistoryBar=-1;weeklyResetScroll=0;
            ClearViewFeedback();NormalizeHistory();
            RefreshHealth(DateTime.UtcNow);
            if(pollingEnabled&&!PortablePreview.Active){WriteClientStatus();SaveAdaptive();}
        }
    }
    private bool gptOpen,deepSeekOpen;
    private DateTime nextDesktopCheck=DateTime.MinValue,nextDeepSeekRefresh=DateTime.MinValue,desktopStateChangedAt=DateTime.MinValue;
    private DeepSeekBalance deepSeek;
    private bool deepSeekBusy;
    private CancellationTokenSource balanceRead,quotaRead;
    private bool usageCached;
    private bool usageBusy;
    private string usageError;
    private readonly RefreshRecovery recovery=new RefreshRecovery();
    private DateTimeOffset? batteryUpdated;
    private bool batteryNeedsRefresh=true,suspended,dataStatusOpen,networkUnavailable,networkEventsSubscribed;
    private int networkNotice,usageEpoch,deepSeekEpoch,batteryFailures;
    private readonly UsageHistory history = new UsageHistory();
    private QuotaForecast forecast;
    private UsageSnapshot forecastSource;
    private DisplayItems forecastSelection;
    private long forecastMinute;
    private readonly DeepSeekHistory deepSeekHistory = new DeepSeekHistory();
    private readonly DailyTrends trends=new DailyTrends();
    private readonly TokenHistoryReader tokenReader=new TokenHistoryReader();
    private TokenSnapshot tokens;
    private readonly AdaptiveRefresh adaptive=new AdaptiveRefresh();
    private bool refreshPromptOpen;
    private int highlightedHistoryBar=-1,historyPage,weeklyResetScroll;
    private bool historyCollapsed;
    private long quotaCountdownCheckedAt;
    private readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer hoverRenderTimer = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer feedbackTimer = new System.Windows.Forms.Timer();
    private WidgetTarget hoverTarget;
    private RectangleF hoveredFrame;
    private string viewFeedback="";
    private DateTime nextHistoryRender=DateTime.MinValue;
    private bool dockEnabled = true, dockExpanded, dockRight = true, chartWeekly, chartDeepSeek;
    private DateTime collapsedSince=DateTime.MinValue,hiddenSince=DateTime.MinValue,lastWorkingSetTrim=DateTime.MinValue;
    private bool hoverExpand = true, expansionLocked, dragCandidate, compactClickPending;
    private bool settingsOpen,widgetVisible=true,hoverSuppressed;
    private string settingsError="";
    private readonly string displayItemsFile=PortablePreview.DataFile(DisplayItems.FileName);
    private DisplayItems displayItems;
    private readonly string peripheralFile=PortablePreview.DataFile(PeripheralCache.FileName);
    private readonly BatteryLifeStore batteryLife = new BatteryLifeStore(PortablePreview.DataFile(BatteryLifeStore.FileName));
    private readonly Func<ICollection<string>, PeripheralInventory> scanPeripherals;
    private Dictionary<string, PeripheralReading> peripherals = new Dictionary<string, PeripheralReading>(StringComparer.Ordinal);
    private DateTime nextPeripheral=DateTime.MinValue;
    private DateTime nextHeadset=DateTime.MaxValue;
    private bool peripheralBusy;
    private int peripheralGeneration;
    private Dictionary<string, PeripheralCache> writtenPeripherals = new Dictionary<string, PeripheralCache>(StringComparer.Ordinal);
    private readonly IncidentHistory incidentHistory;
    private DateTime healthStartedUtc=DateTime.UtcNow,healthQuietUntilUtc=DateTime.UtcNow.AddSeconds(60),healthCheckedUtc=DateTime.UtcNow;
    private DateTime healthUsageQuietUntilUtc=DateTime.MinValue,healthDeepSeekQuietUntilUtc=DateTime.MinValue;
    private WidgetHealthState health=WidgetHealthState.Normal;
    internal const int HoverExpandMilliseconds = 1000;
    internal const int HoverCollapseMilliseconds = 800;
    private int dockY, dockX;
    private bool dockTop, dockBottom, dockFree;
    private DockCorner dockCorner;
    private Rectangle dockArea;
    private string displayDevice="";
    private DateTime displayReflowAt=DateTime.MaxValue;
    private readonly System.Windows.Forms.Timer fullscreenTimer = new System.Windows.Forms.Timer { Interval = 250 };
    private bool fullscreenAutoHide = true, fullscreenHidden;
    private DateTime clickCollapseAt = DateTime.MaxValue;
    private DateTime hoverSince = DateTime.MinValue, leaveSince = DateTime.MinValue;
    internal const int UsageRefreshSeconds = 30;
    internal const int ConnectionRefreshSeconds = 10;
    private DateTime nextConnectionRefresh = DateTime.MinValue;
    private DateTime nextUsageRefresh = DateTime.MinValue;
    private DateTime nextBatteryRefresh = DateTime.MinValue;
    private DateTime calendarDate = DateTime.MinValue;
    private CatPlayback catPlayback;
    private int usageFailures;
    private readonly ToolStripMenuItem topItem = new ToolStripMenuItem("窗口置顶");
    private readonly ToolStripMenuItem visibleItem = new ToolStripMenuItem("显示组件");
    private readonly ToolStripMenuItem lockItem = new ToolStripMenuItem("锁定位置");
    private readonly ToolStripMenuItem resetPositionItem = new ToolStripMenuItem("恢复位置");
    private readonly ToolStripMenuItem expansionMenu = new ToolStripMenuItem("展开方式");
    private readonly ToolStripMenuItem hoverExpandItem = new ToolStripMenuItem("悬停展开");
    private readonly ToolStripMenuItem clickExpandItem = new ToolStripMenuItem("点击展开");
    private readonly ToolStripMenuItem lockExpandItem = new ToolStripMenuItem("展开锁定");
    private readonly ToolStripMenuItem opacityMenu = new ToolStripMenuItem("不透明度");
    private readonly ToolStripMenuItem backgroundOpacityMenu = new ToolStripMenuItem("背景与日期");
    private readonly OpacityRule mouseOpacityRule = new OpacityRule("Mouse", "鼠标电量");
    private readonly OpacityRule fiveHourOpacityRule = new OpacityRule("FiveHour", "5 小时额度");
    private readonly OpacityRule weeklyOpacityRule = new OpacityRule("Weekly", "1 周额度");
    private readonly ToolStripMenuItem opacityInfo = new ToolStripMenuItem();
    private readonly ToolStripMenuItem automaticOpacityItem = new ToolStripMenuItem("背景随鼠标电量调整");
    private readonly ToolStripMenuItem themeMenu = new ToolStripMenuItem("外观模式");
    private readonly ToolStripMenuItem nightItem = new ToolStripMenuItem("黑夜模式");
    private readonly ToolStripMenuItem dayItem = new ToolStripMenuItem("白天模式");
    private readonly ToolStripMenuItem systemThemeItem = new ToolStripMenuItem("跟随系统");
    private readonly string settingsFile = PortablePreview.DataFile("settings.ini");
    private BatteryReading reading = new BatteryReading();
    private int? lastLevel;
    private bool dark;
    private bool automaticOpacity = true;
    private int fixedOpacity = 100;
    private string themeMode = "Dark";
    private bool? renderedDark;
    private bool positionLocked = true;
    private bool dragging;
    private Point dragStart;
    private Rectangle originalDragBounds;
    private float originalDragScale;
    private PointF dragGrip;
    private DisplayArea[] dragDisplays;
    private bool restoring;
    private bool closePromptOpen;
    private bool explicitExitRequested;
    private int versionRollbackPid;
    private float scale = 1;
    private Icon trayImage;
    private bool appearanceReady;
    private readonly bool pollingEnabled;
    private IntPtr lastPresentedHandle;
    private Size lastPresentedSize;
    private double overallOpacity = 1.0;
    private double mouseOpacity = 1.0, fiveHourOpacity = 1.0, weeklyOpacity = 1.0;
    private bool taskbarCollapsed;

    internal BatteryWidget(bool startPolling=true, Func<ICollection<string>, PeripheralInventory> readPeripherals=null,
        Func<DateTimeOffset, LeagueSnapshot> readSports=null, Func<DateTimeOffset, LeagueSnapshot> readFootball=null,
        Func<DesktopClientState> readClients=null)
    {
        scanPeripherals = readPeripherals ?? WindowsPeripherals.Scan;
        readDesktopClients = readClients;
        pollingEnabled=startPolling;
        displayItems=DisplayItems.Load(displayItemsFile);
        if (displayItems.Devices.Length > 0)
        {
            writtenPeripherals = PeripheralCacheFile.Load(peripheralFile);
            foreach (var item in displayItems.Devices)
            {
                string key = displayItems.DeviceKey(item);
                PeripheralCache last;
                writtenPeripherals.TryGetValue(key, out last);
                peripherals.Add(key, PeripheralReading.Describe(null, key, last, DateTime.UtcNow));
            }
        }
        if (PortablePreview.Active)
        {
            lastLevel = 84;
            reading = new BatteryReading { Present = true, Connected = true, Level = lastLevel };
            batteryNeedsRefresh = false;
            if(PortableQuota.Sample)PortablePreview.ExampleHistory(history,usage);
        }
        else
        {
            if(startPolling) incidentHistory=new IncidentHistory(PortablePreview.DataFile(IncidentHistory.FileName),DateTime.UtcNow);
        }
        sourceScheduler = new DataSourceScheduler(recovery, PostSourceCompletion, ApplyAppearance);
        if(SportsLeague.Dual)
        {
            sportsOptions=SportsOptions.Load(settingsFile);
            sportsRoster=new SportsRoster(PortablePreview.DataFile("sports-roster.json"));
        }
        if (SportsLeague.Active.IsFootball)
        {
            var provider = new PremierLeagueDataSource(incidentHistory, readSports,cacheFile:SportsCacheFile(true));
            sportsSource = sourceScheduler.Register(RefreshTargets.PremierLeague, true, provider, provider.Record,WatchSports?provider.LoadRecent():null);
        }
        else
        {
            var provider = new NbaDataSource(incidentHistory,readSports,
                sportsRoster==null?null:sportsRoster.Preferred(false,sportsOptions.NbaTeam),SportsCacheFile(false));
            bool enabled=sportsOptions==null||sportsOptions.NbaEnabled;
            sportsSource = sourceScheduler.Register(RefreshTargets.Nba, true, provider, provider.Record,enabled&&WatchSports?provider.LoadRecent():null);
            if(!enabled)sportsSource.Configure(provider,false);
        }
        if (SportsLeague.Dual)
        {
            var provider = new PremierLeagueDataSource(incidentHistory,readFootball,sportsRoster.Preferred(true,sportsOptions.FootballTeam),SportsCacheFile(true));
            footballSportsSource = sourceScheduler.Register(RefreshTargets.PremierLeague,true,provider,provider.Record,sportsOptions.FootballEnabled&&WatchSports?provider.LoadRecent():null);
            if(!sportsOptions.FootballEnabled)footballSportsSource.Configure(provider,false);
        }
        Text = PortablePreview.Active ? PortablePreview.Name : Program.DisplayName;
        AccessibleName = Text + "桌面组件";
        menu.Font=menuFont;
        trayMenu.Font=menuFont;
        AccessibleDescription = PortablePreview.Active ? "包含示例和已添加的外设。右键打开显示项目。" :
            "显示鼠标电量、Codex 剩余额度、DeepSeek 余额、日期和 " + (SportsLeague.Dual?"NBA 与英超赛程":SportsLeague.Active.ScheduleName) + "；双击刷新，右键可锁定或解锁位置。";
        usageCached = !PortablePreview.Active && usage != null;
        tokens=tokenReader.Snapshot;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        DoubleBuffered = false;
        TopMost = false;
        AutoScaleMode = AutoScaleMode.None;
        using (Graphics g = CreateGraphics()) scale = Math.Max(1, g.DpiX / 96f);
        ClientSize = new Size((int)Math.Round(400 * scale), (int)Math.Round(160 * scale));
        Icon = Drawing.CreateAppIcon();
        ApplyRegion();
        LoadSettings();
        RegisterModules();SelectSources(null,false);
        if(!PortablePreview.Active)
        {
            var clients=SelectedClients();gptOpen=clients.GptOpen;deepSeekOpen=clients.DeepSeekOpen;
            if(WatchBalance)trends.Observe(deepSeekHistory);
        }
        chartDeepSeek=!gptOpen&&deepSeekOpen;
        NormalizeHistory();
        ReadTheme();

        statusItem.Enabled = false;
        usageStatusItem.Enabled = false;
        menu.Items.Add("立即刷新", null, delegate { RefreshAll(); });
        if (PortablePreview.Active)
        {
            menu.Items.Add("显示项目…",null,delegate { OpenPreviewItems(); });
            connectQuota=new ToolStripMenuItem("接入本机 Codex 额度…"){Checked=PortableQuota.Live};
            connectQuota.Click+=delegate{TogglePortableQuota();};
            menu.Items.Add(connectQuota);
            legacyHistory=new ToolStripMenuItem("启用消耗记录…"){Visible=PortableQuota.Live&&!PortableQuota.Recording};
            legacyHistory.Click+=delegate{EnableLegacyHistory();};menu.Items.Add(legacyHistory);
            menu.Items.Add("反馈问题…",null,delegate { OpenFeedback(CurrentProblem()); });
            menu.Items.Add("数据来源说明…",null,delegate { OpenDataStatus(); });
        }
        else
        {
            reviewItem=menu.Items.Add("刷新建议…", null, delegate { ReviewDailyRefresh(true); });
            menu.Items.Add("长期趋势…", null, delegate { OpenDailyTrends(); });
        }
        menu.Items.Add(new ToolStripSeparator());
        hoverExpandItem.Click += delegate { SetExpansionMode(true); };
        clickExpandItem.Click += delegate { SetExpansionMode(false); };
        lockExpandItem.Click += delegate { LockExpansion(); };
        expansionMenu.DropDownItems.Add(hoverExpandItem);
        expansionMenu.DropDownItems.Add(clickExpandItem);
        expansionMenu.DropDownItems.Add(lockExpandItem);
        UpdateExpansionMenu();
        if(!PortablePreview.Active)SetupAlerts(startPolling);
        menu.Items.Add(expansionMenu);
        CreateAppearanceMenus();
        topItem.CheckOnClick = true;
        topItem.Checked = TopMost;
        topItem.CheckedChanged += delegate
        {
            TopMost=topItem.Checked;
            if(IsHandleCreated && Visible)FullscreenVisibility.SetLayer(Handle,topItem.Checked);
            SaveSettings();
        };
        lockItem.Checked = positionLocked;
        lockItem.ShortcutKeys = Keys.Control | Keys.L;
        lockItem.Click += delegate { SetPositionLocked(!positionLocked); };
        menu.Items.Add(lockItem);
        menu.Items.Add(topItem);
        menu.Items.Add(cornerMenu);
        cornerMenu.DropDownOpening += delegate { UpdateCornerMenu(); };
        // A child is needed for the opening event on a newly created submenu.
        cornerMenu.DropDownItems.Add(new ToolStripMenuItem());
        cornerMenu.Available = false;
        ((ToolStripDropDownMenu)cornerMenu.DropDown).ShowCheckMargin = true;
        Cursor = positionLocked ? Cursors.Default : Cursors.SizeAll;
        menu.Items.Add(new ToolStripSeparator());
        visibleItem.CheckOnClick = true;
        visibleItem.Checked = widgetVisible;
        visibleItem.CheckedChanged += delegate { if (!restoring) SetWidgetVisibility(visibleItem.Checked); };
        resetPositionItem.Enabled = !positionLocked;
        resetPositionItem.Click += delegate { if (!positionLocked) { DefaultPosition(); InitializeDock(); SaveSettings(); ShowWidget(); } };
        menu.Items.Add("设置…",null,delegate { OpenSettings(); });
        menu.Items.Add("收起到托盘", null, delegate { MinimizeToTray(); });
        ContextMenuStrip = menu;
        menu.Opening += delegate
        {
            CloseCalendar();
            CloseStripItems();CancelStripSorting();
            if(reviewItem!=null)reviewItem.Available=WatchMouse||WatchQuota||WatchBalance;
            cornerMenu.Available = dockEnabled && dockCorner != DockCorner.None && displayItems.CompactItems.Length >= 2;
            ClearHoverTarget();
            ApplyAppearance();
        };
        menu.Closed += delegate { hoverSince = leaveSince = DateTime.MinValue; };

        tip.InitialDelay = 900;
        tip.ReshowDelay = 300;
        tip.AutoPopDelay = 8000;
        hoverTipTimer.Interval = 500;
        hoverTipTimer.Tick += delegate { hoverTipTimer.Stop(); ShowHoverTip(); };
        trayMenu.Items.Add("显示组件", null, delegate { ShowWidget(); });
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("彻底退出", null, delegate { ExitWidget(); });
        trayMenu.Opening += delegate { CloseCalendar();ClearHoverTarget();ApplyAppearance(); };
        trayMenu.Closed += delegate { hoverSince = leaveSince = DateTime.MinValue; };
        tray.ContextMenuStrip = trayMenu;
        tray.Text = Text;
        tray.DoubleClick += delegate { ShowWidget(); };
        tray.Visible = true;
        timer.Interval = 1000;
        timer.Tick += delegate { PollTick(); };
        if(startPolling)
        {
            timer.Start();
            if (!PortablePreview.Active)
            {
                DateTime now=DateTime.UtcNow;
                ObserveNetworkIncident(now);
                ObserveStorageIncidents(now);
                try {NetworkChange.NetworkAvailabilityChanged+=NetworkAvailabilityChanged;NetworkChange.NetworkAddressChanged+=NetworkAddressChanged;networkEventsSubscribed=true;}
                catch(NetworkInformationException) { }
            }
        }
        MouseDown += WidgetMouseDown;
        MouseMove += WidgetMouseMove;
        MouseLeave += delegate { hoverRenderTimer.Stop(); bool redraw=hoverTarget.Action!=WidgetAction.None||!hoveredFrame.IsEmpty;ClearHoverTarget();if(highlightedHistoryBar>=0){highlightedHistoryBar=-1;weeklyResetScroll=0;if(chartWeekly)ResizeHistoryView();redraw=true;}if(redraw)RenderWidget(); };
        MouseWheel += delegate(object sender,MouseEventArgs e) { if(ScrollSports(e)||historyCollapsed)return; if(PortableQuota.Recording){ScrollPortable(e);return;} if(chartWeekly && !chartDeepSeek && highlightedHistoryBar>=0) { int lines=WeeklyView.Create(history,tokens,usage,UsageHistory.Now()).ResetLines(highlightedHistoryBar).Count; weeklyResetScroll=Math.Max(0,Math.Min(Math.Max(0,lines-2),weeklyResetScroll+(e.Delta<0?2:-2))); RenderWidget(); } };
        MouseUp += WidgetMouseUp;
        MouseCaptureChanged += delegate
        {
            if (Capture) return;
            sportsScrollGrab=float.NaN;
            if (stripDragFrom>=0) {CancelStripDrag();RenderWidget();return;}
            if (dragging) { CancelWidgetDrag(); RenderWidget(); }
            else dragCandidate = compactClickPending = false;
        };
        MouseDoubleClick += WidgetMouseDoubleClick;
        KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (dataStatusOpen) return;
            if (e.KeyCode == Keys.F5) RefreshAll();
            else if (e.KeyCode == Keys.Escape)
            {
                if (CalendarOpen) CloseCalendar();
                else if (StripMenuOpen) CloseStripItems();
                else if (CancelStripSorting()) { }
                else if (sportsDetail!=null) { sportsDetail=null;ClearHoverTarget();RenderWidget(); }
                else if (dragging) { CancelWidgetDrag(); RenderWidget(); }
                else if (dockExpanded && !expansionLocked) DismissPanel();
                else return;
                e.Handled = e.SuppressKeyPress = true;
            }
        };
        Deactivate += delegate { if (!IsDisposed && IsHandleCreated) BeginInvoke((MethodInvoker)HandleDeactivation); };
        fullscreenTimer.Tick += delegate
        {
            RefreshFullscreenVisibility();
            if (DateTime.UtcNow < clickCollapseAt) return;
            clickCollapseAt = DateTime.MaxValue;
            CollapseClickPanel();
        };
        Shown += delegate
        {
            if (dockEnabled) InitializeDock();
            else { dockExpanded = true; ClientSize = WidgetPixelSize(true); ApplyRegion(); }
            if (!widgetVisible) Hide();
            UpdateFullscreenPolling();
            RefreshFullscreenVisibility();
            if(startPolling&&StartupTrace.Current!=null){
                StartupTrace.Current.Ready();TraceReaders(AllRecoveryTargets);
            }
            if (startPolling) RefreshAll();
            if(startPolling && !PortablePreview.Active)StartDiscovery();
            ApplyTaskbarState();
            SaveSettings();
        };
        hoverTimer.Interval = 500;
        MouseEnter+=delegate { WakeHover(); };
        if(startPolling)
        {
            try { Microsoft.Win32.SystemEvents.SessionSwitch+=SessionChanged; watchingSession=true; }
            catch(InvalidOperationException) { }
            catch(ExternalException) { }
        }
        hoverTimer.Tick += delegate { HoverStep(Cursor.Position, DateTime.UtcNow); };
        hoverRenderTimer.Interval = 90;
        hoverRenderTimer.Tick += delegate { hoverRenderTimer.Stop(); nextHistoryRender=DateTime.UtcNow.AddMilliseconds(90); RenderWidget(); };
        feedbackTimer.Interval=1500;
        feedbackTimer.Tick+=delegate{ClearViewFeedback();RenderWidget();};
        UpdateHoverPolling();
        FormClosing += WidgetFormClosing;
        renderedDark = null;
        ApplyAppearance();
    }

    private void WidgetFormClosing(object sender, FormClosingEventArgs e)
    {
        if (explicitExitRequested || e.CloseReason != CloseReason.UserClosing)
        {
            if(StartupTrace.Current!=null)StartupTrace.Current.Expected(e.CloseReason==CloseReason.WindowsShutDown?
                "系统关机或注销":versionRollbackPid!=0?"版本维护退出":"请求正常退出");
            SaveSettings();
            return;
        }
        if (closePromptOpen)
        {
            e.Cancel = true;
            return;
        }
        DialogResult choice = DialogResult.Cancel;
        closePromptOpen = true;
        try
        {
            using (ClosePrompt prompt = new ClosePrompt(dark, Icon, TopMost))
                choice = prompt.ShowDialog(this);
        }
        finally { closePromptOpen = false; }

        if (choice == DialogResult.Yes)
        {
            if(StartupTrace.Current!=null)StartupTrace.Current.Expected("手动退出");
            SaveSettings();
            return;
        }
        e.Cancel = true;
        if (choice == DialogResult.No) MinimizeToTray();
    }

    private void ExitWidget()
    {
        explicitExitRequested = true;
        Close();
    }

    private void MinimizeToTray()
    {
        CancelWidgetDrag();
        if (!Visible && !fullscreenHidden) Show();
        visibleItem.Checked = true;
        if (!Native.SetTaskbarVisible(Handle, false))
        {
            MessageBox.Show(this, "任务栏按钮暂时无法收起，请稍后重试。", Program.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        taskbarCollapsed = true;
        SaveSettings();
        ApplyAppearance();
    }

    private void ApplyTaskbarState()
    {
        if (!appearanceReady || !IsHandleCreated || !Visible || IsDisposed || Disposing || ClientSize.Width < 1 || ClientSize.Height < 1) return;
        if((chartWeekly||!displayItems.ClassicPanel) && (!dockEnabled || dockExpanded) && ClientSize.Height!=(int)Math.Round(ExpandedHeight()*scale))
        { ResizeHistoryView(); return; }
        Native.SetTaskbarVisible(Handle, !taskbarCollapsed);
        RestoreWindowLayer();
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    private void RestoreWindowLayer()
    {
        if(!appearanceReady || !IsHandleCreated || !Visible || IsDisposed || Disposing || fullscreenHidden)return;
        // ShowWithoutActivation and handle recreation can leave Form.TopMost
        // true without WS_EX_TOPMOST. Reconcile the HWND on lifecycle events.
        if(!topItem.Checked || !Native.IsTopmost(Handle))
            FullscreenVisibility.SetLayer(Handle,topItem.Checked);
    }

    protected override void OnActivated(EventArgs e)
    {
        clickCollapseAt = DateTime.MaxValue;
        base.OnActivated(e);
        RestoreWindowLayer();
        if (appearanceReady && taskbarCollapsed)
            BeginInvoke((MethodInvoker)delegate { ApplyTaskbarState(); });
    }

    private bool sessionLocked, batchingRefresh, pendingAppearance;
    private DateTime maintenanceDue;
    private void PollTick()
    {
        if(batchingRefresh)return;
        batchingRefresh=true;
        try { PollSources(); }
        finally
        {
            batchingRefresh=false;
            if(pendingAppearance){pendingAppearance=false;ApplyAppearance();}
        }
        AlertTick();
    }

    private void PollSources()
    {
        if(versionRollbackPid!=0 && PrepareProgramExit()) return;
        DateTime now = DateTime.UtcNow;
        int notice=Interlocked.Exchange(ref networkNotice,0);
        if(notice!=0)HandleNetworkAvailability(notice>0,now);
        if(suspended)return;
        if(PortablePreview.Active&&PortableQuota.Live)usageReader.MaintainPortable(now);
        if(PortableQuota.Recording)RetryLogs(now);
        if(!PortablePreview.Active&&history.Maintain(now)){ReleaseHistoryLayer();ApplyAppearance();}
        CheckRecoveryClock(now);
        ExpireBatteryReadings(now);
        if(!PortablePreview.Active && notice==0)CheckNetworkFallback(now);
        if(!sessionLocked)DiscoveryTick(now);
        if(!sessionLocked&&Visible)RefreshQuotaCountdown();
        if(now>=displayReflowAt&&!dragging&&!dragCandidate){displayReflowAt=DateTime.MaxValue;AdaptDisplays(DisplayPlacement.Screens());}
        if (PortablePreview.Active)
        {
            if(PortableQuota.Live&&usage!=null&&WatchQuota)ExpirePortableWindows();
            RefreshModules(now,false);
            if (DateTime.Today != calendarDate) ApplyAppearance();
            return;
        }
        if(WatchBalance&&deepSeekHistory.Maintain(now)){WriteClientStatus();ApplyAppearance();}
        if(WatchQuota||WatchBalance)trends.Maintain(now);
        DispatchRecovery(now);
        RefreshModules(now,false);
        if (DateTime.Today != calendarDate) ApplyAppearance();
        if(now<maintenanceDue && maintenanceDue-now<=TimeSpan.FromSeconds(10))return;
        maintenanceDue=now.AddSeconds(sessionLocked||!Visible?10:5);
        if(!sessionLocked&&!fullscreenHidden)ReviewDailyRefresh(false);
        TrimWorkingSet(now);
        if(RefreshHealth(now)){ApplyAppearance();UpdateTooltip();}
        if(incidentHistory!=null)
        {
            ObserveStorageIncidents(now);
            incidentHistory.Maintain(DateTime.UtcNow);
        }
    }
    private void ObserveNetworkIncident(DateTime now)
    {
        if(incidentHistory==null) return;
        try { incidentHistory.Observe(IncidentKind.Network,!NetworkInterface.GetIsNetworkAvailable(),now,false); }
        catch(NetworkInformationException) { }
    }

    private void ObserveStorageIncidents(DateTime now)
    {
        ObserveStorageIncident(IncidentKind.TokenStorage,tokenReader.StorageError,tokenReader.SavedInThisRun,now);
        ObserveStorageIncident(IncidentKind.DeepSeekStorage,deepSeekHistory.StorageError,deepSeekHistory.SavedInThisRun,now);
        ObserveStorageIncident(IncidentKind.TrendStorage,trends.Error,trends.SavedInThisRun,now);
        ObserveStorageIncident(IncidentKind.DailyStorage,adaptive.Daily.StorageError,adaptive.Daily.SavedInThisRun,now);
    }

    private void ObserveStorageIncident(IncidentKind kind,string error,bool successfulWrite,DateTime now)
    {
        if(error.Length>0 || successfulWrite) incidentHistory.Observe(kind,error.Length>0,now,false);
    }
    private bool RefreshHealth(DateTime now)
    {
        if(now<healthCheckedUtc.AddSeconds(-5)){healthStartedUtc=now;healthQuietUntilUtc=healthUsageQuietUntilUtc=healthDeepSeekQuietUntilUtc=now.AddSeconds(30);}
        healthCheckedUtc=now;
        long battery=batteryUpdated.HasValue?(long)(batteryUpdated.Value.UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds:0;
        var input=new WidgetHealthInput {StartedUtc=healthStartedUtc,QuietUntilUtc=PortablePreview.Active?DateTime.MaxValue:healthQuietUntilUtc,UsageQuietUntilUtc=healthUsageQuietUntilUtc,DeepSeekQuietUntilUtc=healthDeepSeekQuietUntilUtc,GptOpen=gptOpen,DeepSeekOpen=deepSeekOpen,MouseConnected=WatchMouse&&reading.Connected==true,
            BatteryAt=battery,UsageAt=usage==null?0:usage.QueriedAt,TokenAt=tokens==null?0:tokens.ReadAt,TokenPartial=tokens!=null&&tokens.Partial,DeepSeekAt=deepSeek==null?0:deepSeek.ObservedAt/1000,NbaAt=sports==null?0:(long)(sports.Updated.UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds,
            BatterySeconds=adaptive.Daily.Seconds(adaptive.Battery),UsageSeconds=ActiveQuotaSeconds(null),DeepSeekSeconds=adaptive.Daily.Seconds(adaptive.DeepSeek),NbaSeconds=sports!=null&&sports.Error!=null?60:sports!=null&&sports.Live?30:sports==null?300:MatchRefresh.UntilKickoff(sports,sports.Updated),
            SportsPaused=!sportsSource.Enabled,
            QuotaSaveError=displayItems.HasCodex?history.StorageError:"",TokenSaveError=WatchQuota?tokenReader.StorageError:"",DeepSeekSaveError=WatchBalance?deepSeekHistory.StorageError:"",TrendSaveError=trends.Error,DailySaveError=adaptive.Daily.StorageError,SettingsError=settingsError};
        var next=WidgetHealth.Evaluate(input,now);bool changed=health.Level!=next.Level||health.Text!=next.Text;health=next;
        if(UpdateSportsStrip(now))changed=true;
        if(changed)ClearHoverTarget();return changed;
    }
    private void TrimWorkingSet(DateTime now)
    {
        bool expanded=Visible&&dockExpanded;
        DateTime idle=Visible?collapsedSince:hiddenSince;
        if(!WorkingSetTrim.ShouldTrim(expanded,Visible,idle,lastWorkingSetTrim,now))return;
        if(WorkingSetTrim.Trim())lastWorkingSetTrim=now;
    }

    private void SetPositionLocked(bool locked)
    {
        positionLocked = locked;
        lockItem.Checked = locked;
        resetPositionItem.Enabled = !locked;
        CancelWidgetDrag();
        Cursor = locked ? Cursors.Default : Cursors.SizeAll;
        ApplyAppearance();
        SaveSettings();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.L))
        {
            SetPositionLocked(!positionLocked);
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED: independent per-pixel opacity.
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RenderWidget();
        if (appearanceReady) BeginInvoke((MethodInvoker)delegate { ApplyTaskbarState(); });
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if(!Visible)CloseAlert();
        if(!Visible && catPlayback!=null)catPlayback.SetActive(false);
        RestoreWindowLayer();
        if(!Visible&&!IsDisposed&&!Disposing){CloseCalendar();CloseStripItems();CancelStripSorting();CancelWidgetDrag();ClearHoverTarget();ClearViewFeedback();}
        hiddenSince=Visible?DateTime.MinValue:DateTime.UtcNow;
        RenderWidget();
        UpdateHoverPolling();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        lastPresentedHandle=IntPtr.Zero;
        HideCornerSnapGuide();
        base.OnHandleDestroyed(e);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Windows retains the per-pixel surface. Paint messages do not change its
        // content; data/layout updates explicitly call RenderWidget below.
        if(lastPresentedHandle==IntPtr.Zero || !IsHandleCreated || lastPresentedHandle!=Handle || lastPresentedSize!=ClientSize)RenderWidget();
    }

    private Bitmap RenderCompactStrip(Size size, CompactStripLayout layout,bool interactive=false)
    {
        return RenderStripContent(size,layout,interactive);
    }

    // Direct interaction, animation and layout changes always invalidate the short-lived frame key.
    private object[] lastFrameInputs;
    private long frameAt;
    private void RenderAppearance(bool compact)
    {
        if(WatchBalance||WatchSports||!Visible||sessionLocked||!IsHandleCreated||dragging||displayItems.ClassicPanel)
        {RenderWidget();return;}
        long now=DateTime.UtcNow.Ticks;
        var inputs=new object[]{AccessibleName,AccessibleDescription,displayItems,compact,Bounds,scale,dark,
            overallOpacity,mouseOpacity,fiveHourOpacity,weeklyOpacity,lastLevel,BatteryUnavailable(),reading.Charging,
            usage,UsageUnavailable(),tokens,health.Level,history.StorageError,history.Pending,history.Points.Count,historyPage,chartWeekly,historyCollapsed,
            highlightedHistoryBar,weeklyResetScroll,FocusHour,hoverTarget,hoveredFrame,now/TimeSpan.TicksPerMinute};
        if(lastFrameInputs!=null&&now>=frameAt&&now-frameAt<TimeSpan.TicksPerSecond)
        {
            int i=0;
            while(i<inputs.Length&&Object.Equals(inputs[i],lastFrameInputs[i]))i++;
            if(i==inputs.Length)return;
        }
        RenderWidget();
        if(lastPresentedHandle==Handle&&lastPresentedSize==ClientSize){lastFrameInputs=inputs;frameAt=now;}
    }

    private Bitmap historyLayer;
    private object[] historyInputs;
    private void ReleaseHistoryLayer()
    {
        if(historyLayer!=null)historyLayer.Dispose();
        historyLayer=null;historyInputs=null;
    }
    internal static RectangleF QuotaWarningBounds(bool collapsed)
    {
        return collapsed?new RectangleF(86,209,307,32):new RectangleF(13,247,370,66);
    }
    internal static RectangleF RetryQuotaBounds(bool collapsed)
    {
        var r=QuotaWarningBounds(collapsed);
        return new RectangleF(r.Right-72,r.Y+(r.Height-24)/2,65,24);
    }
    internal static void PaintQuotaWarning(Graphics g,UsageHistory data,bool collapsed,bool dark)
    {
        var card=QuotaWarningBounds(collapsed);var button=RetryQuotaBounds(collapsed);
        var amber=dark?Color.FromArgb(255,204,114):Color.FromArgb(132,76,4);
        using(var bg=new SolidBrush(dark?Color.FromArgb(37,44,57):Color.FromArgb(255,246,222)))
        using(var edge=new Pen(Color.FromArgb(140,amber)))
        using(var text=new SolidBrush(VisualStyle.Text(dark)))
        using(var accent=new SolidBrush(amber))
        using(var action=new SolidBrush(VisualStyle.Highlight(dark)))
        using(var body=Typography.Text(10))
        using(var heading=Typography.Heading(11))
        using(var path=Drawing.Rounded(card,8))
        using(var pill=Drawing.Rounded(button,7))
        using(var fill=new SolidBrush(dark?Color.FromArgb(53,68,89):Color.FromArgb(223,234,247)))
        using(var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
        {
            g.FillPath(bg,path);
            g.DrawPath(edge,path);
            string title=data.Pending>0?data.Pending+" 条额度记录尚未保存":"额度历史暂时不可用";
            if(collapsed)g.DrawString(title+" · 将自动重试",body,accent,card.X+7,card.Y+9);
            else{
                g.DrawString(title,heading,accent,card.X+10,card.Y+6);
                g.DrawString(data.Pending>0?"记录仍在内存中，将自动重试。":data.StorageError,body,text,card.X+10,card.Y+25);
                g.DrawString("上次保存的记录  "+data.SaveTime,body,text,card.X+10,card.Y+43);
            }
            g.FillPath(fill,pill);g.DrawString("立即重试",body,action,button,center);
        }
    }
    private bool ShowQuotaWarning {get{return !PortablePreview.Active&&displayItems.HasCodex&&!chartDeepSeek&&history.StorageError.Length>0;}}
    private void PaintQuotaWarning(Graphics g)
    {
        if(ShowQuotaWarning)PaintQuotaWarning(g,history,historyCollapsed,dark);
    }
    private void DrawHistory(Graphics g)
    {
        DockDrawing.History(g,dark,history,chartWeekly,overallOpacity,chartDeepSeek?DeepSeekUnavailable():UsageUnavailable(),
                            highlightedHistoryBar,historyPage,tokens,usage,weeklyResetScroll,deepSeekHistory,chartDeepSeek,
                            displayItems.HasCodex&&displayItems.Shows(DisplayItem.DeepSeek),ShowHistoryPeriod(false),ShowHistoryPeriod(true),historyCollapsed,FocusHour);
    }
    private void PaintHistoryLayer(Graphics g)
    {
        int y=Math.Max(0,(int)Math.Floor((205+displayItems.HistoryDelta)*scale));
        if(PortableQuota.Recording){ReleaseHistoryLayer();DrawPortable(g);return;}
        if(chartWeekly||chartDeepSeek||historyCollapsed||y>=ClientSize.Height)
        { ReleaseHistoryLayer();DrawHistory(g);return; }
        var key=new object[]{displayItems,ClientSize,scale,overallOpacity,dark,historyPage,highlightedHistoryBar,
            UsageUnavailable(),usage,tokens,history.Points.Count,UsageHistory.Now()/60,FocusHour,displayItems.HistoryDelta};
        if(historyInputs==null||!System.Linq.Enumerable.SequenceEqual(key,historyInputs))
        {
            ReleaseHistoryLayer();
            historyLayer=new Bitmap(ClientSize.Width,ClientSize.Height-y,PixelFormat.Format32bppPArgb);
            using(var layer=Graphics.FromImage(historyLayer))
            {
                layer.ScaleTransform(scale,scale);
                layer.TranslateTransform(0,displayItems.HistoryDelta-y/scale);
                DrawHistory(layer);
            }
            historyInputs=key;
        }
        var state=g.Save();g.ResetTransform();g.DrawImageUnscaled(historyLayer,0,y);g.Restore(state);
    }

    private void RenderWidget()
    {
        lastFrameInputs=null;
        if(sessionLocked||!Visible||dockEnabled&&!dockExpanded||displayItems==null||displayItems.ClassicPanel||!displayItems.HasHistory)ReleaseHistoryLayer();
        if(sessionLocked)return;
        if (!appearanceReady || !IsHandleCreated || !Visible || IsDisposed || Disposing || ClientSize.Width < 1 || ClientSize.Height < 1) return;
        if((chartWeekly||!displayItems.ClassicPanel) && (!dockEnabled || dockExpanded) && ClientSize.Height!=(int)Math.Round(ExpandedHeight()*scale))
        { ResizeHistoryView(); return; }
        if ((!dockEnabled || dockExpanded) && displayItems.HasCodex)
            quotaCountdownCheckedAt = UsageHistory.Now();
        bool play=pollingEnabled && (!dockEnabled || dockExpanded) && displayItems.Layout.HasCat;
        if(play && catPlayback==null)catPlayback=new CatPlayback(delegate
        {
            if(!dragging && !dragCandidate && !suspended && !settingsOpen && !dataStatusOpen && !menu.Visible && !trayMenu.Visible)
                RenderWidget();
        });
        if(catPlayback!=null)catPlayback.SetActive(play);
        sportsLayout=default(SportsListLayout);
        if (dockEnabled && !dockExpanded)
        {
            var layout = CompactLayout();
            using (Bitmap compact = RenderCompactStrip(ClientSize, layout,true))
            {
                using(Graphics g=Graphics.FromImage(compact))
                {
                    g.ScaleTransform(scale,scale);
                    WidgetHealth.PaintAt(g,health,CompactHealthBadge(layout),dark);
                    if(dragging)DockDrawing.DragOutline(g,layout.Footprint,layout);
                }
                Native.PresentLayered(Handle,compact,Location);
            }
        }
        else if(displayItems.ClassicPanel)
        {
            DateTime date = DateTime.Now;
            string batteryCaption = IsOffline() && !PortablePreview.Active ? null : BatteryCaption();
            using (Bitmap bitmap = Drawing.RenderBadge(ClientSize, scale, overallOpacity, lastLevel, BatteryUnavailable(),
                reading.Charging && !BatteryUnavailable(), dark, usage, UsageCaption(), date, batteryCaption,
                mouseOpacity, fiveHourOpacity, weeklyOpacity,ShowsClassicRecommendation))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.ScaleTransform(scale, scale);
                    PaintForecast(g);
                    if (SportsLeague.Dual) PaintSportsList(g,WidgetLayout.ScheduleContent);
                    else LeagueDrawing.Paint(g, sports, dark, overallOpacity, lastLevel, date, batteryCaption, framed: true, framedBadges: sportsBadges);
                    DeepSeekDrawing.Paint(g, deepSeek, dark);
                    DockDrawing.History(g, dark, history, chartWeekly, overallOpacity, chartDeepSeek ? DeepSeekUnavailable() : UsageUnavailable(),
                        highlightedHistoryBar, historyPage, tokens, usage, weeklyResetScroll, deepSeekHistory, chartDeepSeek,
                        collapsed:historyCollapsed, focusHour:FocusHour);
                    PaintQuotaWarning(g);
                    WidgetLayout.PaintHover(g, hoverTarget, dark);
                    WidgetLayout.PaintFeedback(g, viewFeedback, dark);
                    PaintExpandedFrames(g);
                    if (dragging) DockDrawing.DragOutline(g, new Size((int)(ClientSize.Width/scale), (int)(ClientSize.Height/scale)));
                }
                using(Graphics g=Graphics.FromImage(bitmap)){g.ScaleTransform(scale,scale);WidgetHealth.Paint(g,health,new SizeF(ClientSize.Width/scale,ClientSize.Height/scale),false,dark);}
                Native.PresentLayered(Handle,bitmap,Location);
            }
        }
        else
        {
            using(var bitmap=new Bitmap(ClientSize.Width,ClientSize.Height,PixelFormat.Format32bppPArgb))
            {
                using(var g=Graphics.FromImage(bitmap))
                {
                    g.ScaleTransform(scale,scale);
                    PaintSelectedItems(g);
                    PaintForecast(g);
                    if(displayItems.HasHistory)
                    {
                        var old=g.Save();
                        g.TranslateTransform(0,displayItems.HistoryDelta);
                        PaintHistoryLayer(g);
                        PaintQuotaWarning(g);
                        WidgetLayout.PaintFeedback(g,viewFeedback,dark);
                        g.Restore(old);
                    }
                    if (hoverTarget.Bounds != hoveredFrame) WidgetLayout.PaintHover(g,hoverTarget,dark);
                    PaintExpandedFrames(g);
                    if(dragging)DockDrawing.DragOutline(g,new Size((int)(ClientSize.Width/scale),(int)(ClientSize.Height/scale)));
                }
                Native.PresentLayered(Handle,bitmap,Location);
            }
        }
        lastPresentedHandle=Handle;
        lastPresentedSize=ClientSize;
    }

    private RectangleF ExpandedHistoryFrame()
    { return WidgetLayout.HistoryFrame((int)Math.Round(ClientSize.Height / scale), displayItems.HistoryDelta); }

    private bool ShowsClassicRecommendation
    { get { return !SportsLeague.Dual && LeagueDrawing.ShowsRecommendation(sports); } }

    private void PaintExpandedFrames(Graphics g)
    {
        if (displayItems.ClassicPanel)
        {
            foreach (var frame in WidgetLayout.ClassicFrames(ShowsClassicRecommendation))
                WidgetLayout.PaintFrame(g, frame, hoveredFrame, dark, frame == WidgetLayout.RecommendationFrame ? 6 : 9);
        }
        else
        {
            PaintSelectedFrames(g,displayItems.Layout,hoveredFrame,dark);
        }

        // The history panel already paints its outline. Draw over it only for hover feedback.
        if (displayItems.HasHistory && !hoveredFrame.IsEmpty)
        {
            RectangleF frame = ExpandedHistoryFrame();
            if (frame.Height > 0 && hoveredFrame.Location == frame.Location)
                WidgetLayout.PaintFrame(g, frame, hoveredFrame, dark, 16);
        }
    }

    private RectangleF FrameAt(PointF p)
    {
        if ((dockEnabled && !dockExpanded) || dragging || menu.Visible || trayMenu.Visible || settingsOpen || dataStatusOpen)
            return RectangleF.Empty;
        if (displayItems.ClassicPanel)
        {
            foreach (var frame in WidgetLayout.ClassicFrames(ShowsClassicRecommendation))
                if (frame.Contains(p)) return frame;
        }
        else
        {
            if((displayItems.Layout.CatLeft||displayItems.Layout.PeripheralSlots.Length>0) && WidgetLayout.BatteryFrame.Contains(p))return WidgetLayout.BatteryFrame;
            if(displayItems.Layout.CatMiddle && WidgetLayout.ScheduleFrame.Contains(p))return WidgetLayout.ScheduleFrame;
            if (displayItems.Layout.Date.Contains(p)) return displayItems.Layout.Date;
            foreach(var frame in displayItems.Layout.Frames)
                if(frame.Contains(p))return frame;
        }
        if (displayItems.HasHistory)
        {
            var frame = ExpandedHistoryFrame();
            if (frame.Contains(p)) return frame;
        }
        return RectangleF.Empty;
    }

    private DisplayValue SelectedValue(DisplayItem item)
    {
        if (DisplayItems.IsDevice(item))
        {
            PeripheralReading reading;
            peripherals.TryGetValue(displayItems.DeviceKey(item), out reading);
            return new DisplayValue { Value = reading != null && reading.Battery.HasValue ? reading.Battery.Value + "%" : "—",
                Detail = reading == null ? "正在读取" : reading.Status, Quiet = reading == null || !reading.Live };
        }
        switch(item)
        {
            case DisplayItem.Battery:
                return new DisplayValue {Value=lastLevel.HasValue?lastLevel.Value+"%":"—",Detail=BatteryCaption(),Quiet=BatteryUnavailable()};
            case DisplayItem.FiveHour:
            case DisplayItem.Week:
                var quota=usage==null?null:item==DisplayItem.FiveHour?usage.FiveHour:usage.Weekly;
                string detail=PortableQuota.Sample?"示例数据":PortableQuota.Live&&UsageUnavailable()?PortableStatus():UsageUnavailable()?"最近记录":quota==null?"暂无额度记录":"重置 "+quota.ResetText(item==DisplayItem.Week);
                return new DisplayValue {Value=UsageSnapshot.PercentText(quota),Detail=detail,Quiet=UsageUnavailable()||quota==null};
            case DisplayItem.DeepSeek:
                return new DisplayValue {Value=deepSeek==null?"—":deepSeek.Amount,Detail=deepSeek==null?"等待读取":deepSeek.Status,Quiet=DeepSeekUnavailable()};
            default: return DisplayValue.Game(sports);
        }
    }

    private string CodexStripReading(DisplayItem period)
    {
        var reading = SelectedValue(period);
        return displayItems.Label(period) + " " + reading.Value + " · " + reading.Detail;
    }

    private void PaintSelectedBattery(Graphics g, DisplayItem item, RectangleF card, string label)
    {
        int count=displayItems.Layout.PeripheralSlots.Length;
        if(item==DisplayItem.Battery && count==1)
        {
            Drawing.PaintBadgeLayer(g,lastLevel,BatteryUnavailable(),dark,null,null,DateTime.Today,
                IsOffline() && !PortablePreview.Active?null:BatteryCaption(),1,lastLevel.HasValue);
            return;
        }
        PeripheralReading device;
        bool mouse = item == DisplayItem.Battery;
        if (mouse) device = null;
        else peripherals.TryGetValue(displayItems.DeviceKey(item), out device);
        int? level = mouse ? lastLevel : device == null ? null : device.Battery;
        bool unavailable = mouse ? BatteryUnavailable() : device == null || !device.Live;
        Color color = unavailable ? (dark ? Color.FromArgb(202, 202, 202) : Color.FromArgb(96, 96, 96)) : Drawing.Accent(level, false);
        var glyph = device!=null&&device.Headset ? PeripheralGlyph.Headphones : displayItems.DeviceGlyph(item);
        if(glyph==PeripheralGlyph.Unknown)glyph=PeripheralGlyphs.ForName(label);
        if(count>0)Drawing.PaintPeripheralCell(g,card,count,level,unavailable?VisualStyle.SecondaryText(dark):VisualStyle.ReadingAccent(color,dark),glyph);
        else Drawing.PaintBatteryCard(g, card, level, VisualStyle.ReadingAccent(color, dark), glyph);
    }

    private DisplayItem[] PanelPeripherals()
    {
        return displayItems.PinnedPeripherals.Length<2?displayItems.PinnedPeripherals:
            displayItems.PeripheralOrder(FeaturedPeripheral(),lastLevel,BatteryUnavailable(),peripherals);
    }

    private void PaintSelectedItems(Graphics g)
    {
        PaintSelectedItems(g,displayItems,dark,overallOpacity,DateTime.Now,health,
            SelectedValue,(item,bounds)=>PaintSelectedBattery(g,item,bounds,displayItems.Label(item)),
            bounds=>PaintSportsList(g,bounds),usage,UsageCaption(),deepSeek,PanelPeripherals(),catPlayback);
        PaintFeedbackLink(g);
    }

    internal static void PaintSelectedFrames(Graphics g,SelectedPanelLayout layout,RectangleF hovered,bool dark)
    {
        WidgetLayout.PaintFrame(g,layout.Date,hovered,dark);
        if(layout.CatLeft||layout.PeripheralSlots.Length>0)WidgetLayout.PaintFrame(g,WidgetLayout.BatteryFrame,hovered,dark);
        if(layout.CatMiddle)WidgetLayout.PaintFrame(g,WidgetLayout.ScheduleFrame,hovered,dark);
        for(int i=0;i<layout.Frames.Length;i++)
            if(Array.IndexOf(layout.PeripheralSlots,i)<0&&!layout.Joined(i))WidgetLayout.PaintFrame(g,layout.Frames[i],hovered,dark);
    }

    internal static void PaintSelectedItems(Graphics g,DisplayItems displayItems,bool dark,double overallOpacity,DateTime date,
        WidgetHealthState health,Func<DisplayItem,DisplayValue> valueFor,Action<DisplayItem,RectangleF> paintBattery,Action<RectangleF> paintSports,
        UsageSnapshot usage,string caption,DeepSeekBalance balance,DisplayItem[] deviceOrder,CatPlayback playback=null)
    {
        var layout=displayItems.Layout;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        VisualStyle.Panel(g,new RectangleF(.5f,.5f,399,displayItems.HeaderHeight-7),16,dark,overallOpacity,false,true);
        Color text=dark?Color.FromArgb(235,239,246):Color.FromArgb(37,47,63);
        Color quiet=VisualStyle.SecondaryText(dark);
        using(var small=Typography.Text(9.5f))
        using(var valueFont=Typography.Heading(15))
        using(var titleInk=new SolidBrush(text))
        using(var quietInk=new SolidBrush(quiet))
        using(var linkInk=new SolidBrush(dark?Color.FromArgb(156,193,247):Color.FromArgb(44,100,167)))
        {
            VisualStyle.Section(g,layout.Date,dark);
            if(layout.StandardTop)
            {
                ChinaDateDrawing.PaintCard(g,layout.Date,date,dark);
                PixelTabby.Cards(g,layout,date,dark,playback);
                var slots=layout.PeripheralSlots;
                if(slots.Length>0)
                {
                    var box=WidgetLayout.BatteryFrame;
                    VisualStyle.Section(g,box,dark);
                    using(var line=new Pen(Color.FromArgb(56,quiet),.65f))
                    {
                        for(int k=0;k<slots.Length;k++)
                        {
                            var cell=layout.Frames[slots[k]];
                            if(k==1)g.DrawLine(line,box.X+9,cell.Top,box.Right-9,cell.Top);
                            if(k>1)g.DrawLine(line,cell.X,cell.Top+8,cell.X,cell.Bottom-8);
                            paintBattery(deviceOrder[k],cell);
                        }
                    }
                }
            }
            else ChinaDateDrawing.PaintInline(g,layout.Date,date,dark);
            if(!layout.StandardTop || !layout.HasQuota)g.DrawString(PortableQuota.Live&&layout.HasQuota?"刷新 ↻":"更新详情 ›",small,linkInk,layout.Details);
            for(int i=0;i<displayItems.Panel.Length;i++)
            {
                var item=displayItems.Panel[i];
                if(layout.StandardTop&&DisplayItems.PeripheralRow(item))continue;
                var card=layout.Frames[i];
                string label = displayItems.Label(item);
                VisualStyle.Section(g,card,dark);
                if(DisplayItems.IsCodexPeriod(item))
                {
                    DashboardDrawing.PeriodRow(g,displayItems,i,usage,dark,caption);
                    if(layout.Joined(i))i++;
                    continue;
                }
                if(item==DisplayItem.DeepSeek && layout.HasQuota)
                {
                    var saved=g.Save();
                    try
                    {
                        g.TranslateTransform(0,card.Y-WidgetLayout.DeepSeekFrame.Y);
                        DeepSeekDrawing.Paint(g,balance,dark,displayItems.HasAlias(item)?label:null);
                    }
                    finally{g.Restore(saved);}
                    continue;
                }
                if (SportsLeague.Dual && item==DisplayItem.Nba)
                {
                    paintSports(layout.StandardTop?WidgetLayout.ScheduleContent:RectangleF.Inflate(card,-4,-2));
                    continue;
                }
                using(var sf=new StringFormat {Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                {
                    g.DrawString(label,small,quietInk,new RectangleF(card.X+8,card.Y+4,card.Width-16,16),sf);
                    if (item == DisplayItem.Battery || DisplayItems.IsDevice(item))
                    {
                        paintBattery(item, card);
                        continue;
                    }
                    var value = valueFor(item);
                    var valueBounds=new RectangleF(card.X+8,card.Y+17,card.Width-16,23);
                    Brush valueInk=value.Quiet?quietInk:titleInk;
                    if (item==DisplayItem.DeepSeek) Drawing.PaintFitValue(g,value.Value,valueFont,valueInk,valueBounds,StringAlignment.Near);
                    else g.DrawString(value.Value,valueFont,valueInk,valueBounds,sf);
                    g.DrawString(value.Detail,small,quietInk,new RectangleF(card.X+8,card.Y+40,card.Width-16,18),sf);
                }
            }
            if(health!=null)WidgetHealth.PaintAt(g,health,
                new RectangleF(layout.Details.Right-8,layout.Details.Top+5,7,7),dark);
        }
    }

    protected override void WndProc(ref Message message)
    {
        if(message.Msg==0x0046 && appearanceReady && !TopMost && !topItem.Checked) // WM_WINDOWPOSCHANGING
            FullscreenVisibility.KeepOnDesktop(message.LParam);
        if(message.Msg==0x007B&&message.LParam.ToInt64()!=-1&&displayItems!=null&&!settingsOpen&&!dataStatusOpen)
        {
            long packed=message.LParam.ToInt64();
            var screen=new Point(unchecked((short)packed),unchecked((short)(packed>>16)));
            if(SportsShortcutAt(PointToClient(screen)))
            {
                BeginInvoke((MethodInvoker)OpenSportsSettings);
                return;
            }
        }
        if(!PortablePreview.Active && pollingEnabled && (uint)message.Msg==ProgramRollback.ExitMessage)
        {
            int pid=unchecked((int)message.WParam.ToInt64());
            if(ProgramRollback.IsHelper(pid,AppDomain.CurrentDomain.BaseDirectory))versionRollbackPid=pid;
            return;
        }
        if ((uint)message.Msg == (PortablePreview.Active ? PortablePreview.ShowMessage : Native.ShowMessage)) { ShowWidget(); return; }
        if(message.Msg==0x0219 && message.WParam.ToInt64()==7 && pollingEnabled && !PortablePreview.Active)
            Interlocked.Exchange(ref connectionNotice,1);
        if(message.Msg==0x0218)HandlePowerEvent(message.WParam.ToInt32(),DateTime.UtcNow);
        if(message.Msg==0x02E0)
        {
            // Drag and display restoration position the layered surface in physical pixels.
            RequestDisplayReflow(DateTime.UtcNow);
            return;
        }
        if(message.Msg==0x007E||message.Msg==0x001A)
        {
            dragDisplays = null;
            RequestDisplayReflow(DateTime.UtcNow);
        }
        if (message.Msg == 0x001E)
        {
            QueueRecovery(AllRecoveryTargets,DateTime.UtcNow);
            recovery.Resume(DateTime.UtcNow);
        }
        if (message.Msg == 0x001A || message.Msg == 0x001E || message.Msg == 0x031A) ApplyAppearance();
        base.WndProc(ref message);
        if ((uint)message.Msg == Native.TaskbarButtonCreated && appearanceReady && taskbarCollapsed)
            BeginInvoke((MethodInvoker)delegate { ApplyTaskbarState(); });
    }

    private bool IsOffline() { return !reading.Present || reading.Connected != true; }

    private bool BatteryUnavailable(){return IsOffline()||batteryNeedsRefresh||reading.Error!=null;}
    private string BatteryCaption()
    {
        if (PortablePreview.Active) return "示例数据";
        if(IsOffline())return ConnectionStatus()+(lastLevel.HasValue?" · 最近电量":"");
        if(reading.Error!=null)return DataStatusText.Recent(lastLevel.HasValue,"读取失败");
        if(batteryNeedsRefresh)return DataStatusText.Recent(lastLevel.HasValue,"等待更新");
        return reading.Charging?"正在充电":"Windows 电量记录";
    }

    private void NetworkAvailabilityChanged(object sender,NetworkAvailabilityEventArgs e)
    {Interlocked.Exchange(ref networkNotice,e.IsAvailable?1:-1);}
    private void NetworkAddressChanged(object sender,EventArgs e)
    {
        try {Interlocked.Exchange(ref networkNotice,NetworkInterface.GetIsNetworkAvailable()?1:-1);}
        catch(NetworkInformationException) { }
    }

    private DateTime lastPollUtc,nextNetworkProbe;
    private Func<bool> networkProbe=NetworkInterface.GetIsNetworkAvailable;

    // Correct wall-clock deadlines after a clock rollback or a missed resume event.
    private void CheckRecoveryClock(DateTime now)
    {
        var previous=lastPollUtc;
        lastPollUtc=now;
        if(previous==DateTime.MinValue)return;
        double elapsed=(now-previous).TotalSeconds;
        if(elapsed>=-2 && elapsed<120)return;
        if(StartupTrace.Current!=null){StartupTrace.Current.Begin("检测到采样空档或系统时钟调整");TraceReaders(AllRecoveryTargets);}
        PauseBatterySignals();
        nextNetworkProbe=maintenanceDue=DateTime.MinValue;
        peripheralGeneration++;
        nextPeripheral=DateTime.MinValue;
        if(widgetVisible&&pollingEnabled&&!PortablePreview.Active)ScheduleDiscovery();
        if(PortablePreview.Active){if(PortableQuota.Live&&WatchQuota)ResetPortableQuota();return;}
        healthQuietUntilUtc=now.AddSeconds(30);
        QueueRecovery(AllRecoveryTargets,now);
        recovery.Resume(now);
    }

    private void CheckNetworkFallback(DateTime now)
    {
        if(now<nextNetworkProbe||(!WatchQuota&&!WatchSports))return;
        if(!networkUnavailable&&networkEventsSubscribed)return;
        nextNetworkProbe=now.AddSeconds(networkUnavailable?15:60);
        try
        {
            bool available=networkProbe();
            if(available==networkUnavailable)HandleNetworkAvailability(available,now);
        }
        catch(NetworkInformationException) { }
    }

    private void HandleNetworkAvailability(bool available,DateTime now)
    {
        nextNetworkProbe=now.AddSeconds(available?60:15);
        networkUnavailable=!available;
        if(StartupTrace.Current!=null){
            StartupTrace.Current.Mark(available?"网络可用":"网络断开");
            if(available)TraceReaders(modules.Targets(true));
        }
        if(incidentHistory!=null) incidentHistory.Observe(IncidentKind.Network,!available,now,false);
        QueueRecovery(modules.Targets(true),now);modules.NetworkChanged(available);
        if(available)
        {
            usageError=null;
        }
        else
        {
            if(gptOpen)usageError="网络已断开，等待恢复后重新获取。";
        }
        ApplyAppearance();
    }

    private void HandlePowerEvent(int code,DateTime now)
    {
        if(code==4||code==7||code==18||code==6)PauseBatterySignals();
        if (PortablePreview.Active)
        {
            if (code == 4) { suspended = true; peripheralGeneration++;if(PortableQuota.Live)ResetPortableQuota(); }
            else if (code == 7 || code == 18 || code == 6)
            {
                suspended = false;
                nextPeripheral = DateTime.MinValue;
                RequestDisplayReflow(now);
            }
            return;
        }
        if(code==4)
        {
            if(suspended)return;
            history.Flush();
            batteryLife.Pause();
            if(StartupTrace.Current!=null)StartupTrace.Current.Begin("系统挂起");
            suspended=true;peripheralGeneration++;QueueRecovery(AllRecoveryTargets,now);
        }
        else if(code==7||code==18||code==6)
        {
            healthQuietUntilUtc=now.AddSeconds(30);
            RequestDisplayReflow(now);
            bool wasSuspended=suspended;suspended=false;
            if(StartupTrace.Current!=null&&wasSuspended){StartupTrace.Current.Begin("系统唤醒");TraceReaders(AllRecoveryTargets);}
            lastPollUtc=now;
            nextNetworkProbe=DateTime.MinValue;
            if(wasSuspended)ScheduleDiscovery();
            nextPeripheral=DateTime.MinValue;
            // Recheck after resume even if the interface event was missed.
            try {networkUnavailable=!NetworkInterface.GetIsNetworkAvailable();if(incidentHistory!=null)incidentHistory.Observe(IncidentKind.Network,networkUnavailable,now,false);}catch(NetworkInformationException) { }
            QueueRecovery(AllRecoveryTargets,now);
            if(wasSuspended)recovery.Resume(now);
        }
    }

    private void QueueRecovery(RefreshTargets targets,DateTime now)
    {
        targets&=AllRecoveryTargets;
        if(targets==RefreshTargets.None)return;
        RefreshTargets added=recovery.Request(targets,now);
        modules.Reset(added,false);
        if(added!=RefreshTargets.None){ApplyAppearance();SaveAdaptive();}
    }

    private void DispatchRecovery(DateTime now)
    {
        RefreshTargets targets=recovery.Take(now)&AllRecoveryTargets;
        if(targets==RefreshTargets.None)return;
        nextDesktopCheck=DateTime.MinValue;
        modules.Reset(targets,true);
    }

    private DataStatusItem[] ReadDataStatus()
    {
        DateTime now=DateTime.UtcNow;
        bool hasUsage=usage!=null;
        string usageState=!gptOpen?DataStatusText.Recent(hasUsage,"客户端未启动"):
            networkUnavailable?DataStatusText.Recent(hasUsage,"网络已断开"):
            usageBusy?DataStatusText.Recent(hasUsage,"更新中"):
            usageError!=null?DataStatusText.Recent(hasUsage,"更新失败"):
            UsageUnavailable()?DataStatusText.Recent(hasUsage,"等待更新"):"更新正常";
        var rows=new[]{
            new DataStatusItem {Name="鼠标电量",Target=RefreshTargets.Battery,Retry=!IsOffline()&&(reading.Error!=null||health.BatteryDelayed),
                State=health.BatteryDelayed?"长时间未更新 · 最近电量":BatteryUnavailable()?BatteryCaption():"读取正常 · Windows 记录",TimeLabel="上次成功读取",Time=batteryUpdated,
                Detail="时间对应 Windows 电量记录；单独检查连接不会改动此时间。",Warning=health.BatteryDelayed},
            new DataStatusItem {Name="Codex 额度",Target=RefreshTargets.Usage,Busy=usageBusy,Retry=gptOpen&&(usageError!=null||health.UsageDelayed),
                State=health.UsageDelayed&&!usageBusy&&usageError==null&&!networkUnavailable?DataStatusText.Recent(hasUsage,"长时间未更新"):usageState,TimeLabel="上次成功获取",Time=usage==null?null:DataStatusText.UnixSeconds(usage.QueriedAt),
                Detail=history.StorageError.Length>0?history.StorageError:tokenReader.StorageError.Length>0?tokenReader.StorageError:trends.Error.Length>0?trends.Error:health.TokenDelayed?"Token记录较旧或尚未读完，详见保存与备份。":health.UsageDelayed?"额度已超出正常更新时间，等待同步。":history.RecoveryNotice.Length>0?history.RecoveryNotice:"只统计小条已选周期。"+history.StorageStatus,Warning=history.StorageError.Length>0||history.RecoveryNotice.Length>0||tokenReader.StorageError.Length>0||trends.Error.Length>0||health.UsageDelayed||health.TokenDelayed},
            ReadScheduleStatus(sportsSource,SportsLeague.Active.ScheduleName,health.NbaDelayed,now),
            new DataStatusItem {Name="DeepSeek 余额",Target=RefreshTargets.DeepSeek,Busy=deepSeekBusy,
                Retry=deepSeekOpen&&(health.DeepSeekDelayed||deepSeek!=null&&!deepSeek.Waiting&&!deepSeek.Available),
                State=deepSeekBusy?DataStatusText.Recent(deepSeek!=null&&deepSeek.Balance.HasValue,"读取中"):deepSeek==null?"尚无记录":deepSeek.Available?"记录有效 · 本地同步":deepSeek.Status,TimeLabel="来源记录时间",
                Time=deepSeek==null?null:DataStatusText.UnixMilliseconds(deepSeek.ObservedAt),
                Detail=deepSeekHistory.StorageStatus,Warning=!String.IsNullOrEmpty(deepSeekHistory.StorageError)||!String.IsNullOrEmpty(deepSeekHistory.RecoveryNotice)||health.DeepSeekDelayed}
        };
        if (SportsLeague.Dual)
        {
            Array.Resize(ref rows,rows.Length+1);
            rows[rows.Length-1]=ReadScheduleStatus(footballSportsSource,SportsLeague.PremierLeague.ScheduleName,false,now);
        }
        var active=AllRecoveryTargets;
        rows=Array.FindAll(rows,row=>(row.Target&active)!=0);
        foreach(var row in rows)row.CanRefresh=CanRefreshSource(row.Target,now);
        return rows;
    }

    private DataStatusItem ReadScheduleStatus(ScheduledDataSource<LeagueSnapshot> source,string name,bool delayed,DateTime now)
    {
        var snapshot=source.Current;
        bool hasRecent=snapshot!=null&&DataStatusText.ValidTime(snapshot.Updated,now);
        bool failed=snapshot!=null&&!snapshot.Pending&&snapshot.Error!=null;
        string state=!source.Enabled?"已关闭":networkUnavailable?DataStatusText.Recent(hasRecent,"网络已断开"):
            source.IsBusy?DataStatusText.Recent(hasRecent,"更新中"):
            snapshot==null||snapshot.Pending?DataStatusText.Recent(hasRecent,"等待更新"):
            failed?DataStatusText.Recent(hasRecent,"更新失败"):
            delayed?DataStatusText.Recent(hasRecent,"长时间未更新"):"更新正常";
        return new DataStatusItem {Name=name,Target=source.Target,State=state,Busy=source.IsBusy,Retry=source.Enabled&&(failed||delayed),
            TimeLabel="上次成功获取",Time=hasRecent?(DateTimeOffset?)snapshot.Updated:null,
            Detail="来源 ESPN；更新失败时保留最近赛程和已结束比分。",Warning=delayed||failed&&!networkUnavailable};
    }

    private ScheduledDataSource<LeagueSnapshot> ScheduledLeague(RefreshTargets target)
    {
        if (target==sportsSource.Target) return sportsSource;
        return footballSportsSource!=null&&target==footballSportsSource.Target?footballSportsSource:null;
    }

    private bool CanRefreshSource(RefreshTargets target,DateTime now)
    {
        if ((AllRecoveryTargets&target)==0||PortablePreview.Active||suspended||versionRollbackPid!=0||IsDisposed||Disposing||recovery.Waiting(target,now))return false;
        return modules.CanRefresh(target,now,networkUnavailable);
    }

    private bool RefreshOneSource(RefreshTargets target)
    {
        DateTime now=DateTime.UtcNow;
        if (!CanRefreshSource(target,now))return false;
        return modules.Refresh(target,now,true,networkUnavailable);
    }

    private void OpenDataStatus()
    {
        if(dataStatusOpen||settingsOpen||IsDisposed||Disposing)return;
        dataStatusOpen=true;CloseCalendar();dragCandidate=compactClickPending=false;UpdateHoverPolling();
        try
        {
            if (PortablePreview.Active)
                MessageBox.Show(this,"标有「示例」的数值由程序生成。右键「接入本机 Codex 额度」可授权或停止联网查询。隐藏额度后停止查询。可在「显示项目」添加已连接的外设。",
                    PortablePreview.Name,MessageBoxButtons.OK,MessageBoxIcon.Information);
            else
            {
                DataStatusDialog dialog=null;
                using(dialog=new DataStatusDialog(ReadDataStatus,dark,delegate{OpenStorageTools(dialog);},delegate{return health.Text;},delegate{OpenDiagnostics(dialog);},incidentHistory==null?(Action)null:delegate{OpenIncidentHistory(dialog);},
                    WatchSports&&SportsShortcutAvailable?(Action<IWin32Window>)delegate(IWin32Window owner){using(var crests=new SportsCrestsDialog(dark))crests.ShowDialog(owner);}:null,RefreshOneSource))
                {dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(this);}
            }
        }
        finally {dataStatusOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }

    private void OpenDailyTrends()
    {
        if(dataStatusOpen||settingsOpen||IsDisposed||Disposing)return;
        dataStatusOpen=true;dragCandidate=compactClickPending=false;UpdateHoverPolling();
        try {using(var dialog=new DailyTrendsDialog(trends,dark)){dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(this);}}
        finally {dataStatusOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }
    private DiagnosticSnapshot CaptureDiagnostics()
    {
        var snapshot=new DiagnosticSnapshot {DataInFlight=usageBusy||deepSeekBusy};
        if(StartupTrace.Current!=null)snapshot.Rows.Add(new DiagnosticFinding{Name="启动与恢复",Level=DiagnosticLevel.Info,Detail=StartupTrace.Current.Report()});
        using(var process=Process.GetCurrentProcess())snapshot.Rows.Add(new DiagnosticFinding {Name="程序运行快照",Level=DiagnosticLevel.Info,Detail="构建："+File.GetLastWriteTime(Application.ExecutablePath).ToString("yyyy-MM-dd HH:mm:ss")+"\r\n运行 "+(DateTime.Now-process.StartTime).TotalMinutes.ToString("0.0")+" 分钟；私有内存 "+(process.PrivateMemorySize64/1048576.0).ToString("0.00")+" MB；工作集 "+(process.WorkingSet64/1048576.0).ToString("0.00")+" MB；句柄 "+process.HandleCount+"。\r\n单次资源读数仅供排查。"});
        foreach(var row in ReadDataStatus())
        {
            var league=ScheduledLeague(row.Target);
            bool failed=row.Target==RefreshTargets.Battery ? reading.Connected==true&&reading.Error!=null :
                row.Target==RefreshTargets.Usage ? gptOpen&&usageError!=null :
                row.Target==RefreshTargets.DeepSeek ? deepSeekOpen&&(deepSeek==null||!deepSeek.Available) :
                league!=null&&league.Current!=null&&league.Current.Error!=null;
            snapshot.Rows.Add(new DiagnosticFinding {Name=row.Name+"状态",Level=row.Warning||failed?DiagnosticLevel.Attention:DiagnosticLevel.Pass,
                Detail=row.State+"\r\n"+row.TimeLabel+"："+DataStatusText.Time(row.Time)+"\r\n"+row.Detail});
        }
        var storageRows=ReadStorageStatus();string[] saveErrors={tokenReader.StorageError,deepSeekHistory.StorageError,trends.Error};for(int i=0;i<storageRows.Length;i++){var row=storageRows[i];snapshot.Rows.Add(new DiagnosticFinding {Name=row.Name+"保存",Level=saveErrors[i].Length>0?DiagnosticLevel.Error:row.Warning?DiagnosticLevel.Attention:DiagnosticLevel.Pass,Detail=row.Read+"\r\n"+row.Save+"\r\n"+row.Backup});}
        foreach(var item in new[]{new[]{"设置保存",settingsError},new[]{"每日统计保存",adaptive.Daily.StorageError}})snapshot.Rows.Add(new DiagnosticFinding {Name=item[0],Level=item[1].Length>0?DiagnosticLevel.Error:DiagnosticLevel.Pass,Detail=item[1].Length>0?item[1]:"当前未报告保存错误；目录写入另行检查。"});
        snapshot.Rows.Add(new DiagnosticFinding {Name="屏幕位置",Level=dockArea.Contains(CompactBounds())?DiagnosticLevel.Pass:DiagnosticLevel.Attention,Detail="吸附方向："+DockSide()+"；工作区："+dockArea.Width+"×"+dockArea.Height+"；小条："+CompactSize().Width+"×"+CompactSize().Height+"；绘制比例："+(scale*100).ToString("0")+"%。"});
        if(usageBusy||deepSeekBusy||sourceScheduler.IsBusy)snapshot.Rows.Add(new DiagnosticFinding {Name="同步进度",Level=DiagnosticLevel.Info,Detail="检查启动时有数据正在同步；以下为启动检查时的状态快照，来源时间不会被检查时间替代。"});
        return snapshot;
    }
    private void OpenDiagnostics(IWin32Window owner)
    {
        var service=new BackupService(AppDomain.CurrentDomain.BaseDirectory,BackupService.DefaultRoot);
        using(var dialog=new DiagnosticsDialog(CaptureDiagnostics,delegate(DiagnosticSnapshot snapshot){return service.Diagnose(snapshot);},dark)){dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(owner);}
    }
    private void OpenIncidentHistory(IWin32Window owner)
    {
        ObserveStorageIncidents(DateTime.UtcNow);
        using(var dialog=new IncidentHistoryDialog(incidentHistory,dark))
        {
            dialog.Icon=Icon;
            dialog.TopMost=TopMost;
            dialog.ShowDialog(owner);
        }
    }
    private StorageStatusItem[] ReadStorageStatus()
    {
        return new[]{
            new StorageStatusItem {Name="Token历史",Read=tokens==null||tokens.ReadAt<=0?"尚未读取":tokens.Partial?"部分记录":tokens.Available?"读取正常":"最近缓存",Save=tokenReader.StorageStatus,Backup="缓存与进度配对；可从本机日志重新核对",Warning=tokenReader.StorageError.Length>0},
            new StorageStatusItem {Name="DeepSeek历史",Read=deepSeekHistory.Points.Count==0?"暂无记录":"已有余额观测",Save=deepSeekHistory.StorageStatus,Backup=deepSeekHistory.BackupStatus,Warning=deepSeekHistory.StorageError.Length>0||deepSeekHistory.RecoveryNotice.Length>0},
            new StorageStatusItem {Name="长期趋势",Read=trends.Days.Count+" 条每日汇总",Save=trends.StorageStatus,Backup=trends.BackupStatus,Warning=trends.Error.Length>0||trends.Notice.Length>0}
        };
    }
    private void OpenStorageTools(IWin32Window owner)
    {
        var backups=new BackupService(AppDomain.CurrentDomain.BaseDirectory,BackupService.DefaultRoot);
        Func<string> create=delegate
        {
            if(usageBusy||deepSeekBusy)throw new IOException("正在同步数据，请稍后再备份。 ");
            if(!history.Flush())throw new IOException(history.StorageError);
            deepSeekHistory.Flush();if(deepSeekHistory.StorageError.Length>0)throw new IOException(deepSeekHistory.StorageError);
            if(!trends.Flush(DateTime.UtcNow))throw new IOException(trends.Error);
            if(tokenReader.StorageError.Length>0)throw new IOException(tokenReader.StorageError);
            string result=backups.Create();backups.RecordStatus("备份完成："+result);return result;
        };
        Action<string,string> restore=delegate(string path,string hash)
        {
            if(!history.Flush())throw new IOException(history.StorageError);
            string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"MouseBattery.exe");
            using(var process=Process.Start(new ProcessStartInfo(exe,"--restore-backup \""+Path.GetFullPath(path).TrimEnd('\\')+"\" --manifest "+hash+" --wait-pid "+Process.GetCurrentProcess().Id){UseShellExecute=false,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,WindowStyle=ProcessWindowStyle.Hidden})){}
            explicitExitRequested=true;BeginInvoke((MethodInvoker)delegate{Close();});
        };
        using(var dialog=new StorageToolsDialog(ReadStorageStatus,create,restore,backups,dark,OpenProgramRollback)){dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(owner);}
    }
    private static void OpenProgramRollback()
    {
        string root=AppDomain.CurrentDomain.BaseDirectory;
        string helper=Path.Combine(root,ProgramRollback.HelperName);
        BackupService.NoLinks(helper);
        using(var process=Process.Start(new ProcessStartInfo(helper) { UseShellExecute=false, WorkingDirectory=root }))
            if(process==null)throw new IOException("无法打开回退工具。");
    }

    private bool PrepareProgramExit()
    {
        if(!ProgramRollback.IsHelper(versionRollbackPid,AppDomain.CurrentDomain.BaseDirectory))
        {
            versionRollbackPid=0;
            return false;
        }
        if(usageBusy||deepSeekBusy||sourceScheduler.IsBusy)return true;
        if(!history.Flush())return false;
        deepSeekHistory.Flush();
        bool saved=trends.Flush(DateTime.UtcNow);
        SaveSettings();
        if(incidentHistory!=null)incidentHistory.Flush(DateTime.UtcNow);
        if(!saved || trends.Error.Length>0 || deepSeekHistory.StorageError.Length>0 ||
           tokenReader.StorageError.Length>0 || adaptive.Daily.StorageError.Length>0 || settingsError.Length>0 ||
           (incidentHistory!=null && incidentHistory.Pending))return false;
        explicitExitRequested=true;
        Close();
        return true;
    }
    private void OpenCoverage(int day)
    {
        if (PortablePreview.Active) { OpenDataStatus(); return; }
        if(day<0||day>=7||dataStatusOpen||settingsOpen||IsDisposed||Disposing)return;
        ObservationCoverage coverage=WeeklyView.Create(history,tokens,usage,UsageHistory.Now()).Days[day].Coverage;
        dataStatusOpen=true;dragCandidate=compactClickPending=false;UpdateHoverPolling();
        try {using(var dialog=new ObservationCoverageDialog(coverage,dark)){dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(this);}}
        finally {dataStatusOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }
    private void OpenTokenDetails()
    {
        if (PortablePreview.Active) { OpenDataStatus(); return; }
        if(dataStatusOpen||settingsOpen||IsDisposed||Disposing)return;
        dataStatusOpen=true;dragCandidate=compactClickPending=false;UpdateHoverPolling();
        try {using(var dialog=new TokenDetailsDialog(tokens,chartWeekly?highlightedHistoryBar:-1,dark)){dialog.Icon=Icon;dialog.TopMost=TopMost;dialog.ShowDialog(this);}}
        finally {dataStatusOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }

    private string ConnectionStatus()
    {
        if (!reading.Present || reading.Connected == false) return "未连接";
        if (reading.Connected == true) return reading.Charging ? "正在充电" : "蓝牙已连接";
        return "连接未知";
    }

    private void RefreshBattery()
    {
        if(!WatchMouse||suspended||recovery.Waiting(RefreshTargets.Battery,DateTime.UtcNow))return;
        nextConnectionRefresh=DateTime.UtcNow.AddSeconds(ConnectionRefreshSeconds);
        reading=DeviceBattery.Read();
        if(reading.Level.HasValue && (reading.Connected==true || !lastLevel.HasValue))lastLevel=reading.Level;
        batteryNeedsRefresh=reading.Connected!=true||!reading.Level.HasValue||reading.Error!=null;
        if(incidentHistory!=null)
        {
            if(reading.Connected==true) incidentHistory.Observe(IncidentKind.BatteryRead,batteryNeedsRefresh,DateTime.UtcNow);
            else incidentHistory.Pause(IncidentKind.BatteryRead);
        }
        if(!batteryNeedsRefresh)batteryUpdated=new DateTimeOffset(reading.QueriedAt);
        if(!batteryNeedsRefresh && !reading.Charging)
            adaptive.Battery.Observe(reading.Level.Value,UsageHistory.Now(),0);
        else adaptive.Battery.Pause();
        int wait=ScheduleBatteryReading();
        if(StartupTrace.Current!=null)StartupTrace.Current.Read("鼠标",!batteryNeedsRefresh);
        mouseSignal.Paired=reading.Present;
        mouseSignal.Observe(reading.Connected,batteryNeedsRefresh?null:reading.Level,reading.Charging,wait,DateTime.UtcNow);
        mouseSampleInterval=wait;nextBatteryRefresh=DateTime.UtcNow.AddSeconds(wait);if(!PortablePreview.Active)batteryOutput.Publish(DisplayItem.Battery);
        UpdateBatteryStatus();SaveAdaptive();
    }
    private int ScheduleBatteryReading()
    {
        if(reading.Connected!=true){batteryFailures=0;return 1800;}
        if(!batteryNeedsRefresh){batteryFailures=0;return adaptive.Daily.Seconds(adaptive.Battery);}
        batteryFailures=Math.Min(4,batteryFailures+1);
        return Math.Min(300,60*(1<<(batteryFailures-1)));
    }
    private void RefreshConnection()
    {
        if(!WatchMouse||suspended||recovery.Waiting(RefreshTargets.Battery,DateTime.UtcNow))return;
        nextConnectionRefresh = DateTime.UtcNow.AddSeconds(ConnectionRefreshSeconds);
        BatteryReading connection = DeviceBattery.ReadConnection();
        bool changed = reading.Present != connection.Present || reading.Connected != connection.Connected;
        reading.Present = connection.Present;
        reading.Connected = connection.Connected;
        if(incidentHistory!=null && reading.Connected!=true) incidentHistory.Pause(IncidentKind.BatteryRead);
        if(changed)
        {
            mouseSignal.Pause(connection.Connected);
            batteryNeedsRefresh=true;
            batteryLife.Observe(BatteryLifeStore.MouseKey,null,false,0);
            adaptive.Battery.Pause(); nextBatteryRefresh=reading.Connected==true?DateTime.MinValue:DateTime.UtcNow.AddMinutes(30);
            UpdateBatteryStatus(); SaveAdaptive();
        }
    }

    private void UpdateBatteryStatus()
    {
        bool offline = BatteryUnavailable();
        string value = lastLevel.HasValue ? lastLevel.Value + "%" : "暂无数据";
        statusItem.Text = value + " · " + ConnectionStatus() + (offline && lastLevel.HasValue ? "（最近电量）" : "");
        UpdateTooltip();
        tray.Text = Program.DisplayName + "\n鼠标 " + value + (offline ? " · " + ConnectionStatus() : "") + "\n" + DeviceBattery.DeviceName;
        Icon next = Drawing.CreateTrayIcon(lastLevel, offline);
        tray.Icon = next;
        if (trayImage != null) trayImage.Dispose();
        trayImage = next;
        ApplyAppearance();
    }

    private bool UsageUnavailable() { if(PortableQuota.Live)return usage==null||usageCached||usageError!=null;return !PortablePreview.Active && (!gptOpen || usageCached || usageError!=null || usage==null || !DataStatusText.ValidTime(DataStatusText.UnixSeconds(usage.QueriedAt),DateTimeOffset.UtcNow)); }
    private bool DeepSeekUnavailable() { return !deepSeekOpen || deepSeek==null || !deepSeek.Available; }

    private void RefreshDesktopState()
    {
        DateTime now=DateTime.UtcNow;
        DesktopClientState clients=SelectedClients();bool nextGpt=clients.GptOpen,nextDeepSeek=clients.DeepSeekOpen;
        bool changed=nextGpt!=gptOpen || nextDeepSeek!=deepSeekOpen;
        if(changed)desktopStateChangedAt=now;
        // Stay on 3 s near a transition, then relax to 5 s once both states are stable.
        nextDesktopCheck=now.AddSeconds((now-desktopStateChangedAt).TotalSeconds<60?3:5);
        if(!changed)return;
        bool gptStarted=nextGpt&&!gptOpen,deepSeekStarted=nextDeepSeek&&!deepSeekOpen;
        if(gptStarted)healthUsageQuietUntilUtc=now.AddSeconds(30);if(deepSeekStarted)healthDeepSeekQuietUntilUtc=now.AddSeconds(30);
        if(nextGpt!=gptOpen)
        {
            usageEpoch++;
            gptOpen=nextGpt;usageCached=usage!=null;usageError=null;
            adaptive.Five.Pause();adaptive.Week.Pause();
            nextUsageRefresh=nextGpt?DateTime.MinValue:DateTime.MaxValue;
        }
        if(deepSeekOpen!=nextDeepSeek){deepSeekEpoch++;adaptive.DeepSeek.Pause();}
        deepSeekOpen=nextDeepSeek;
        if(incidentHistory!=null)
        {
            if(!gptOpen) incidentHistory.Pause(IncidentKind.CodexRead);
            if(!deepSeekOpen) incidentHistory.Pause(IncidentKind.DeepSeekRead);
        }
        bool previousChart=chartDeepSeek;
        chartDeepSeek=DeepSeekChart.Select(chartDeepSeek,nextGpt,nextDeepSeek,gptStarted,deepSeekStarted);
        NormalizeHistory();
        if(chartDeepSeek!=previousChart){ClearHoverTarget();ClearViewFeedback();highlightedHistoryBar=-1;weeklyResetScroll=0;}
        if(deepSeek!=null)deepSeek.ClientOpen=deepSeekOpen;
        if(WatchBalance)nextDeepSeekRefresh=DateTime.MinValue;
        ApplyAppearance();WriteClientStatus();SaveAdaptive();
    }
    private void RefreshDeepSeek()
    {
        if(!WatchBalance || deepSeekBusy || suspended || recovery.Waiting(RefreshTargets.DeepSeek,DateTime.UtcNow) || IsDisposed || Disposing)return;
        deepSeekBusy=true;nextDeepSeekRefresh=DateTime.UtcNow.AddSeconds(30);
        bool open=deepSeekOpen;int epoch=deepSeekEpoch;
        balanceRead=new CancellationTokenSource();var cancel=balanceRead.Token;
        ThreadPool.QueueUserWorkItem(delegate
        {
            DeepSeekBalance next=SourceReadContext.Run(cancel,()=>DeepSeekBalanceReader.Read(open));
            try
            {
                if(IsDisposed || Disposing)return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if(IsDisposed || Disposing)return;
                    CompleteDeepSeek(epoch,next);
                });
            }
            catch(InvalidOperationException) { }
        });
    }
    private void CompleteDeepSeek(int epoch,DeepSeekBalance next)
    {
        deepSeekBusy=false;
        if(balanceRead!=null){balanceRead.Dispose();balanceRead=null;}
        if(!WatchBalance)return;
        if(epoch!=deepSeekEpoch||next==null){nextDeepSeekRefresh=recovery.RetryAt(DateTime.UtcNow);ApplyAppearance();return;}
        deepSeek=next;deepSeek.ClientOpen=deepSeekOpen;
        if(StartupTrace.Current!=null)StartupTrace.Current.Read("DeepSeek",deepSeek.Available&&deepSeekOpen);
        if(incidentHistory!=null && deepSeekOpen) incidentHistory.Observe(IncidentKind.DeepSeekRead,!deepSeek.Available,DateTime.UtcNow);
        if(deepSeek.Available)balanceOutput.Publish(deepSeek);
        else adaptive.DeepSeek.Pause();
        int wait=!deepSeekOpen?300:deepSeek.Available?adaptive.Daily.Seconds(adaptive.DeepSeek):30;
        nextDeepSeekRefresh=DateTime.UtcNow.AddSeconds(wait);
        if(!deepSeek.Available)ApplyAppearance();WriteClientStatus();SaveAdaptive();
    }
    private void ReviewDailyRefresh(bool manual)
    {
        if((!WatchMouse&&!WatchQuota&&!WatchBalance)||refreshPromptOpen || closePromptOpen || settingsOpen || dataStatusOpen || suspended || dragging || (!manual && (!widgetVisible || fullscreenHidden || menu.Visible || trayMenu.Visible || CalendarOpen || StripMenuOpen || StripSorting)) || IsDisposed || Disposing)return;
        DateTime today=DateTime.Today;
        // Once prompted, automatic checks cannot show anything else today.
        // Manual review still builds a current proposal immediately.
        if(!manual && adaptive.Daily.Data.LastPromptDay==today.ToString("yyyy-MM-dd"))return;
        DailyRefreshProposal proposal=adaptive.Daily.Proposal(today);
        proposal.Rows.RemoveAll(row=>row.Rate==adaptive.Battery?!WatchMouse:
            row.Rate==adaptive.Five?!Watching(DisplayItem.FiveHour):
            row.Rate==adaptive.Week?!Watching(DisplayItem.Week):!WatchBalance);
        if(proposal.Rows.Count==0)return;
        if(!manual && !adaptive.Daily.ShouldPrompt(today,proposal))return;
        refreshPromptOpen=true;
        try
        {
            if(!adaptive.Daily.MarkPrompted(today))return;
            using(var prompt=new DailyRefreshPrompt(proposal))
            {
                bool apply=prompt.ShowDialog(this)==DialogResult.OK;
                if(!adaptive.Daily.Decide(proposal,apply,DateTime.Today))
                {
                    MessageBox.Show(this,"本次设置未能应用，继续使用原间隔。请稍后从右键菜单重试。","每日刷新建议",MessageBoxButtons.OK,MessageBoxIcon.Information);
                    return;
                }
                if(apply)
                {
                    // Re-schedule only after explicit confirmation; do not force a quota query.
                    DateTime now=DateTime.UtcNow;
                    if(WatchMouse && reading.Connected==true && proposal.Rows.Exists(row=>row.Rate==adaptive.Battery&&row.Current!=row.Proposed)){
                        mouseSignal.Interval=adaptive.Daily.Seconds(adaptive.Battery);
                        nextBatteryRefresh=now.AddSeconds(mouseSignal.Interval);
                    }
                    if(gptOpen && !usageBusy && proposal.Rows.Exists(row=>(row.Rate==adaptive.Five||row.Rate==adaptive.Week)&&row.Current!=row.Proposed))nextUsageRefresh=now.AddSeconds(ActiveQuotaSeconds(usage));
                    if(deepSeekOpen && !deepSeekBusy && deepSeek!=null && deepSeek.Available && proposal.Rows.Exists(row=>row.Rate==adaptive.DeepSeek&&row.Current!=row.Proposed))
                        nextDeepSeekRefresh=now.AddSeconds(adaptive.Daily.Seconds(adaptive.DeepSeek));
                }
                SaveAdaptive();
            }
        }
        finally {refreshPromptOpen=false;leaveSince=DateTime.MinValue;}
    }
    private sealed class StatusWriter
    {
        private string last;
        private DateTime saved,modified;
        internal void WriteAllText(string path,string text,Encoding encoding)
        {
            string body=text.Substring(text.IndexOf('\n')+1);
            DateTime now=DateTime.UtcNow;
            if(last==body&&now>=saved&&now<saved.AddMinutes(1)&&File.Exists(path)&&File.GetLastWriteTimeUtc(path)==modified)return;
            File.WriteAllText(path,text,encoding);
            modified=File.GetLastWriteTimeUtc(path);last=body;saved=now;
        }
    }
    private readonly StatusWriter adaptiveStatus=new StatusWriter(),clientStatus=new StatusWriter();
    private void SaveAdaptive()
    {
        adaptive.Save();
        try { adaptiveStatus.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"自适应更新状态.txt"),
            adaptive.Report(WatchMouse?nextBatteryRefresh:DateTime.MaxValue,WatchQuota?nextUsageRefresh:DateTime.MaxValue,WatchBalance?nextDeepSeekRefresh:DateTime.MaxValue),Encoding.UTF8); } catch { }
    }

    private void WriteClientStatus()
    {
        try
        {
            clientStatus.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"client-status.txt"),
                DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")+"\r\nGPT："+(!WatchQuota?"已隐藏，暂停查询":gptOpen?"已启动":"未启动")+(WatchQuota?"\r\n额度："+UsageCaption():"")+
                "\r\nDeepSeek："+(!WatchBalance?"已隐藏，暂停查询":(deepSeek==null?"尚未读取":deepSeek.Amount+" · "+deepSeek.Status)+"\r\nDeepSeek 历史："+deepSeekHistory.StorageStatus),Encoding.UTF8);
        }
        catch { }
    }

    private void RefreshAll()
    {
        if (PortablePreview.Active) { RefreshModules(DateTime.UtcNow,true); return; }
        if(suspended||versionRollbackPid!=0)return;
        DateTime now=DateTime.UtcNow;
        if(networkUnavailable){nextNetworkProbe=DateTime.MinValue;CheckNetworkFallback(now);}
        recovery.Expedite(now);DispatchRecovery(now);
        RefreshModules(now,true);if(pollingEnabled)WriteClientStatus();
    }

    // Reuse the exact node located by the last connected-device scan. In between
    // regular scans only read the OS battery property of active headphones.
    private void PollPeripherals(DateTime now)
    {
        if(!widgetVisible||displayItems.VisibleDeviceKeys.Length==0||peripheralBusy||suspended||Disposing||IsDisposed)return;
        if(now>=nextPeripheral){RefreshPeripheral();return;}
        if(now<nextHeadset)return;
        var targets=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var key in displayItems.VisibleDeviceKeys)
        {
            var item=peripherals[key];
            if(item.Live&&item.Headset&&item.BatteryNode!=null)targets[key]=item.BatteryNode;
        }
        nextHeadset=DateTime.MaxValue;
        if(targets.Count!=0)QueuePeripheralRead(displayItems.VisibleDeviceKeys,targets);
    }
    private void RefreshPeripheral()
    {
        var keys = displayItems.VisibleDeviceKeys;
        if (!widgetVisible || keys.Length == 0 || peripheralBusy || suspended || IsDisposed || Disposing) return;
        nextPeripheral=DateTime.UtcNow.AddSeconds(15);
        QueuePeripheralRead(keys,null);
    }
    private void QueuePeripheralRead(string[] keys,Dictionary<string,string> targets)
    {
        peripheralBusy=true;
        nextHeadset=DateTime.UtcNow.AddSeconds(5);
        int generation=peripheralGeneration;
        ThreadPool.QueueUserWorkItem(delegate
        {
            PeripheralInventory inventory;
            try{inventory=targets==null?scanPeripherals(keys):WindowsPeripherals.ReadHeadsets(targets);}
            catch(Exception){inventory=new PeripheralInventory();}
            try
            {
                if(IsDisposed||!IsHandleCreated)return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if(!IsDisposed)CommitPeripheral(generation,inventory,targets);
                });
            }
            catch(InvalidOperationException) { }
        });
    }

    private void CompletePeripheral(int generation,PeripheralInventory inventory)
    {CommitPeripheral(generation,inventory,null);}

    private void CommitPeripheral(int generation,PeripheralInventory inventory,Dictionary<string,string> targets)
    {
        peripheralBusy=false;
        if (!widgetVisible || generation != peripheralGeneration || suspended) return;
        if(targets!=null&&(!inventory.Available||nextPeripheral==DateTime.MinValue))
        {nextPeripheral=DateTime.MinValue;return;}
        bool redraw = false;
        var now = DateTime.UtcNow;
        foreach (string key in displayItems.VisibleDeviceKeys)
        {
            if(targets!=null&&!targets.ContainsKey(key))continue;
            var previous = peripherals[key];
            var reading = PeripheralReading.Describe(inventory, key, previous.Recent, now);
            reading.Signal=previous.Signal??new BatterySignal();
            var endpoint=inventory.Available?inventory.Devices.Find(d=>d.Key==key):null;
            reading.Signal.Paired=endpoint!=null&&endpoint.Connected==false;
            bool? connected=endpoint!=null?endpoint.Connected:null;
            int failures=reading.Signal.Failures;
            reading.Signal.Observe(connected,reading.Live?reading.Battery:null,reading.Charging,
                reading.Headset&&reading.BatteryNode!=null?5:15,now);
            if(failures<3&&reading.Signal.Failures==3)redraw=true;
            peripherals[key] = reading;
            if(StartupTrace.Current!=null)StartupTrace.Current.Read("外设",reading.Live);
        
            if (previous.Status != reading.Status || previous.Battery != reading.Battery || previous.Live!=reading.Live||previous.Charging!=reading.Charging||previous.Headset!=reading.Headset) redraw = true;
        }
        SavePeripheral(false);
        if(batteryOutput!=null)
            foreach(var deviceItem in displayItems.Devices)
                if(displayItems.Shows(deviceItem)&&(targets==null||targets.ContainsKey(displayItems.DeviceKey(deviceItem))))
                batteryOutput.Publish(deviceItem);
        if (redraw)
        {
            ClearHoverTarget();
            ApplyAppearance();
        }
    }

    private void SavePeripheral(bool closing, bool layoutChanged = false)
    {
        if (peripherals.Count == 0 && writtenPeripherals.Count == 0) return;
        var records = new List<PeripheralCache>();
        bool save = layoutChanged;
        foreach (var item in displayItems.Devices)
        {
            var record = peripherals[displayItems.DeviceKey(item)].Recent;
            if (record == null) continue;
            records.Add(record);
            PeripheralCache previous;
            if (!writtenPeripherals.TryGetValue(record.Key, out previous) || record.Battery != previous.Battery)
            {
                save = true;
                continue;
            }
            long elapsed = record.ReadAt - previous.ReadAt;
            if (elapsed < 0 || elapsed >= TimeSpan.TicksPerMinute * 5 || (closing && elapsed != 0)) save = true;
        }
        if (records.Count == 0 && writtenPeripherals.Count == 0) return;
        if (!save && records.Count == writtenPeripherals.Count) return;
        try
        {
            PeripheralCacheFile.Save(peripheralFile, records);
            writtenPeripherals.Clear();
            foreach (var record in records) writtenPeripherals.Add(record.Key, record);
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
    }

    private void UpdatePeripheralSelection(DisplayItems previous)
    {
        var wasVisible = new HashSet<string>(previous.VisibleDeviceKeys, StringComparer.Ordinal);
        var nowVisible = new HashSet<string>(displayItems.VisibleDeviceKeys, StringComparer.Ordinal);
        var updated = new Dictionary<string, PeripheralReading>(StringComparer.Ordinal);
        foreach (var item in displayItems.Devices)
        {
            string key = displayItems.DeviceKey(item);
            PeripheralReading reading;
            peripherals.TryGetValue(key, out reading);
            if (reading == null || wasVisible.Contains(key) != nowVisible.Contains(key))
                reading = PeripheralReading.Describe(null, key, reading == null ? null : reading.Recent, DateTime.UtcNow);
            updated.Add(key, reading);
        }
        peripherals = updated;
        if (!wasVisible.SetEquals(nowVisible))
        {
            peripheralGeneration++;
            nextPeripheral = DateTime.MinValue;
        }
        foreach(var key in wasVisible)
            if(!nowVisible.Contains(key))batteryLife.Observe(key,null,false,0);
        batteryLife.Retain(displayItems);
        SavePeripheral(false, true);
    }

    private string PeripheralDetails(DisplayItem item)
    {
        bool mouse = item == DisplayItem.Battery;
        string key = mouse ? BatteryLifeStore.MouseKey : displayItems.DeviceKey(item);
        DeviceDischarge stats = batteryLife.Get(key);
        var value = SelectedValue(item);
        PeripheralReading device = null;
        if (!mouse) peripherals.TryGetValue(key,out device);
        bool charging = !value.Quiet && (mouse ? reading.Charging : device!=null && device.Charging);
        string status = mouse && !value.Quiet ? (charging ? "充电中" : "已连接") : value.Detail;
        string text = value.Value + " · " + status;
        DateTime? time = mouse && batteryUpdated.HasValue ? (DateTime?)batteryUpdated.Value.UtcDateTime : null;
        if (device!=null && device.Recent!=null)
            time = new DateTime(device.Recent.ReadAt,DateTimeKind.Utc);
        if (!time.HasValue && stats!=null && stats.LastRead>0)
            time = DockDrawing.BeijingTime(stats.LastRead).UtcDateTime;
        if (time.HasValue)
            text+="\r\nWindows 电量读取（北京）  "+time.Value.AddHours(8).ToString("MM-dd HH:mm:ss");
        string step=stats==null?"":stats.Step();
        if (step.Length>0) text+="\r\n"+step;
        if (!value.Quiet && !charging && !PortablePreview.Active && value.Value!="—")
        {
            bool days = mouse || (device!=null && !device.Headset &&
                (displayItems.DeviceGlyph(item)==PeripheralGlyph.Keyboard || displayItems.DeviceGlyph(item)==PeripheralGlyph.Mouse));
            text+="\r\n"+(stats==null?"预计续航  ·  正在积累掉电记录":stats.Estimate(days));
        }
        return text;
    }

    private WidgetTarget BatteryTarget(DisplayItem item,RectangleF bounds,bool compact)
    {
        string model = displayItems.ModelName(item);
        string title = displayItems.HasAlias(item) ? displayItems.Label(item)+" · "+model : model;
        string text = title+"\r\n"+PeripheralDetails(item);
        if (compact)
        {
            foreach(var other in displayItems.PinnedPeripherals)
            {
                if (other == item) continue;
                var value=SelectedValue(other);
                text+="\r\n"+displayItems.ModelName(other)+"  "+value.Value+(value.Quiet?" · 最近记录":"");
            }
        }
        return new WidgetTarget {Action=compact?WidgetAction.None:WidgetAction.PeripheralDetails,
            Index=(int)item,Bounds=bounds,Hint=text,ShowTooltip=true,BatteryTip=true};
    }

    private void PostSourceCompletion(Action completion)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try
        {
            BeginInvoke((MethodInvoker)delegate
            {
                if (!IsDisposed && !Disposing) completion();
            });
        }
        catch (InvalidOperationException) { }
    }
    private bool FocusHour
    {
        get { return hoverTarget.Action == WidgetAction.Metric && hoverTarget.Index == 0 && !chartDeepSeek && !chartWeekly; }
    }

    private void PaintForecast(Graphics g)
    {
        if (!displayItems.HasCodex || PortablePreview.Active || usageBusy || UsageUnavailable() || usage.Unavailable) return;
        long now = UsageHistory.Now();
        if (forecast == null || forecastSource != usage || forecastSelection != displayItems || forecastMinute != now / 60)
        {
            forecastSource = usage;
            forecastSelection = displayItems;
            forecastMinute = now / 60;
            forecast = QuotaForecast.Create(history,usage,displayItems.Shows(DisplayItem.FiveHour),
                displayItems.Shows(DisplayItem.Week),now);
        }
        var layout = displayItems.Layout;
        var frame = displayItems.ClassicPanel ? WidgetLayout.CodexFrame : layout.Frames[layout.FirstPeriod];
        DashboardDrawing.Forecast(g,frame,dark,forecast);
    }

    private string UsageCaption()
    {
        if (PortablePreview.Active) return "Codex 剩余 · "+(PortableQuota.Live?PortableStatus():"示例");
        if (!gptOpen) return "Codex 剩余 · GPT未启动 / 最近记录";
        if (usageBusy) return "Codex 剩余 · 更新中";
        if (usageError!=null) return "Codex 剩余 · 更新失败 / 最近记录";
        if (UsageUnavailable()&&usage!=null) return "Codex 剩余 · 最近记录";
        return usage == null ? "Codex 剩余 · 未获取" : "Codex 剩余用量";
    }

    private void RefreshUsage()
    {
        if (!WatchQuota || usageBusy || suspended || networkUnavailable || recovery.Waiting(RefreshTargets.Usage,DateTime.UtcNow) || IsDisposed || Disposing) return;
        if (!gptOpen) { usageCached=usage!=null; nextUsageRefresh=DateTime.MaxValue; ApplyAppearance(); return; }
        usageBusy = true;
        int epoch=usageEpoch;
        quotaRead=new CancellationTokenSource();var cancel=quotaRead.Token;
        nextUsageRefresh = DateTime.UtcNow.AddSeconds(UsageRefreshSeconds);
        ApplyAppearance();
        UpdateTooltip();
        ThreadPool.QueueUserWorkItem(delegate
        {
            UsageSnapshot next = null;
            TokenSnapshot nextTokens=null;
            string error = null;
            try { next=SourceReadContext.Run(cancel,usageReader.Read); }
            catch { error = "读取失败，请确认 Codex 已登录且网络正常。"; }
            try {if(epoch==Volatile.Read(ref usageEpoch))nextTokens=SourceReadContext.Run(cancel,()=>tokenReader.Read(UsageHistory.Now()));} catch {nextTokens=tokenReader.Snapshot;nextTokens.Available=false;}
            try
            {
                if (IsDisposed || Disposing) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed || Disposing) return;
                    CompleteUsage(epoch,next,nextTokens,error);
                });
            }
            catch (InvalidOperationException) { }
        });
    }

    private void CompleteUsage(int epoch,UsageSnapshot next,TokenSnapshot nextTokens,string error)
    {
        usageBusy=false;
        if(quotaRead!=null){quotaRead.Dispose();quotaRead=null;}
        if(!WatchQuota)return;
        if(epoch!=usageEpoch){nextUsageRefresh=recovery.RetryAt(DateTime.UtcNow);ApplyAppearance();return;}
        if(nextTokens!=null){tokens=nextTokens;trends.Observe(tokens);}
        if(StartupTrace.Current!=null)StartupTrace.Current.Read("Token",nextTokens!=null&&!nextTokens.Partial&&nextTokens.ReadAt>0);
        if(next!=null&&!DataStatusText.ValidTime(DataStatusText.UnixSeconds(next.QueriedAt),DateTimeOffset.UtcNow))
        {next=null;error="返回的数据时间无效，保留最近记录。";}
        usageError=gptOpen?error:null;
        if(incidentHistory!=null && gptOpen) incidentHistory.Observe(IncidentKind.CodexRead,next==null,DateTime.UtcNow);
        if(next!=null&&gptOpen)
        {
            // One Codex reply contains both windows. Store and sample only the requested periods.
            if(!Watching(DisplayItem.FiveHour))next.FiveHour=null;
            if(!Watching(DisplayItem.Week))next.Weekly=null;
            usageFailures=0;usage=next;usageCached=false;
            if(StartupTrace.Current!=null)StartupTrace.Current.Read("Codex",next.FiveHour!=null||next.Weekly!=null);
            quotaOutput.Publish(next);
        }
        else
        {
            adaptive.Five.Pause();adaptive.Week.Pause();
            if(gptOpen)usageFailures=Math.Min(usageFailures+1,4);
            if(usage!=null)usageCached=true;
        }
        nextUsageRefresh=gptOpen?DateTime.UtcNow.AddSeconds(usageFailures>0?UsageRetrySeconds(usageFailures):ActiveQuotaSeconds(usage)):DateTime.MaxValue;
        if(next==null||!gptOpen)ApplyAppearance();WriteClientStatus();SaveAdaptive();UpdateTooltip();
    }

    internal static int UsageRetrySeconds(int failures)
    {
        return failures <= 0 ? UsageRefreshSeconds : Math.Min(300, UsageRefreshSeconds * (1 << Math.Min(failures, 4)));
    }

    private void UpdateTooltip()
    {
        bool offline = IsOffline();
        string value = lastLevel.HasValue ? lastLevel.Value + "%" : "暂无数据";
        string state = offline ? ConnectionStatus() + "（显示最近电量）" : (reading.Charging ? "正在充电" : "Windows 电量记录");
        string description = DeviceBattery.DeviceName + "\n电量：" + value + "\n" + state
            + "\n电量查询：" + reading.QueriedAt.ToString("HH:mm:ss")
            + "\n\nCodex 剩余用量" + (usageCached ? "（缓存）" : "")
            + "\n5 小时：" + UsageSnapshot.PercentText(usage == null ? null : usage.FiveHour)
            + " · 重置 " + (usage == null || usage.FiveHour == null ? "--" : usage.FiveHour.ResetText(false))
            + "\n1 周：" + UsageSnapshot.PercentText(usage == null ? null : usage.Weekly)
            + " · 重置 " + (usage == null || usage.Weekly == null ? "--" : usage.Weekly.ResetText(true));
        if (usage != null)
        {
            description += "\n上次成功获取：" + DataStatusText.Time(DataStatusText.UnixSeconds(usage.QueriedAt));
        }
        if (usageBusy) description += "\n正在更新用量…";
        if (!string.IsNullOrEmpty(usageError)) description += "\n" + usageError;
        description += "\n\n" + (positionLocked ? "位置已锁定 · 双击刷新 · 右键解锁" : "拖动移动 · 双击刷新 · 右键菜单");
        tip.SetToolTip(this, hoverTarget.BatteryTip||dockEnabled&&!dockExpanded&&hoverTarget.ShowTooltip?string.Empty:hoverTarget.Hint??string.Empty);
        usageStatusItem.Text = usageBusy ? "正在更新 Codex 用量…" :
            "5 小时剩余 " + UsageSnapshot.PercentText(usage == null ? null : usage.FiveHour)
            + " · 1 周剩余 " + UsageSnapshot.PercentText(usage == null ? null : usage.Weekly)
            + (usageCached ? "（缓存）" : "");
    }

    private void ReadTheme()
    {
        if (themeMode == "Dark") { dark = true; return; }
        if (themeMode == "Light") { dark = false; return; }
        dark = false;
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            { if (key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0) dark = true; }
        }
        catch { }
    }

    private void CreateAppearanceMenus()
    {
        foreach (OpacityRule rule in IndicatorRules())
        {
            CreateIndicatorOpacityMenu(rule);
            opacityMenu.DropDownItems.Add(rule.Menu);
        }
        opacityMenu.DropDownItems.Add(new ToolStripSeparator());
        opacityMenu.DropDownItems.Add(backgroundOpacityMenu);
        opacityInfo.Enabled = false;
        backgroundOpacityMenu.DropDownItems.Add(opacityInfo);
        automaticOpacityItem.Click += delegate
        {
            automaticOpacity = !automaticOpacity;
            ApplyAppearance();
            SaveSettings();
        };
        backgroundOpacityMenu.DropDownItems.Add(automaticOpacityItem);
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (int percent in new int[] { 10, 30, 50, 60, 70, 80, 90, 100 })
        {
            int selectedPercent = percent;
            ToolStripMenuItem item = new ToolStripMenuItem("固定 " + percent + "%" + (percent == 100 ? "（完全不透明）" : ""));
            item.Tag = percent;
            item.Click += delegate
            {
                fixedOpacity = selectedPercent;
                automaticOpacity = false;
                ApplyAppearance();
                SaveSettings();
            };
            backgroundOpacityMenu.DropDownItems.Add(item);
        }
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripSeparator());
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripMenuItem("80–100% → 普通60% / 彩色80%") { Enabled = false });
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripMenuItem("50–79% → 普通70% / 彩色90%") { Enabled = false });
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripMenuItem("20–49% → 普通80% / 彩色100%") { Enabled = false });
        backgroundOpacityMenu.DropDownItems.Add(new ToolStripMenuItem("0–19% → 普通90% / 彩色100%") { Enabled = false });

        nightItem.Click += delegate { SetTheme("Dark"); };
        dayItem.Click += delegate { SetTheme("Light"); };
        systemThemeItem.Click += delegate { SetTheme("System"); };
        themeMenu.DropDownItems.Add(nightItem);
        themeMenu.DropDownItems.Add(dayItem);
        themeMenu.DropDownItems.Add(systemThemeItem);
    }

    private OpacityRule[] IndicatorRules()
    {
        return new OpacityRule[] { mouseOpacityRule, fiveHourOpacityRule, weeklyOpacityRule };
    }

    private void CreateIndicatorOpacityMenu(OpacityRule rule)
    {
        rule.Info.Enabled = false;
        rule.Menu.DropDownItems.Add(rule.Info);
        rule.Menu.DropDownItems.Add(rule.AutomaticItem);
        rule.AutomaticItem.Click += delegate
        {
            rule.Automatic = !rule.Automatic;
            ApplyAppearance();
            SaveSettings();
        };
        rule.Menu.DropDownItems.Add(new ToolStripSeparator());
        foreach (int percent in new int[] { 10, 30, 50, 60, 70, 80, 90, 100 })
        {
            int selected = percent;
            ToolStripMenuItem choice = new ToolStripMenuItem("固定 " + percent + "%");
            choice.Tag = percent;
            choice.Click += delegate
            {
                rule.FixedPercent = selected;
                rule.Automatic = false;
                ApplyAppearance();
                SaveSettings();
            };
            rule.Menu.DropDownItems.Add(choice);
        }
    }

    private void SetTheme(string mode)
    {
        themeMode = mode;
        ApplyAppearance();
        SaveSettings();
    }

    internal static double BatteryOpacity(int? level)
    {
        return Drawing.RemainingOpacity(level.HasValue ? (double?)level.Value : null);
    }

    private void ApplyAppearance()
    {
        if(batchingRefresh){pendingAppearance=true;return;}
        RefreshHealth(DateTime.UtcNow);
        ReadTheme();
        if(usage!=null)usage.Unavailable=UsageUnavailable();
        overallOpacity = automaticOpacity ? BatteryOpacity(lastLevel) : fixedOpacity / 100.0;
        mouseOpacity = mouseOpacityRule.Resolve(lastLevel.HasValue ? (double?)lastLevel.Value : null);
        if (IsOffline()) mouseOpacity = Math.Max(0.8, mouseOpacity);
        fiveHourOpacity = fiveHourOpacityRule.Resolve(usage == null || usage.FiveHour == null ? (double?)null : usage.FiveHour.RemainingPercent);
        weeklyOpacity = weeklyOpacityRule.Resolve(usage == null || usage.Weekly == null ? (double?)null : usage.Weekly.RemainingPercent);
        mouseOpacityRule.UpdateMenu(mouseOpacity);
        fiveHourOpacityRule.UpdateMenu(fiveHourOpacity);
        weeklyOpacityRule.UpdateMenu(weeklyOpacity);
        int opacityPercent = (int)Math.Round(overallOpacity * 100);
        opacityInfo.Text = "背景与日期 " + opacityPercent + "%" + (automaticOpacity ? "（随鼠标电量）" : "（固定）");
        automaticOpacityItem.Checked = automaticOpacity;
        foreach (ToolStripItem item in backgroundOpacityMenu.DropDownItems)
        {
            ToolStripMenuItem choice = item as ToolStripMenuItem;
            if (choice != null && choice.Tag is int) choice.Checked = !automaticOpacity && (int)choice.Tag == fixedOpacity;
        }
        nightItem.Checked = themeMode == "Dark";
        dayItem.Checked = themeMode == "Light";
        systemThemeItem.Checked = themeMode == "System";
        if (!renderedDark.HasValue || renderedDark.Value != dark)
        {
            menu.Renderer = new ToolStripProfessionalRenderer(new WidgetMenuColors(dark));
            trayMenu.Renderer = new ToolStripProfessionalRenderer(new WidgetMenuColors(dark));
            StyleMenu(menu.Items);
            StyleMenu(trayMenu.Items);
            menu.BackColor = dark ? Color.FromArgb(31, 36, 44) : Color.FromArgb(249, 251, 253);
            menu.ForeColor = dark ? Color.FromArgb(242, 246, 249) : Color.FromArgb(27, 42, 54);
            trayMenu.BackColor = menu.BackColor;
            trayMenu.ForeColor = menu.ForeColor;
            renderedDark = dark;
        }
        string value = lastLevel.HasValue ? lastLevel.Value + "%" : "暂无数据";
        DateTime currentDate = DateTime.Now;
        if (calendarDate != currentDate.Date && calendarPopup != null) calendarPopup.UpdateToday(currentDate);
        calendarDate = currentDate.Date;
        bool compact=dockEnabled&&!dockExpanded;
        if(displayItems.ClassicPanel&&!compact)
        {
        var day = ChinaCalendar.For(currentDate);
        AccessibleName = "日期 " + day.FullDate + "，" + day.Detail
            + "，鼠标电量 " + value + (IsOffline() ? "，" + ConnectionStatus() + "（显示最近电量）" : "")
            + "，背景不透明度 " + opacityPercent + "%"
            + "，鼠标不透明度 " + OpacityText(mouseOpacity)
            + "，5小时不透明度 " + OpacityText(fiveHourOpacity)
            + "，1周不透明度 " + OpacityText(weeklyOpacity)
            + (taskbarCollapsed ? "，任务栏按钮已收起，桌面继续显示" : "，任务栏按钮显示中")
            + (dark ? "，黑夜模式" : "，白天模式")
            + (positionLocked ? "，位置已锁定" : "，位置可拖动")
            + "，5小时剩余 " + UsageSnapshot.PercentText(usage == null ? null : usage.FiveHour)
            + "，1周剩余 " + UsageSnapshot.PercentText(usage == null ? null : usage.Weekly)
            + (usageCached ? "，用量为缓存" : "");
        AccessibleName += dockEnabled && !dockExpanded ? (dockFree ? "，自由放置小条" : "，边缘小条")+(hoverExpand?"，悬停1秒展开":"，点击展开") : "，展开面板，含额度消耗记录";
        if(expansionLocked)AccessibleName += "，展开已锁定";
        AccessibleName += "，" + (sports == null ? SportsLeague.Active.ScheduleName + "加载中" : sports.Summary());
        if (SportsLeague.Dual) AccessibleName += "，" + (FootballSports==null?"英超赛程加载中":FootballSports.Summary());
        AccessibleName += "，"+UsageCaption()+"，DeepSeek "+(deepSeek==null?"尚未读取":deepSeek.Amount+" "+deepSeek.Status);
        }
        else
        {
            var description=new StringBuilder(compact?"余量监控小条":"余量监控展开面板");
            foreach(var item in compact?displayItems.CompactItems:displayItems.Panel)
            {
                if(compact&&DisplayItems.PeripheralRow(item))
                {description.Append("，").Append(PeripheralSummary(FeaturedPeripheral()??item));continue;}
                if (item == DisplayItem.CodexQuota)
                {
                    description.Append("，").Append(CodexStripReading(DisplayItem.FiveHour))
                        .Append("，").Append(CodexStripReading(DisplayItem.Week));
                    continue;
                }
                var reading=SelectedValue(item);
                description.Append("，").Append(displayItems.Label(item)).Append(' ').Append(reading.Value).Append(' ').Append(reading.Detail);
            }
            string label=description.ToString();if(AccessibleName!=label)AccessibleName=label;
        }
        AccessibleDescription="双击刷新，右键设置；点击更新详情查看数据状态与时间；点击周图日期或有效时长，查看额度未覆盖时段。"+(WatchBalance?"DeepSeek："+deepSeekHistory.StorageStatus:"")+(health.Level==WidgetHealthLevel.None?"":"。状态提示："+health.Text);
        appearanceReady = true;
        RenderAppearance(compact);
    }

    private static string OpacityText(double value)
    {
        return (int)Math.Round(value * 100) + "%，彩色 " + (int)Math.Round(Drawing.ColorOpacity(value) * 100) + "%";
    }

    private void StyleMenu(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = dark ? Color.FromArgb(242, 246, 249) : Color.FromArgb(27, 42, 54);
            ToolStripMenuItem submenu = item as ToolStripMenuItem;
            if (submenu != null && submenu.HasDropDownItems)
            {
                submenu.DropDown.BackColor = dark ? Color.FromArgb(31, 36, 44) : Color.FromArgb(249, 251, 253);
                StyleMenu(submenu.DropDownItems);
            }
        }
    }

    private void ApplyRegion()
    {
        var layout = CompactLayout();
        bool compact = dockEnabled && !dockExpanded;
        using (GraphicsPath path = compact ? layout.Outline(0) :
            Drawing.Rounded(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),16*scale))
        {
            if (compact)
                using (var pixels = new Matrix(scale, 0, 0, scale, 0, 0)) path.Transform(pixels);
            Region previous = Region;
            Region = new Region(path);
            if (previous != null) previous.Dispose();
        }
    }

    private void DefaultPosition()
    {
        var primary = DisplayPlacement.Describe(Screen.PrimaryScreen);
        Rectangle area = primary.Work;
        scale = DisplayPlacement.TargetScale(primary, scale);
        dockEnabled = true; dockExpanded = false;
        dockFree = dockTop = dockBottom = false; dockRight = true; dockCorner = DockCorner.None;
        dockArea = area;
        displayDevice=primary.Device;
        ClientSize = CompactSize();
        dockX = area.Right - ClientSize.Width;
        dockY = area.Top + (int)Math.Round(4*scale);
        Location = new Point(dockX,dockY);
    }

    private void LoadSettings()
    {
        restoring = true;
        cornerLayouts.Clear();
        DefaultPosition();
        hoverExpand = true; expansionLocked = false; TopMost = false;
        fullscreenAutoHide = true;
        widgetVisible=true;taskbarCollapsed=false;positionLocked=!PortablePreview.Active;
        try
        {
            if (File.Exists(settingsFile))
            {
                string[] lines = File.ReadAllLines(settingsFile);
                int x = Left, y = Top;
                Rectangle savedArea=Rectangle.Empty;float savedScale=scale;
                foreach (string line in lines)
                {
                    foreach (OpacityRule rule in IndicatorRules()) rule.LoadLine(line);
                    if (line == "TaskbarCollapsed=True") taskbarCollapsed = true;
                    if (line == "WidgetVisible=False") widgetVisible = false;
                    if (line == "HistoryCollapsed=True") historyCollapsed = true;
                    // Legacy always-expanded layouts migrate to a compact strip.
                    if (line == "ExpansionMode=Click") hoverExpand = false;
                    if (line == "ExpansionMode=Locked") { expansionLocked = true; hoverExpand = false; }
                    if (line == "DockSide=Free") dockFree = true;
                    if (line == "DockSide=Bottom") dockBottom = true;
                    if (line == "DockHorizontal=True" && dockFree) dockTop = true;
                    if (line == "DockSide=Top") dockTop = true;
                    if (line == "DockSide=Left") dockRight = false;
                    if (line == "DockSide=Right") dockRight = true;
                    DockCorner corner;
                    if (line.StartsWith("DockCorner=", StringComparison.Ordinal) &&
                        Enum.TryParse(line.Substring(11), out corner) && Enum.IsDefined(typeof(DockCorner), corner))
                        dockCorner = corner;
                    if (line.StartsWith("CornerLayout=", StringComparison.Ordinal)) LoadCornerLayout(line.Substring(13));
                    int parsed;
                    if(line.StartsWith("DisplayDevice="))displayDevice=line.Substring(14);
                    if(line.StartsWith("DisplayWorkArea="))savedArea=DisplayPlacement.ReadArea(line.Substring(16));
                    float dpi;
                    if(line.StartsWith("DisplayScale=")&&Single.TryParse(line.Substring(13),NumberStyles.Float,CultureInfo.InvariantCulture,out dpi))savedScale=DisplayPlacement.ValidScale(dpi);
                    if (line.StartsWith("X=") && int.TryParse(line.Substring(2), out parsed)) x = parsed;
                    if (line.StartsWith("Y=") && int.TryParse(line.Substring(2), out parsed)) y = parsed;
                    if (line == "TopMost=True") TopMost = true;
                    if (line == "FullscreenAutoHide=False") fullscreenAutoHide = false;
                    if (line == "PositionLocked=False") positionLocked = false;
                    if (line == "PositionLocked=True") positionLocked = true;
                    if (line == "AutomaticOpacity=False") automaticOpacity = false;
                    if (line.StartsWith("FixedOpacity=") && int.TryParse(line.Substring(13), out parsed)
                        && (parsed == 10 || parsed == 30 || parsed == 50 || parsed == 60 || parsed == 70 || parsed == 80 || parsed == 90 || parsed == 100)) fixedOpacity = parsed;
                    if (line == "Theme=Light") themeMode = "Light";
                    if (line == "Theme=System") themeMode = "System";
                }
                dockX = x; dockY = y;
                Location = new Point(x, y);
                Size previousSize=CompactLayout().PixelSize(savedScale);
                var target=DisplayPlacement.Choose(DisplayPlacement.Screens(),savedArea.IsEmpty?null:displayDevice,new Rectangle(x,y,previousSize.Width,previousSize.Height));
                if(target!=null)
                {
                    scale=DisplayPlacement.TargetScale(target,scale);
                    var compact=DisplayPlacement.Reflow(savedArea,new Rectangle(x,y,previousSize.Width,previousSize.Height),savedScale,target.Work,CompactSize(),scale,DockSide(),dockCorner);
                    dockArea=target.Work;displayDevice=target.Device;dockX=compact.X;dockY=compact.Y;
                    Location=compact.Location;
                }
            }
        }
        catch { }
        restoring = false;
    }

    private void ClampToScreen()
    {
        Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
        Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
            Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
    }

    private void SaveSettings()
    {
        if (restoring) return;
        try
        {
            string text="X=" + (dockEnabled ? CompactBounds().Left : Left) + "\r\nY=" + (dockEnabled ? CompactBounds().Top : Top) + "\r\nTopMost=" + topItem.Checked
                + "\r\nAutomaticOpacity=" + automaticOpacity + "\r\nFixedOpacity=" + fixedOpacity
                + "\r\nTheme=" + themeMode + "\r\nPositionLocked=" + positionLocked
                + "\r\nTaskbarCollapsed=" + taskbarCollapsed + "\r\nHistoryCollapsed="+historyCollapsed+"\r\nWidgetVisible="+widgetVisible+"\r\nDockEnabled=" + dockEnabled + "\r\nDockSide=" + DockSide() + "\r\nDockHorizontal=" + (dockTop || dockBottom) + "\r\nExpansionMode="+(expansionLocked?"Locked":hoverExpand?"Hover":"Click")+"\r\n"
                + mouseOpacityRule.SaveText() + fiveHourOpacityRule.SaveText() + weeklyOpacityRule.SaveText();
            text+="DisplayDevice="+displayDevice+"\r\nDisplayWorkArea="+DisplayPlacement.AreaText(dockArea)+"\r\nDisplayScale="+scale.ToString("0.####",CultureInfo.InvariantCulture)+"\r\n";
            if (!fullscreenAutoHide) text += "FullscreenAutoHide=False\r\n";
            if (sportsOptions!=null) text+=sportsOptions.SettingsText();
            if (dockCorner != DockCorner.None) text += "DockCorner=" + dockCorner + "\r\n";
            foreach (DockCorner corner in new[]{DockCorner.TopLeft,DockCorner.TopRight,DockCorner.BottomLeft,DockCorner.BottomRight})
                for (int count = 2; count <= DisplayItems.MaxStripItems; count++)
                {
                    CornerLayoutChoice choice;
                    if (cornerLayouts.TryGetValue(CornerLayoutKey(corner,count), out choice))
                        text += "CornerLayout=" + corner + "," + count + "," + choice.Kind + "," + choice.Columns + "," + choice.DraggedItem + "\r\n";
                }
            File.WriteAllText(settingsFile+".tmp",text,Encoding.UTF8);
            if(File.Exists(settingsFile))File.Replace(settingsFile+".tmp",settingsFile,null);else File.Move(settingsFile+".tmp",settingsFile);
            settingsError="";
        }
        catch {settingsError="设置保存失败，请稍后重试。";}
        if(incidentHistory!=null) incidentHistory.Observe(IncidentKind.SettingsStorage,settingsError.Length>0,DateTime.UtcNow);
    }

    private void ShowWidget()
    {
        taskbarCollapsed = false;
        SetWidgetVisibility(true);
        if (!fullscreenHidden && TopMost) Activate();
        else RestoreWindowLayer();
    }

    private void SetWidgetVisibility(bool show)
    {
        bool wasVisible=widgetVisible;widgetVisible=show;
        if(show&&!wasVisible)ScheduleDiscovery();
        if(!show){CloseDiscoveryTip();batteryLife.Pause();}
        if(wasVisible!=show)SelectSources(displayItems,wasVisible);
        bool previous=restoring;restoring=true;visibleItem.Checked=show;restoring=previous;
        CancelWidgetDrag();
        hoverSince=leaveSince=DateTime.MinValue;
        UpdateFullscreenPolling();
        if(!show){ApplyFullscreenVisibility(false);Hide();SaveSettings();return;}
        bool expanded=expansionLocked||dockExpanded;
        if (dockEnabled) SetDockLayout(expanded); else ClampToScreen();
        RefreshFullscreenVisibility();
        if (!fullscreenHidden) Show();
        ApplyTaskbarState();
        SaveSettings();
    }

    private WidgetPreferences CapturePreferences()
    {return new WidgetPreferences {Expansion=expansionLocked?WidgetExpansionMode.Locked:hoverExpand?WidgetExpansionMode.Hover:WidgetExpansionMode.Click,Theme=themeMode,PositionLocked=positionLocked,KeepOnTop=topItem.Checked,FullscreenAutoHide=fullscreenAutoHide,Visible=widgetVisible,Display=displayItems};}

    private void OpenSettings()
    {
        if(settingsOpen||dataStatusOpen||IsDisposed||Disposing)return;
        settingsOpen=true;
        UpdateHoverPolling();
        try
        {
            using(var dialog=new WidgetSettingsDialog(CapturePreferences(),dark,
                SportsShortcutAvailable?(Action<IWin32Window>)OpenSportsSettings:null))
            {
                if(dialog.ShowDialog(this)==DialogResult.OK&&!IsDisposed)
                {
                    if(dialog.WelcomeTeams!=null&&sportsOptions!=null)ApplySportsOptions(dialog.WelcomeTeams,this);
                    ApplyPreferences(dialog.Preferences);
                    if(settingsError.Length>0)MessageBox.Show(this,settingsError,Program.DisplayName,MessageBoxButtons.OK,MessageBoxIcon.Information);
                }
            }
        }
        finally{settingsOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling();}
    }

    private void OpenPreviewItems()
    {
        if (settingsOpen || dataStatusOpen || IsDisposed || Disposing) return;
        settingsOpen = true;
        dragCandidate = compactClickPending = false;
        UpdateHoverPolling();
        try
        {
            using (var dialog = new DisplayItemsDialog(displayItems,dark))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || IsDisposed) return;
                var preferences = CapturePreferences();
                preferences.Display = dialog.Result;
                ApplyPreferences(preferences);
                if (settingsError.Length > 0)
                    MessageBox.Show(this,settingsError,PortablePreview.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }
        finally { settingsOpen=false;hoverSince=leaveSince=DateTime.MinValue;UpdateHoverPolling(); }
    }

    private bool ApplyDisplayProfile(DisplayItems profile)
    {
        if (profile==null || profile==displayItems) return true;
        try {profile.Save(displayItemsFile);}
        catch(IOException){settingsError="显示项目保存失败，请稍后重试。";return false;}
        catch(UnauthorizedAccessException){settingsError="无法保存显示项目，请检查项目目录权限。";return false;}
        Rectangle previous=CompactBounds();
        var previousDisplay=displayItems;
        displayItems=profile;
        DiscoveryProfileChanged(previousDisplay);
        UpdatePeripheralSelection(previousDisplay);
        SelectSources(previousDisplay,widgetVisible);
        Rectangle mapped=DisplayPlacement.Reflow(dockArea,previous,scale,dockArea,CompactSize(),scale,DockSide(),dockCorner);
        dockX=mapped.X;dockY=mapped.Y;
        NormalizeHistory();
        return true;
    }

    private void ApplyPreferences(WidgetPreferences value)
    {
        if (!ApplyDisplayProfile(value.Display)) return;
        bool sameMode=CapturePreferences().Expansion==value.Expansion;
        bool expanded=value.Expansion==WidgetExpansionMode.Locked||(sameMode&&dockExpanded);
        restoring=true;
        try
        {
            positionLocked=value.PositionLocked;lockItem.Checked=positionLocked;resetPositionItem.Enabled=!positionLocked;
            Cursor=positionLocked?Cursors.Default:Cursors.SizeAll;
            topItem.Checked=value.KeepOnTop;TopMost=value.KeepOnTop;
            fullscreenAutoHide=value.FullscreenAutoHide;
            themeMode=value.Theme;hoverExpand=value.Expansion==WidgetExpansionMode.Hover;expansionLocked=value.Expansion==WidgetExpansionMode.Locked;
            UpdateExpansionMenu();
            if(value.ResetPosition&&!positionLocked){DefaultPosition();InitializeDock();}
            SetDockLayout(expanded);
            SetWidgetVisibility(value.Visible);
        }
        finally{restoring=false;}
        SaveSettings();
    }

    private int ExpandedHeight()
    {
        if(!displayItems.HasHistory)return displayItems.HeaderHeight;
        if(historyCollapsed)return displayItems.HeaderHeight+WidgetLayout.SummaryHeight;
        if(PortableQuota.Recording)return displayItems.HeaderHeight+186;
        return (chartWeekly&&!chartDeepSeek?WeeklyDrawing.ExpandedHeight(history,highlightedHistoryBar):430)+displayItems.HistoryDelta;
    }

    private void RefreshQuotaCountdown()
    {
        if (usage == null || !Visible || (dockEnabled && !dockExpanded) || !displayItems.HasCodex) return;
        long now = UsageHistory.Now();
        long previous = quotaCountdownCheckedAt;
        var fiveHour = displayItems.Shows(DisplayItem.FiveHour) ? usage.FiveHour : null;
        var week = displayItems.Shows(DisplayItem.Week) ? usage.Weekly : null;
        if (previous / 60 == now / 60 && !(fiveHour != null && fiveHour.ResetPassed(previous,now)) &&
            !(week != null && week.ResetPassed(previous,now))) return;
        quotaCountdownCheckedAt = now;
        if ((!UsageUnavailable() && previous / 60 != now / 60) ||
            (fiveHour != null && fiveHour.ResetCountdown(previous) != fiveHour.ResetCountdown(now)) ||
            (week != null && week.ResetCountdown(previous) != week.ResetCountdown(now)))
        {
            forecast = null;
            RenderWidget();
        }
    }
    private bool ShowHistoryPeriod(bool weekly)
    {return chartDeepSeek||displayItems.Shows(weekly?DisplayItem.Week:DisplayItem.FiveHour);}
    private void NormalizeHistory()
    {
        if(!displayItems.Shows(DisplayItem.DeepSeek))chartDeepSeek=false;
        else if(!displayItems.HasCodex)chartDeepSeek=true;
        if(!ShowHistoryPeriod(chartWeekly)&&ShowHistoryPeriod(!chartWeekly))chartWeekly=!chartWeekly;
    }
    private void ResizeHistoryView()
    {
        if(dockEnabled)
        {
            Size size=new Size((int)Math.Round(400*scale),(int)Math.Round((ExpandedHeight())*scale));
            Rectangle bounds=DockBounds(size);
            ClientSize=size;Location=bounds.Location;
        }
        else {ClientSize=new Size((int)Math.Round(400*scale),(int)Math.Round((ExpandedHeight())*scale));ClampToScreen();}
        ApplyRegion();ApplyAppearance();
    }

    private void WidgetMouseDown(object sender, MouseEventArgs e)
    {
        grabbedStripItem = -1;
        if(e.Button==MouseButtons.Left&&e.Clicks>1){compactClickPending=false;return;}
        compactClickPending = e.Button == MouseButtons.Left && dockEnabled && !dockExpanded;
        if(e.Button==MouseButtons.Left)
        {
            var logical=WidgetLayout.Logical(e.Location,scale);
            var target=TargetAt(logical);
            if(target.Action!=WidgetAction.Calendar)CloseCalendar();
            if (BeginSportsScroll(logical))return;
            if(dockEnabled&&!dockExpanded&&BeginStripInput(e,target)) {compactClickPending=false;return;}
            if(ActivateTarget(target))return;
        }
        if (positionLocked || e.Button != MouseButtons.Left) return;
        if (dockEnabled && !dockExpanded) grabbedStripItem = CompactLayout().SlotAt(WidgetLayout.Logical(e.Location,scale));
        dragCandidate = true;
        dragStart = PointToScreen(e.Location);
        originalDragBounds = Bounds;
        originalDragScale = scale;
        dragGrip = WidgetLayout.Logical(e.Location,scale);
        dragDisplays = null;
        Capture = true;
    }

    private bool IsHistoryControl(Point point)
    {
        var p=WidgetLayout.Logical(point,scale);
        return (dockEnabled&&!dockExpanded&&CompactLayout().Tail.Contains(p))||TargetAt(p).Action!=WidgetAction.None;
    }
    private WidgetTarget TargetAt(PointF point)
    {
        bool compact=dockEnabled&&!dockExpanded;
        if(compact)
        {
            var layout = CompactLayout();
            var quick=StripTargetAt(layout,point);
            if (quick.Action!=WidgetAction.None||quick.ShowTooltip) return quick;
            if(health.Level!=WidgetHealthLevel.None)
            {
                var badge = CompactHealthBadge(layout);
                if(WidgetHealth.Hit(point,badge))
                    return new WidgetTarget {Action=WidgetAction.DataStatus,Bounds=badge,Hint=health.Text+"；点击查看更新详情"};
            }
            for (int slot = 0; slot < displayItems.CompactItems.Length; slot++)
            {
                var item = StripItemAt(slot);
                var bounds = layout.Slot(slot);
                if (!bounds.Contains(point)) continue;
                if(DisplayItems.PeripheralRow(item))return BatteryTarget(item,bounds,true);
                if (item==DisplayItem.Nba&&SportsShortcutAvailable)
                {
                    string state=sportsStrip.Hint;
                    return new WidgetTarget {Bounds=bounds,Hint=displayItems.Label(item)+(state.Length>0?" · "+state:"")+" · 右键打开赛事设置"};
                }
                if (item == DisplayItem.CodexQuota)
                    return new WidgetTarget { Bounds = bounds,
                        Hint = PortableQuota.Live&&usage==null?PortableStatus():
                            PortableQuota.Live&&usage.FiveHour==null?CodexStripReading(DisplayItem.Week):
                            PortableQuota.Live&&usage.Weekly==null?CodexStripReading(DisplayItem.FiveHour):
                            CodexStripReading(DisplayItem.FiveHour) + "\r\n" + CodexStripReading(DisplayItem.Week) };
                if (PortablePreview.Active && PortablePreview.IsSample(item))
                    return new WidgetTarget {Bounds=bounds,Hint=displayItems.Label(item)+" · "+SelectedValue(item).Value};
                if (displayItems.HasAlias(item))
                    return new WidgetTarget {Bounds=bounds,Hint=displayItems.Label(item)};
            }
            return new WidgetTarget();
        }
        var feedback=FeedbackBounds();
        if(feedback.Contains(point))return new WidgetTarget{Action=WidgetAction.Feedback,Bounds=feedback,Hint="查看本地反馈摘要",ShowTooltip=true};
        var dateBounds = displayItems.ClassicPanel?WidgetLayout.DateBounds(true,ShowsClassicRecommendation):displayItems.Layout.Date;
        if (dateBounds.Contains(point))
            return new WidgetTarget { Action=WidgetAction.Calendar,Bounds=dateBounds,Hint=ChinaCalendar.For(calendarDate).Hint+"\r\n点击展开月历",ShowTooltip=true };
        if(displayItems.ClassicPanel && WidgetLayout.BatteryFrame.Contains(point))
            return BatteryTarget(DisplayItem.Battery,WidgetLayout.BatteryFrame,false);
        if(SportsPanelContains(point))
        {
            foreach(var badge in sportsBadges) if(badge.Bounds.Contains(point))return badge;
            return new WidgetTarget();
        }
        if(!displayItems.ClassicPanel)
        {
            var layout=displayItems.Layout;
            if(layout.PeripheralSlots.Length>0 && WidgetLayout.BatteryFrame.Contains(point))
            {
                for(int k=0;k<layout.PeripheralSlots.Length;k++)
                {
                    var cell=layout.Frames[layout.PeripheralSlots[k]];
                    if(!cell.Contains(point))continue;
                    var device=PanelPeripherals()[k];
                    return BatteryTarget(device,cell,false);
                }
            }
            if(layout.Details.Contains(point))
                return new WidgetTarget {Action=WidgetAction.DataStatus,Bounds=layout.Details,
                    Hint=PortableQuota.Live?"刷新 Codex 额度":health.Level==WidgetHealthLevel.None?"查看更新详情":health.Text};
            for(int i=0;i<displayItems.Panel.Length;i++)
            {
                var card=layout.Frames[i];
                var item = displayItems.Panel[i];
                if(layout.InTop(item))continue;
                if (DisplayItems.IsCodexPeriod(item))
                {
                    bool joined = layout.Joined(i);
                    if (card.Contains(point))
                    {
                        bool right = joined && point.X >= card.Left + card.Width / 2;
                        var bounds = WidgetLayout.Quota(right, !joined);
                        bounds.Offset(0, card.Y - WidgetLayout.CodexFrame.Y);
                        if(PortableQuota.Live&&!PortableQuota.Recording&&bounds.Contains(point))return new WidgetTarget{Bounds=bounds,Hint=PortableStatus(),ShowTooltip=true};
                        if (bounds.Contains(point))
                            return WidgetLayout.QuotaHistoryTarget(bounds, displayItems.Panel[i + (right ? 1 : 0)] == DisplayItem.Week);
                    }
                    if (joined) i++;
                    continue;
                }
                if(card.Contains(point))return DisplayItems.PeripheralRow(item)?
                    BatteryTarget(item,card,false):
                    new WidgetTarget {Action=WidgetAction.DataStatus,Bounds=card,Hint=displayItems.HasAlias(item)?displayItems.Label(item)+" · 查看更新详情":"查看更新详情"};
            }
            if(!displayItems.HasHistory||point.Y<displayItems.HeaderHeight)return new WidgetTarget();
            point.Y-=displayItems.HistoryDelta;
        }
        else
        {
            foreach (var badge in sportsBadges)
                if (badge.Bounds.Contains(point)) return badge;
            if (sports != null && WidgetLayout.ScheduleFrame.Contains(point))
                return new WidgetTarget { Bounds = WidgetLayout.ScheduleFrame, Hint = LeagueDrawing.HoverText(sports) };
        }
        if(PortableQuota.Recording&&point.Y>=206)return PortableHit(point);
        if(ShowQuotaWarning&&QuotaWarningBounds(historyCollapsed).Contains(point)){
            var retry=RetryQuotaBounds(historyCollapsed);
            if(!retry.Contains(point))return new WidgetTarget();
            retry.Offset(0,displayItems.HistoryDelta);
            return new WidgetTarget{Action=WidgetAction.RetryQuotaSave,Bounds=retry,Hint="只重试本地保存，不查询额度",ShowTooltip=true};
        }
        var target=WidgetLayout.Hit(point,chartWeekly,chartDeepSeek,highlightedHistoryBar,historyCollapsed);
        if (PortablePreview.Active && target.Action == WidgetAction.Tokens) return new WidgetTarget();
        if((target.Action==WidgetAction.Codex||target.Action==WidgetAction.DeepSeek) &&
           (!displayItems.HasCodex||!displayItems.Shows(DisplayItem.DeepSeek)))return new WidgetTarget();
        if(target.Action==WidgetAction.Hourly&&!ShowHistoryPeriod(false) ||
           target.Action==WidgetAction.Weekly&&!ShowHistoryPeriod(true))return new WidgetTarget();
        if(target.Action!=WidgetAction.None)target.Bounds.Offset(0,displayItems.HistoryDelta);
        if(target.Action==WidgetAction.DataStatus&&health.Level!=WidgetHealthLevel.None)target.Hint=health.Text+"；点击查看更新详情";
        return target;
    }
    private void ClearHoverTarget()
    {
        ResetHoverTip();
        hoverTarget=new WidgetTarget();hoveredFrame=RectangleF.Empty;
        if(!IsDisposed&&!Disposing){tip.Hide(this);tip.SetToolTip(this,string.Empty);}
    }

    private void ResetHoverTip()
    {
        hoverTipTimer.Stop();
        if (!hoverTipShown) return;
        hoverTipShown = false;
        if (IsHandleCreated && !IsDisposed && !Disposing){hoverTip.Hide(this);if(stripHint!=null)stripHint.Hide(this);}
    }

    private void ShowHoverTip()
    {
        if (!Visible || !IsHandleCreated || dragging || dragCandidate || menu.Visible || trayMenu.Visible || settingsOpen || dataStatusOpen || CalendarOpen)
            return;
        var pointer = Cursor.Position;
        if (Native.WindowFromPoint(pointer) != Handle) return;
        var point = PointToClient(pointer);
        var target = TargetAt(WidgetLayout.Logical(point, scale));
        if (!target.ShowTooltip) return;
        if(target.BatteryTip)ShowBatteryHint(target);
        else if(dockEnabled&&!dockExpanded&&CompactLayout().Tail.Contains(WidgetLayout.Logical(point,scale)))ShowStripHint(target);
        else hoverTip.Show(target.Hint, this, point.X + 14, point.Y + 18, 5000);
        hoverTipShown = true;
    }
    private void ClearViewFeedback()
    {feedbackTimer.Stop();viewFeedback="";}
    private void MoveHistoryPage(int delta)
    {
        if(chartWeekly)return;
        int next=Math.Max(0,Math.Min(3,historyPage+delta));
        if(next==historyPage)
        {
            viewFeedback=delta>0?"已到最早记录":"已到最新记录";
            feedbackTimer.Stop();feedbackTimer.Start();RenderWidget();return;
        }
        ClearViewFeedback();historyPage=next;highlightedHistoryBar=-1;RenderWidget();
    }
    private void SelectHistorySource(bool deepSeek)
    {
        ClearViewFeedback();int previous=ExpandedHeight();
        if(chartDeepSeek!=deepSeek){chartDeepSeek=deepSeek;highlightedHistoryBar=-1;weeklyResetScroll=0;}
        NormalizeHistory();
        if(previous!=ExpandedHeight())ResizeHistoryView();else RenderWidget();
    }
    private void SelectHistoryPeriod(bool weekly)
    {
        ClearViewFeedback();
        if(chartWeekly==weekly){RenderWidget();return;}
        if(PortableQuota.Recording)historyPage=0;
        chartWeekly=weekly;weeklyResetScroll=0;highlightedHistoryBar=-1;ResizeHistoryView();
    }

    private void OpenQuotaHistory(bool weekly)
    {
        if (!displayItems.Shows(weekly ? DisplayItem.Week : DisplayItem.FiveHour)) return;
        bool wasCollapsed = historyCollapsed;
        historyCollapsed = false;
        chartDeepSeek = false;
        chartWeekly = weekly;
        historyPage = 0;
        highlightedHistoryBar = -1;
        weeklyResetScroll = 0;
        ClearViewFeedback();
        hoverRenderTimer.Stop();
        ResizeHistoryView();
        if (wasCollapsed) SaveSettings();
    }
    private bool ActivateTarget(WidgetTarget target)
    {
        if(target.Action==WidgetAction.None)return false;
        ClearHoverTarget();dragCandidate=compactClickPending=false;
        switch(target.Action)
        {
            case WidgetAction.RetryQuotaSave:
                if(PortableQuota.Recording&&portableLog!=null){portableLog.Flush();RenderWidget();break;}
                if(ShowQuotaWarning){history.Flush();ReleaseHistoryLayer();ApplyAppearance();}
                break;
            case WidgetAction.ToggleHistory:
                historyCollapsed=!historyCollapsed;
                ClearViewFeedback();hoverRenderTimer.Stop();highlightedHistoryBar=-1;weeklyResetScroll=0;
                hoveredFrame=RectangleF.Empty;
                ResizeHistoryView();SaveSettings();break;
            case WidgetAction.Calendar: ToggleCalendar(target.Bounds);RenderWidget();break;
            case WidgetAction.SportsDetail:
                if (target.Index>=0 && target.Index<shownSports.Count) sportsDetail=shownSports[target.Index].Snapshot.League;
                RenderWidget();
                break;
            case WidgetAction.SportsBack: sportsDetail=null;RenderWidget();break;
            case WidgetAction.StripManage: ToggleStripItems();break;
            case WidgetAction.StripSort: ToggleStripSorting();break;
            case WidgetAction.StripRemove:
                if (ShowStripRemoval && target.Index>=0 && target.Index<displayItems.CompactItems.Length)
                    stripItemsPopup.SetOnStrip(StripItemAt(target.Index),false);
                break;
            case WidgetAction.Feedback: OpenFeedback(CurrentProblem());break;
            case WidgetAction.DataStatus: if(PortableQuota.Live&&WatchQuota)ReadPortableQuota();else{RenderWidget();OpenDataStatus();}break;
            case WidgetAction.PeripheralDetails:
                if(!dataStatusOpen&&!settingsOpen)
                {
                    dataStatusOpen=true;
                    UpdateHoverPolling();
                    var item = (DisplayItem)target.Index;
                    try{
                        var report=BuildBatteryCard(item,false);
                        string body=report.Status+"\r\n"+String.Join("\r\n",report.Lines);
                        if(report.Level.HasValue)body=report.Level+"% · "+body;
                        if(report.ReadAt!=DateTime.MinValue&&report.ReadAt<=DateTime.UtcNow)
                            body+="\r\nWindows 电量读取（北京）  "+report.ReadAt.AddHours(8).ToString("MM-dd HH:mm:ss");
                        MessageBox.Show(this,body,report.Name,MessageBoxButtons.OK,MessageBoxIcon.Information);
                    }
                    finally{dataStatusOpen=false;UpdateHoverPolling();}
                }
                break;
            case WidgetAction.Tokens: RenderWidget();OpenTokenDetails();break;
            case WidgetAction.Metric: RenderWidget();if(chartDeepSeek)OpenDataStatus();else OpenTokenDetails();break;
            case WidgetAction.Coverage: RenderWidget();OpenCoverage(target.Index);break;
            case WidgetAction.Hourly: SelectHistoryPeriod(false);break;
            case WidgetAction.Weekly: SelectHistoryPeriod(true);break;
            case WidgetAction.QuotaHistory: OpenQuotaHistory(target.Index == 1);break;
            case WidgetAction.Codex: SelectHistorySource(false);break;
            case WidgetAction.DeepSeek: SelectHistorySource(true);break;
            case WidgetAction.Previous: MoveHistoryPage(1);break;
            case WidgetAction.Next: MoveHistoryPage(-1);break;
            case WidgetAction.HourlyBar: highlightedHistoryBar=DockDrawing.HistoryPageFirst(historyPage)+target.Index;RenderWidget();break;
            case WidgetAction.WeeklyBar: highlightedHistoryBar=target.Index;weeklyResetScroll=0;ResizeHistoryView();break;
        }
        return true;
    }

    private void RenderHistoryThrottled()
    {
        DateTime now=DateTime.UtcNow;
        if(now>=nextHistoryRender)
        {
            nextHistoryRender=now.AddMilliseconds(90);
            hoverRenderTimer.Stop();
            RenderWidget();
        }
        else if(!hoverRenderTimer.Enabled)hoverRenderTimer.Start();
    }
    private void WidgetMouseDoubleClick(object sender,MouseEventArgs e)
    {if(e.Button==MouseButtons.Left&&!dragging&&!StripSorting&&!StripMenuOpen&&!IsHistoryControl(e.Location))RefreshAll();}

    private void WidgetMouseMove(object sender, MouseEventArgs e)
    {
        if (TrackStripDrag(e)) return;
        PointF point=WidgetLayout.Logical(e.Location,scale);
        if (!float.IsNaN(sportsScrollGrab))
        {
            MoveSportsScroll(sportsLayout.At(point.Y-sportsScrollGrab));
            return;
        }
        WidgetTarget target=dragging?new WidgetTarget():TargetAt(point);
        bool redraw=target.Action!=hoverTarget.Action||target.Index!=hoverTarget.Index||target.Bounds!=hoverTarget.Bounds||target.Hint!=hoverTarget.Hint;
        if(redraw)
        {
            if (hoverTarget.ShowTooltip || target.ShowTooltip) ResetHoverTip();
            hoverTarget=target;
            tip.SetToolTip(this,target.BatteryTip||dockEnabled&&!dockExpanded&&target.ShowTooltip?string.Empty:target.Hint??string.Empty);
            if (target.ShowTooltip) hoverTipTimer.Start();
        }
        RectangleF frame = FrameAt(point);
        if (frame != hoveredFrame) { hoveredFrame = frame; redraw = true; }
        if(!dragging)Cursor=target.Action!=WidgetAction.None?Cursors.Hand:target.ShowTooltip||positionLocked?Cursors.Default:Cursors.SizeAll;
        PointF chartPoint=new PointF(point.X,point.Y-displayItems.HistoryDelta);
        int hover=(!dragging && !historyCollapsed && displayItems.HasHistory && (!dockEnabled || dockExpanded))
            ? PortableQuota.Recording?PortableBar(chartPoint):(chartWeekly?(chartDeepSeek?-1:WeeklyDrawing.BarAt(chartPoint)):DockDrawing.HistoryBarAt(chartPoint,historyPage)) : -1;
        if(!historyCollapsed && displayItems.HasHistory && chartWeekly && !chartDeepSeek && highlightedHistoryBar>=0 && !dragging && e.X>=0 && e.X<ClientSize.Width && chartPoint.Y>=415 && e.Y<ClientSize.Height)
            hover=highlightedHistoryBar;
        bool resized=false;
        if(hover!=highlightedHistoryBar)
        {
            int previousHeight=ExpandedHeight();highlightedHistoryBar=hover;weeklyResetScroll=0;
            if(chartWeekly && previousHeight!=ExpandedHeight()){ResizeHistoryView();resized=true;}
            redraw=true;
        }
        if(redraw&&!resized)RenderHistoryThrottled();
        if (!dragCandidate || positionLocked) return;
        Point now = PointToScreen(e.Location);
        if (!dragging)
        {
            if (Math.Abs(now.X-dragStart.X)<Math.Max(4,SystemInformation.DragSize.Width/2) && Math.Abs(now.Y-dragStart.Y)<Math.Max(4,SystemInformation.DragSize.Height/2)) return;
            dragging = true; compactClickPending = false; ClearHoverTarget();
            RenderWidget();
        }
        var targetDisplay = DragDisplayAt(now);
        MoveDraggedWidget(now, targetDisplay);
        UpdateCornerSnapGuide(targetDisplay.Work);
    }

    private DisplayArea DragDisplayAt(Point pointer)
    {
        var screen = Screen.FromPoint(pointer);
        if (dragDisplays == null) dragDisplays = DisplayPlacement.Screens();
        return DisplayPlacement.Choose(dragDisplays, screen.DeviceName, new Rectangle(pointer, new Size(1,1)))
            ?? DisplayPlacement.Describe(screen);
    }

    private void MoveDraggedWidget(Point pointer, DisplayArea target)
    {
        float nextScale=DisplayPlacement.TargetScale(target,scale);
        var position=DisplayPlacement.GrabLocation(pointer,dragGrip,nextScale);
        if (scale == nextScale) { Location=position; return; }

        scale=nextScale;
        Bounds=new Rectangle(position,WidgetPixelSize(!dockEnabled||dockExpanded));
        ApplyRegion();
        RenderWidget();
    }

    private void WidgetMouseUp(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (!float.IsNaN(sportsScrollGrab)) { sportsScrollGrab=float.NaN; Capture=false;RenderWidget();return; }
        if (EndStripDrag(e)) return;
        bool expand = compactClickPending && !dragging;
        compactClickPending = false; dragCandidate = false;
        if (dragging) CompleteDrag(PointToScreen(e.Location));
        else { Capture = false; if (expand) SetDockLayout(true); }
    }

    private void CompleteDrag(Point pointer)
    {
        var target=DragDisplayAt(pointer);
        if (scale != DisplayPlacement.TargetScale(target,scale)) MoveDraggedWidget(pointer,target);
        FinishDrag(target);
    }

    private void FinishDrag(DisplayArea target)
    {
        dragging = dragCandidate = compactClickPending = false; Capture = false;
        dragDisplays = null;
        HideCornerSnapGuide();
        dockArea = target.Work;
        displayDevice = target.Device;
        if (dockEnabled)
        {
            var placement = GetDragPlacement(dockArea);
            dockCorner = placement.Corner;
            if (dockCorner != DockCorner.None)
            {
                int count = displayItems.CompactItems.Length;
                if (count >= 2 && grabbedStripItem >= 0 && grabbedStripItem < count)
                    cornerLayouts[CornerLayoutKey(dockCorner, count)] = placement.Choice;
            }
            string side = placement.Side;
            dockFree = side == "Free";
            if (!dockFree) { dockTop = side == "Top"; dockBottom = side == "Bottom"; dockRight = side == "Right"; }
            dockX = placement.Bounds.Left;
            dockY = placement.Bounds.Top;
            SetDockLayout(false);
        }
        else ClampToScreen();
        grabbedStripItem = -1;
        RenderWidget(); SaveSettings();
    }

    private void CancelWidgetDrag()
    {
        bool wasDragging = dragging;
        dragging = dragCandidate = compactClickPending = false;
        grabbedStripItem = -1;
        dragDisplays = null;
        HideCornerSnapGuide();
        if (IsHandleCreated && Capture) Capture = false;
        if (wasDragging)
        {
            scale=originalDragScale;
            Bounds=originalDragBounds;
            ApplyRegion();
        }
    }

    private void HideCornerSnapGuide()
    {
        cornerGuideBounds = Rectangle.Empty;
        cornerGuideCorner = DockCorner.None;
        if (cornerSnapGuide != null && !cornerSnapGuide.IsDisposed && cornerSnapGuide.Visible) cornerSnapGuide.Hide();
    }

    private struct DragPlacement
    {
        internal string Side;
        internal DockCorner Corner;
        internal CornerLayoutChoice Choice;
        internal CompactStripLayout Layout;
        internal Rectangle Bounds;
    }

    private DragPlacement GetDragPlacement(Rectangle area)
    {
        var result = new DragPlacement();
        result.Side = DockDrawing.SnapEdge(area, Bounds, (int)Math.Round(24 * scale), out result.Corner);
        if (result.Corner != DockCorner.None)
        {
            result.Choice = DragCornerChoice(result.Corner);
            result.Layout = LayoutForCornerChoice(result.Choice, result.Corner);
            // A corner pins both axes. Its saved side keeps the incoming strip orientation.
            if (dockTop || dockBottom)
                result.Side = result.Corner == DockCorner.TopLeft || result.Corner == DockCorner.TopRight ? "Top" : "Bottom";
            else
                result.Side = result.Corner == DockCorner.TopLeft || result.Corner == DockCorner.BottomLeft ? "Left" : "Right";
        }
        else
        {
            bool horizontal = result.Side == "Top" || result.Side == "Bottom" || (result.Side == "Free" && (dockTop || dockBottom));
            result.Layout = new CompactStripLayout(displayItems.CompactItems.Length,horizontal,DockCorner.None,quickActions:true);
        }
        var anchor = new Point(Left + Width / 2, Top);
        result.Bounds = DockDrawing.Place(area, result.Side, anchor, result.Layout.PixelSize(scale), result.Corner);
        return result;
    }

    private void UpdateCornerSnapGuide(Rectangle area)
    {
        if (!Visible || !dockEnabled || dockExpanded)
        { HideCornerSnapGuide(); return; }

        var placement = GetDragPlacement(area);
        if (placement.Side == "Free") { HideCornerSnapGuide(); return; }
        var bounds = placement.Bounds;
        if (cornerGuideCorner == placement.Corner && cornerGuideBounds.Size == bounds.Size &&
            cornerSnapGuide != null && !cornerSnapGuide.IsDisposed && cornerSnapGuide.Visible)
        {
            if (cornerGuideBounds.Location != bounds.Location)
                cornerSnapGuide.Location = bounds.Location;
            cornerGuideBounds = bounds;
            return;
        }

        cornerGuideBounds = bounds;
        cornerGuideCorner = placement.Corner;
        if (cornerSnapGuide == null || cornerSnapGuide.IsDisposed) cornerSnapGuide = new CornerSnapGuide();
        try
        {
            using (var strip = RenderCompactStrip(bounds.Size, placement.Layout))
            using (var guide = DockDrawing.SnapGuide(strip, placement.Layout, scale))
                cornerSnapGuide.Present(this, bounds, guide);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Native preview failures must not interrupt the drag itself.
            cornerSnapGuide.Hide();
        }
    }

    private string DockSide() { return dockFree ? "Free" : dockTop ? "Top" : dockBottom ? "Bottom" : dockRight ? "Right" : "Left"; }

    private static int CornerLayoutKey(DockCorner corner, int count)
    { return (int)corner * (DisplayItems.MaxStripItems + 1) + count; }

    private CornerLayoutChoice CurrentCornerChoice()
    {
        return CornerChoiceFor(dockCorner);
    }

    private CornerLayoutChoice CornerChoiceFor(DockCorner corner)
    {
        int count = displayItems.CompactItems.Length;
        CornerLayoutChoice choice;
        if (cornerLayouts.TryGetValue(CornerLayoutKey(corner, count), out choice)) return choice;
        if (displayItems.HasCombinedCodex &&
            cornerLayouts.TryGetValue(CornerLayoutKey(corner, count + 1), out choice) &&
            choice.ValidFor(count)) return choice;
        return default(CornerLayoutChoice);
    }

    private CornerLayoutChoice DragCornerChoice(DockCorner corner)
    {
        int count = displayItems.CompactItems.Length;
        var choice = CornerChoiceFor(corner);
        if (choice.Kind == CornerLayoutKind.Automatic && count >= 2 && grabbedStripItem >= 0 && grabbedStripItem < count)
            return new CornerLayoutChoice(CornerLayoutKind.Automatic, 0, displayItems.CompactKey(grabbedStripItem));
        return choice;
    }

    private void LoadCornerLayout(string setting)
    {
        string[] fields = setting.Split(',');
        DockCorner corner;
        CornerLayoutKind kind;
        int count, columns;
        if (fields.Length != 5 || !Enum.TryParse(fields[0],out corner) || corner == DockCorner.None ||
            corner.ToString() != fields[0] || !int.TryParse(fields[1],out count) ||
            !Enum.TryParse(fields[2],out kind) || kind.ToString() != fields[2] || !int.TryParse(fields[3],out columns))
            return;
        string anchor = fields[4];
        if (anchor.Length > 0 && !WindowsPeripherals.ValidKey(anchor))
        {
            DisplayItem item;
            if (!Enum.TryParse(anchor,out item) || item.ToString() != anchor || !Enum.IsDefined(typeof(DisplayItem),item) ||
                DisplayItems.IsDevice(item)) return;
        }
        var choice = new CornerLayoutChoice(kind,columns,anchor.Length == 0 ? null : anchor);
        if (choice.ValidFor(count)) cornerLayouts[CornerLayoutKey(corner,count)] = choice;
    }

    private void ClearCornerMenu()
    {
        while (cornerMenu.DropDownItems.Count > 0)
        {
            var item = cornerMenu.DropDownItems[0];
            cornerMenu.DropDownItems.RemoveAt(0);
            Image preview = item.Image;
            item.Dispose();
            if (preview != null) preview.Dispose();
        }
    }

    private void UpdateCornerMenu()
    {
        ClearCornerMenu();
        int count = displayItems.CompactItems.Length;
        var current = CurrentCornerChoice();
        AddCornerOption("按拖动图标自动排",CornerLayoutKind.Automatic,0,current);
        if (count >= 3) cornerMenu.DropDownItems.Add(new ToolStripSeparator());
        for (int width = count - 1; width >= 2; width--)
            AddCornerOption("L 形 · 横 " + width + " / 竖 " + (count + 1 - width),CornerLayoutKind.Elbow,width,current);
        for (int width = 2; width <= count / 2; width++)
            if (count % width == 0)
                AddCornerOption("方块 · " + (count / width) + "×" + width,CornerLayoutKind.Grid,width,current);
        cornerMenu.DropDownItems.Add(new ToolStripSeparator());
        AddCornerOption("横排",CornerLayoutKind.Horizontal,0,current);
        AddCornerOption("竖排",CornerLayoutKind.Vertical,0,current);
        StyleMenu(cornerMenu.DropDownItems);
    }

    private void AddCornerOption(string label, CornerLayoutKind kind, int columns, CornerLayoutChoice current)
    {
        var choice = new CornerLayoutChoice(kind,columns,current.DraggedItem);
        var option = new ToolStripMenuItem(label, CornerPreview(LayoutForCornerChoice(choice,quickActions:false)))
        {
            Checked = current.Kind == kind && current.Columns == columns,
        };
        option.Click += delegate
        {
            int count = displayItems.CompactItems.Length;
            if (dockCorner == DockCorner.None || !choice.ValidFor(count)) return;
            cornerLayouts[CornerLayoutKey(dockCorner,count)] = choice;
            Rectangle compact = CompactBounds();
            dockX = compact.Left;
            dockY = compact.Top;
            SetDockLayout(dockExpanded);
            SaveSettings();
        };
        cornerMenu.DropDownItems.Add(option);
    }

    private Bitmap CornerPreview(CompactStripLayout layout)
    {
        var image = new Bitmap(20,20);
        float factor = 18f / Math.Max(layout.Size.Width,layout.Size.Height);
        float left = (20 - factor * layout.Size.Width) / 2;
        float top = (20 - factor * layout.Size.Height) / 2;
        float diameter = Math.Min(4.2f,32 * factor);
        using (var graphics = Graphics.FromImage(image))
        using (var ink = new SolidBrush(dark ? Color.WhiteSmoke : Color.FromArgb(35,57,81)))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            for (int index = 0; index < displayItems.CompactItems.Length; index++)
            {
                var slot = layout.Slot(index);
                float x = left + (slot.X + slot.Width / 2) * factor;
                float y = top + (slot.Y + slot.Height / 2) * factor;
                graphics.FillEllipse(ink,x-diameter/2,y-diameter/2,diameter,diameter);
            }
        }
        return image;
    }

    private Size CompactSize()
    {
        return CompactLayout().PixelSize(scale);
    }

    private Size WidgetPixelSize(bool expanded)
    { return expanded ? new Size((int)Math.Round(400*scale),(int)Math.Round(ExpandedHeight()*scale)) : CompactSize(); }
    private CompactStripLayout CompactLayout()
    {
        return LayoutForCornerChoice(CurrentCornerChoice());
    }
    private CompactStripLayout LayoutForCornerChoice(CornerLayoutChoice choice,DockCorner? destination=null,bool quickActions=true)
    {
        int count = displayItems.CompactItems.Length;
        int draggedIndex = choice.Kind == CornerLayoutKind.Automatic && choice.DraggedItem != null
            ? displayItems.CompactIndex(choice.DraggedItem) : -1;
        return new CompactStripLayout(count,dockTop||dockBottom,destination??dockCorner,choice,draggedIndex,quickActions);
    }
    private RectangleF CompactHealthBadge(CompactStripLayout layout)
    {
        var badge=WidgetHealth.Badge(layout.Size,true);
        if (layout.AtCorner)
        {
            var slot=layout.CornerSlot();
            badge=WidgetHealth.Badge(slot.Size,true);
            badge.Offset(slot.Location);
        }
        // Keep both painting and hit testing clear of the trophy count and remove button.
        var items=stripOrderDraft??displayItems.CompactItems;
        for (int i=0;i<items.Length;i++)
        {
            var slot=layout.Slot(i);
            if (slot.IntersectsWith(badge) && (ShowStripRemoval || (SportsShortcutAvailable && items[i]==DisplayItem.Nba)))
            { badge.X=slot.Left+9;break; }
        }
        return badge;
    }
    private Rectangle CompactBounds()
    {
        return DockBounds(CompactSize());
    }
    private Rectangle DockBounds(Size size)
    {
        return DockDrawing.Place(dockArea, DockSide(), new Point(dockX+CompactSize().Width/2,dockY), size, dockCorner);
    }
    private void InitializeDock()
    {
        Rectangle compact = CompactBounds();
        dockX = compact.Left; dockY = compact.Top;
        SetDockLayout(false);
    }

    private void RequestDisplayReflow(DateTime now)
    {if(displayReflowAt==DateTime.MaxValue)displayReflowAt=now.AddMilliseconds(500);}

    private void AdaptDisplays(DisplayArea[] screens)
    {
        if(IsDisposed||Disposing)return;
        Rectangle previous=dockEnabled?CompactBounds():Bounds;
        var target=DisplayPlacement.Choose(screens,displayDevice,previous);if(target==null)return;
        float oldScale=scale;
        float nextScale=DisplayPlacement.TargetScale(target,oldScale);
        if(target.Device==displayDevice&&target.Work==dockArea&&nextScale==oldScale)return;
        CloseCalendar();
        CloseStripItems();CancelStripSorting();
        CancelWidgetDrag();
        scale=nextScale;
        Rectangle compact=DisplayPlacement.Reflow(dockArea,previous,oldScale,target.Work,WidgetPixelSize(!dockEnabled),scale,dockEnabled?DockSide():"Free",dockEnabled?dockCorner:DockCorner.None);
        dockArea=target.Work;displayDevice=target.Device;dockX=compact.Left;dockY=compact.Top;
        dragCandidate=compactClickPending=false;hoverSince=leaveSince=DateTime.MinValue;ClearHoverTarget();
        Bounds=dockEnabled?DockBounds(WidgetPixelSize(dockExpanded)):compact;
        ApplyRegion();ApplyAppearance();KeepDialogsVisible(this,screens);SaveSettings();
    }
    private static void KeepDialogsVisible(Form owner,DisplayArea[] screens)
    {
        foreach(Form dialog in owner.OwnedForms){var target=DisplayPlacement.Choose(screens,null,dialog.Bounds);if(target!=null)dialog.Location=DisplayPlacement.Reflow(Rectangle.Empty,dialog.Bounds,1,target.Work,dialog.Size,1,"Free").Location;KeepDialogsVisible(dialog,screens);}
    }

    private void SetDockLayout(bool expand)
    {
        if (!dockEnabled) return;
        CancelWidgetDrag();
        ClearHoverTarget();ClearViewFeedback();
        expand = expand || expansionLocked;
        if (expand) {CloseStripItems();CancelStripSorting();}
        else CloseCalendar();
        bool opening=expand&&!dockExpanded;
        dockExpanded = expand;
        collapsedSince=expand?DateTime.MinValue:DateTime.UtcNow;
        if(opening)historyPage=0;
        highlightedHistoryBar=-1;
        if(TopMost!=topItem.Checked) TopMost=topItem.Checked;
        if(topItem.Checked)RestoreWindowLayer();
        Size size = WidgetPixelSize(expand);
        Rectangle bounds = DockBounds(size);
        ClientSize = size;
        Location = bounds.Location;
        ApplyRegion();
        hoverSince = leaveSince = DateTime.MinValue;
        ApplyAppearance();
        UpdateHoverPolling();
    }

    private bool watchingSession;
    private void SessionChanged(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if(!IsHandleCreated||IsDisposed||Disposing)return;
        if(InvokeRequired)
        {
            try { BeginInvoke((MethodInvoker)delegate {SessionChanged(sender,e);}); }
            catch(InvalidOperationException) { }
            return;
        }
        var reason=e.Reason;
        if(reason==Microsoft.Win32.SessionSwitchReason.SessionLock)sessionLocked=true;
        else if(reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock)sessionLocked=false;
        else return;
        maintenanceDue=DateTime.MinValue;
        UpdateHoverPolling();UpdateFullscreenPolling();
        if(sessionLocked)
        {
            CloseAlert();CloseDiscoveryTip();hoverRenderTimer.Stop();ReleaseHistoryLayer();
            if(catPlayback!=null)catPlayback.SetActive(false);
        }
        else { RefreshFullscreenVisibility();PollTick();ApplyAppearance(); }
    }

    private void WakeHover()
    {
        if(!hoverTimer.Enabled || hoverTimer.Interval==80)return;
        hoverTimer.Interval=80;
        HoverStep(Cursor.Position,DateTime.UtcNow);
    }

    private void UpdateHoverPolling()
    {
        bool needed=!sessionLocked&&pollingEnabled&&dockEnabled&&Visible&&hoverExpand&&!expansionLocked&&!settingsOpen&&!dataStatusOpen&&!CalendarOpen&&!StripMenuOpen&&!StripSorting&&!IsDisposed&&!Disposing;
        if(hoverTimer.Enabled!=needed){hoverSince=leaveSince=DateTime.MinValue;hoverTimer.Enabled=needed;}
    }

    private void HoverStep(Point pointer, DateTime now)
    {
        if(now<alertHoldUntil||alertTip!=null&&alertTip.Bounds.Contains(pointer)){hoverSince=leaveSince=DateTime.MinValue;return;}
        Rectangle hit=Bounds;hit.Inflate(4,4);
        bool nearby=hit.Contains(pointer);
        hoverTimer.Interval=nearby||dockExpanded?80:500;
        if(!nearby&&!dockExpanded){TrackDockPointer(false,now);return;}
        if(discoveryTip!=null&&discoveryTip.Bounds.Contains(pointer)){hoverSince=leaveSince=DateTime.MinValue;return;}
        if (!dockEnabled || !Visible || dragging || dragCandidate || CalendarOpen || StripMenuOpen || StripSorting || closePromptOpen || refreshPromptOpen || settingsOpen || dataStatusOpen || menu.Visible || trayMenu.Visible) { hoverSince = leaveSince = DateTime.MinValue; return; }
        if (!dockExpanded && CompactLayout().Tail.Contains(WidgetLayout.Logical(PointToClient(pointer),scale))) {hoverSince=DateTime.MinValue;return;}
        TrackDockPointer(nearby && Native.WindowFromPoint(pointer)==Handle,now);
    }

    private void TrackDockPointer(bool inside, DateTime now)
    {
        if(hoverSuppressed){hoverSince=leaveSince=DateTime.MinValue;if(!inside)hoverSuppressed=false;return;}
        if (expansionLocked || !hoverExpand) { hoverSince = leaveSince = DateTime.MinValue; return; }
        if (inside)
        {
            leaveSince = DateTime.MinValue;
            if (!dockExpanded) { if (hoverSince == DateTime.MinValue) hoverSince=now; if ((now-hoverSince).TotalMilliseconds>=HoverExpandMilliseconds) SetDockLayout(true); }
        }
        else
        {
            hoverSince = DateTime.MinValue;
            if (dockExpanded) { if (leaveSince == DateTime.MinValue) leaveSince=now; if ((now-leaveSince).TotalMilliseconds>=HoverCollapseMilliseconds) SetDockLayout(false); }
        }
    }

    private void UpdateExpansionMenu()
    { hoverExpandItem.Checked = !expansionLocked && hoverExpand; clickExpandItem.Checked = !expansionLocked && !hoverExpand; lockExpandItem.Checked = expansionLocked; }

    private void SetExpansionMode(bool hover)
    {
        ChangeExpansionMode(hover?WidgetExpansionMode.Hover:WidgetExpansionMode.Click);
    }

    private void LockExpansion()
    {
        ChangeExpansionMode(WidgetExpansionMode.Locked);
    }

    private void ChangeExpansionMode(WidgetExpansionMode mode)
    {
        bool changed=CapturePreferences().Expansion!=mode;
        expansionLocked=mode==WidgetExpansionMode.Locked;hoverExpand=mode==WidgetExpansionMode.Hover;dockEnabled=true;
        UpdateExpansionMenu();
        if(changed){SetDockLayout(expansionLocked);hoverSuppressed=!expansionLocked;}
        SaveSettings();
    }

    private void DismissPanel()
    {if(expansionLocked)return;SetDockLayout(false);hoverSuppressed=true;}

    private void UpdateFullscreenPolling()
    {
        fullscreenTimer.Enabled = !sessionLocked && pollingEnabled && fullscreenAutoHide && widgetVisible && IsHandleCreated && !Disposing && !IsDisposed;
    }

    private void RefreshFullscreenVisibility()
    {
        if(sessionLocked)return;
        if (!fullscreenTimer.Enabled) { ApplyFullscreenVisibility(false); return; }
        if (IsDisposed || Disposing || suspended || dragging || dragCandidate || settingsOpen || dataStatusOpen || closePromptOpen || refreshPromptOpen) return;
        ApplyFullscreenVisibility(FullscreenVisibility.ForegroundCoversWidget(Handle));
    }

    private void ApplyFullscreenVisibility(bool covered)
    {
        bool hide = fullscreenAutoHide && widgetVisible && covered;
        if (hide == fullscreenHidden) return;
        fullscreenHidden = hide;
        fullscreenTimer.Interval=hide?750:250;
        maintenanceDue=DateTime.MinValue;
        if(hide)CloseDiscoveryTip();
        clickCollapseAt = DateTime.MaxValue;
        if (hide) Hide();
        else if (widgetVisible)
        {
            Show();
            ApplyTaskbarState();
        }
    }

    private void HandleDeactivation()
    {
        if (fullscreenHidden || IsDisposed || Disposing) return;
        if (fullscreenTimer.Enabled && !expansionLocked && !hoverExpand && dockExpanded)
            clickCollapseAt = DateTime.UtcNow.AddMilliseconds(350);
        else CollapseClickPanel();
    }

    private void CollapseClickPanel()
    {
        if (widgetVisible && !fullscreenHidden && !expansionLocked && !hoverExpand && dockExpanded && !ContainsFocus && !menu.Visible && !trayMenu.Visible && !refreshPromptOpen && !settingsOpen && !dataStatusOpen && !CalendarOpen && !closePromptOpen && !IsDisposed)
            DismissPanel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CloseCalendar();
            CloseStripItems();
            if (cornerSnapGuide != null) { cornerSnapGuide.Dispose(); cornerSnapGuide = null; }
            if(alerts!=null)alerts.Flush(UsageHistory.Now());
            CloseAlert();StopDiscovery();
            hoverTipTimer.Dispose();
            hoverTip.Dispose();
            if(stripHint!=null)stripHint.Dispose();
            if(networkEventsSubscribed){NetworkChange.NetworkAvailabilityChanged-=NetworkAvailabilityChanged;NetworkChange.NetworkAddressChanged-=NetworkAddressChanged;networkEventsSubscribed=false;}
            ReleaseHistoryLayer();
            if(watchingSession)Microsoft.Win32.SystemEvents.SessionSwitch-=SessionChanged;
            hoverTimer.Stop(); hoverTimer.Dispose();
            hoverRenderTimer.Stop(); hoverRenderTimer.Dispose();
            feedbackTimer.Stop();feedbackTimer.Dispose();
            fullscreenTimer.Stop();fullscreenTimer.Dispose();
            if(catPlayback!=null){catPlayback.Dispose();catPlayback=null;}
            timer.Stop();
            if (!PortablePreview.Active)
            {
                history.Flush();
                adaptive.Save();
                deepSeekHistory.Flush();
                trends.Flush(DateTime.UtcNow);
            }
            SavePeripheral(true);
            batteryLife.Save();
            if(incidentHistory!=null)
            {
                ObserveStorageIncidents(DateTime.UtcNow);
                incidentHistory.Flush(DateTime.UtcNow);
            }
            if(balanceRead!=null)balanceRead.Cancel();
            if(quotaRead!=null)quotaRead.Cancel();
            if(sportsSource!=null)sportsSource.SetVisible(false);
            if(footballSportsSource!=null)footballSportsSource.SetVisible(false);
            if(PortableQuota.Recording){DetachLog();RetryLogs(DateTime.MaxValue);}
            usageReader.Dispose();
            timer.Dispose();
            tray.Visible = false;
            tray.Dispose();
            if (trayImage != null) trayImage.Dispose();
            tip.Dispose();
            ClearCornerMenu();
            menu.Dispose();
            trayMenu.Dispose();
            menuFont.Dispose();
            if (Icon != null) Icon.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class ClosePrompt : Form
{
    private readonly Font bodyFont = Typography.Dialog(9.5f);
    private readonly Font headingFont = Typography.Dialog(14f,true);
    private readonly bool dark;

    internal ClosePrompt(bool darkMode, Icon appIcon, bool keepOnTop)
    {
        dark = darkMode;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = bodyFont;
        Text = "关闭" + Program.DisplayName;
        AccessibleName = Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = keepOnTop;
        Opacity = 1.0;
        ClientSize = new Size(510, 250);
        BackColor = dark ? Color.FromArgb(28, 32, 39) : Color.FromArgb(249, 251, 253);
        ForeColor = dark ? Color.FromArgb(243, 247, 250) : Color.FromArgb(27, 42, 54);
        if (appIcon != null) Icon = (Icon)appIcon.Clone();

        Label heading = new Label();
        heading.Text = "请选择关闭方式";
        heading.Font = headingFont;
        heading.SetBounds(24, 22, 460, 36);
        Controls.Add(heading);

        Label description = new Label();
        description.Text = "收起到托盘：移除任务栏按钮，桌面组件继续显示。\r\n"
            + "退出程序：结束运行，停止更新电量和用量。";
        description.SetBounds(26, 75, 460, 56);
        Controls.Add(description);

        Label restoreHint = new Label();
        restoreHint.Text = "收起后，双击右下角托盘图标可恢复任务栏按钮。";
        restoreHint.ForeColor = dark ? Color.FromArgb(169, 184, 197) : Color.FromArgb(98, 119, 133);
        restoreHint.SetBounds(26, 144, 460, 28);
        Controls.Add(restoreHint);

        Button minimize = ChoiceButton("收起到托盘", DialogResult.No, true);
        minimize.SetBounds(111, 195, 160, 36);
        minimize.TabIndex = 0;
        Controls.Add(minimize);

        Button exit = ChoiceButton("退出程序", DialogResult.Yes, false);
        exit.SetBounds(281, 195, 110, 36);
        exit.TabIndex = 1;
        Controls.Add(exit);

        Button cancel = ChoiceButton("取消", DialogResult.Cancel, false);
        cancel.SetBounds(401, 195, 85, 36);
        cancel.TabIndex = 2;
        Controls.Add(cancel);

        AcceptButton = minimize;
        CancelButton = cancel;
        ActiveControl = minimize;
    }

    private Button ChoiceButton(string text, DialogResult result, bool primary)
    {
        Button button = new Button();
        button.Text = text;
        button.AccessibleName = text;
        button.DialogResult = result;
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Color.FromArgb(37, 99, 193)
            : (dark ? Color.FromArgb(43, 49, 59) : Color.FromArgb(238, 242, 247));
        button.ForeColor = primary ? Color.White : ForeColor;
        button.FlatAppearance.BorderColor = primary ? Color.FromArgb(37, 99, 193)
            : (dark ? Color.FromArgb(73, 84, 99) : Color.FromArgb(202, 211, 222));
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Icon != null) Icon.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            headingFont.Dispose();
            bodyFont.Dispose();
        }
    }
}

internal sealed class WidgetMenuColors : ProfessionalColorTable
{
    private readonly bool dark;
    internal WidgetMenuColors(bool darkMode) { dark = darkMode; UseSystemColors = false; }
    private Color Background { get { return Color.FromArgb(31, 36, 44); } }
    private Color Selection { get { return Color.FromArgb(61, 76, 92); } }
    private Color Border { get { return Color.FromArgb(74, 86, 101); } }
    public override Color ToolStripDropDownBackground { get { return dark ? Background : base.ToolStripDropDownBackground; } }
    public override Color ImageMarginGradientBegin { get { return dark ? Background : base.ImageMarginGradientBegin; } }
    public override Color ImageMarginGradientMiddle { get { return dark ? Background : base.ImageMarginGradientMiddle; } }
    public override Color ImageMarginGradientEnd { get { return dark ? Background : base.ImageMarginGradientEnd; } }
    public override Color MenuBorder { get { return dark ? Border : base.MenuBorder; } }
    public override Color MenuItemBorder { get { return dark ? Border : base.MenuItemBorder; } }
    public override Color MenuItemSelected { get { return dark ? Selection : base.MenuItemSelected; } }
    public override Color MenuItemSelectedGradientBegin { get { return dark ? Selection : base.MenuItemSelectedGradientBegin; } }
    public override Color MenuItemSelectedGradientEnd { get { return dark ? Selection : base.MenuItemSelectedGradientEnd; } }
    public override Color MenuItemPressedGradientBegin { get { return dark ? Selection : base.MenuItemPressedGradientBegin; } }
    public override Color MenuItemPressedGradientMiddle { get { return dark ? Selection : base.MenuItemPressedGradientMiddle; } }
    public override Color MenuItemPressedGradientEnd { get { return dark ? Selection : base.MenuItemPressedGradientEnd; } }
    public override Color CheckBackground { get { return dark ? Selection : base.CheckBackground; } }
    public override Color CheckSelectedBackground { get { return dark ? Selection : base.CheckSelectedBackground; } }
    public override Color CheckPressedBackground { get { return dark ? Selection : base.CheckPressedBackground; } }
    public override Color SeparatorDark { get { return dark ? Border : base.SeparatorDark; } }
    public override Color SeparatorLight { get { return dark ? Background : base.SeparatorLight; } }
}









