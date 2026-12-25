using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class PortablePreview
{
    internal const string Name = "余量监控 · 便携预览";
    internal static bool Active { get; private set; }
    internal static string DataDirectory { get; private set; }
    internal static uint ShowMessage { get; private set; }

    internal static string DataFile(string name)
    {
        return Path.Combine(DataDirectory ?? AppDomain.CurrentDomain.BaseDirectory, name);
    }

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string instance;
        try
        {
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (String.IsNullOrWhiteSpace(local) || !Path.IsPathRooted(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrWhiteSpace(local) || !Path.IsPathRooted(local))
                throw new IOException("找不到 Windows 本地应用数据目录。");
            instance = UseProfile(local);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is ArgumentException)) throw;
            MessageBox.Show("无法创建便携预览的数据目录。请确认当前 Windows 账户可以写入本地应用数据。",Name,
                MessageBoxButtons.OK,MessageBoxIcon.Warning);
            Environment.ExitCode = 1;
            return;
        }
        bool created;
        using (var mutex = new Mutex(true,"Local\\" + instance,out created))
        {
            if (!created)
            {
                Native.PostMessage(Native.HWND_BROADCAST,ShowMessage,IntPtr.Zero,IntPtr.Zero);
                return;
            }
            if(WelcomeFlow.Start())Application.Run(new BatteryWidget());
        }
    }

    internal static string UseProfile(string local)
    {
        DataDirectory = Path.GetFullPath(Path.Combine(local,"RemainingMonitorPreview"));
        Directory.CreateDirectory(DataDirectory);
        string instance = "RemainingMonitorPreview_" + WindowsPeripherals.Key(DataDirectory.ToUpperInvariant());
        ShowMessage = Native.RegisterWindowMessage(instance);
        Active = true;
        PortableQuota.Load();
        return instance;
    }

    internal static bool IsSample(DisplayItem item)
    { return item == DisplayItem.Battery || PortableQuota.Sample&&(item == DisplayItem.FiveHour || item == DisplayItem.Week || item==DisplayItem.CodexQuota); }

    internal static UsageSnapshot ExampleUsage()
    {
        long now = UsageHistory.Now();
        return new UsageSnapshot {
            QueriedAt = now,
            FiveHour = new UsageWindow { WindowDurationMins = 300, RemainingPercent = 66, ResetsAt = now + 6400 },
            Weekly = new UsageWindow { WindowDurationMins = 10080, RemainingPercent = 91, ResetsAt = now + 4 * 86400 },
        };
    }

    internal static void ExampleHistory(UsageHistory history, UsageSnapshot usage)
    {
        history.Points.Clear();
        for (int i = 0; i <= 36; i++)
        {
            double spent = (i / 3) * 2 + (i >= 14 ? 5 : 0) + (i >= 28 ? 5 : 0);
            history.Points.Add(new UsagePoint {
                Time = usage.QueriedAt - (36 - i) * 300,
                Five = 100 - spent,
                Week = 96 - i * 5.0 / 36,
                FiveReset = usage.FiveHour.ResetsAt.Value,
                WeekReset = usage.Weekly.ResetsAt.Value,
                ExpectedSeconds = 300,
            });
        }
    }
}

// Portable subscriptions are separate from the layout: an old sample profile
// or an imported layout must never grant permission to start Codex.
internal static class PortableQuota
{
    private const string Permit="codex-consent-v1.txt",Last="codex-last-v1.json";
    internal static bool Recording {get;private set;}
    internal static bool Live {get;private set;}
    internal static bool Sample {get{return PortablePreview.Active&&!Live;}}
    internal static void Load()
    {
        Live=Recording=false;
        try{string path=PortablePreview.DataFile(Permit);
            string value=File.Exists(path)&&new FileInfo(path).Length<64?File.ReadAllText(path):"";
            Recording=value=="codex-quota-v2";Live=Recording||value=="codex-quota-v1";}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static void Set(bool enable)
    {
        if(!PortablePreview.Active)return;
        string path=PortablePreview.DataFile(Permit);
        if(enable)File.WriteAllText(path,"codex-quota-v2");
        else {
            PortableHistory.Erase();
            File.Delete(PortablePreview.DataFile(Last)+".tmp");
            File.Delete(PortablePreview.DataFile(Last));File.Delete(path);
        }
        Recording=enable;
        if(enable!=Live||!enable)Clear();
        Live=enable;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetPackagesByPackageFamily(string family,ref uint count,IntPtr names,ref uint length,IntPtr buffer);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetPackagePathByFullName(string name,ref uint length,StringBuilder path);
    // Ask Windows for the installed package. Never execute a binary next to a downloaded zip.
    internal static string Locate()
    {
        const string family="OpenAI.Codex_2p2nqsd0c76g0";
        try{
            uint count=0,length=0;
            if(GetPackagesByPackageFamily(family,ref count,IntPtr.Zero,ref length,IntPtr.Zero)==122&&count>0&&count<128&&length<65536){
                IntPtr names=Marshal.AllocHGlobal((int)count*IntPtr.Size),buf=Marshal.AllocHGlobal((int)length*2);
                try{
                    if(GetPackagesByPackageFamily(family,ref count,names,ref length,buf)==0)
                        for(int i=0;i<count;i++){
                            string name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(names,i*IntPtr.Size));
                            uint n=32768;var path=new StringBuilder((int)n);
                            if(GetPackagePathByFullName(name,ref n,path)!=0)continue;
                            string exe=Path.Combine(path.ToString(),"app","resources","codex.exe");
                            if(File.Exists(exe))return exe;
                        }
                }finally{Marshal.FreeHGlobal(buf);Marshal.FreeHGlobal(names);}
            }
        }catch(EntryPointNotFoundException){}catch(IOException){}catch(UnauthorizedAccessException){}
        return null;
    }
    internal static string Identity(Dictionary<string,object> account)
    {
        object type,email,workspace,plan;
        if(account==null||!account.TryGetValue("type",out type)||(string)type!="chatgpt")throw new InvalidOperationException("sign-in");
        if(!account.TryGetValue("email",out email)||String.IsNullOrWhiteSpace(email as string))return null;
        account.TryGetValue("workspaceName",out workspace);account.TryGetValue("planType",out plan);
        return WindowsPeripherals.Key(new JavaScriptSerializer().Serialize(new[]{email,workspace,plan}));
    }
    private sealed class Stored
    {
        public string Key;
        public UsageSnapshot Value;
        public Stored(){}
    }
    internal static void Clear()
    {
        try{File.Delete(PortablePreview.DataFile(Last));}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static void Save(string key,UsageSnapshot value)
    {
        if(!Live||!WindowsPeripherals.ValidKey(key)||value==null){Clear();return;}
        string path=PortablePreview.DataFile(Last),tmp=path+".tmp";
        try{
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(new Stored{Key=key,Value=value}));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static UsageSnapshot Recent(string key)
    {
        if(!Live||!WindowsPeripherals.ValidKey(key))return null;
        try{
            string path=PortablePreview.DataFile(Last);
            if(!File.Exists(path)||new FileInfo(path).Length>8192)return null;
            var saved=new JavaScriptSerializer().Deserialize<Stored>(File.ReadAllText(path));
            if(saved==null||saved.Key!=key)return null;
            var v=saved.Value;long now=UsageHistory.Now();
            if(v==null||v.QueriedAt>now||now-v.QueriedAt>86400)return null;
            if(!Valid(v.FiveHour,300,now))v.FiveHour=null;
            if(!Valid(v.Weekly,10080,now))v.Weekly=null;
            v.Unavailable=true;
            return v.FiveHour==null&&v.Weekly==null?null:v;
        }catch(Exception){return null;}
    }
    internal static bool Valid(UsageWindow w,int minutes,long now)
    {
        return w!=null&&w.WindowDurationMins==minutes&&w.RemainingPercent>=0&&w.RemainingPercent<=100&&
            (!w.ResetsAt.HasValue||w.ResetsAt.Value>now&&w.ResetsAt.Value<=now+minutes*60L+300);
    }
}

internal sealed partial class BatteryWidget
{
    private ToolStripMenuItem connectQuota,legacyHistory;
    private void EnableLegacyHistory(){
        if(MessageBox.Show(this,"从现在开始按账号在本机保留 7 天额度采样和 365 天每日汇总？",PortablePreview.Name,MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        try{PortableQuota.Set(true);}catch(Exception){MessageBox.Show(this,"无法保存授权。");return;}
        legacyHistory.Visible=false;ResetPortableQuota();NormalizeHistory();ResizeHistoryView();RefreshAll();
    }
    private void TogglePortableQuota()
    {
        bool on=!PortableQuota.Live;
        if(on&&PortableQuota.Locate()==null){
            MessageBox.Show(this,"未找到支持的 Windows 版 Codex。请安装并登录后重试。",PortablePreview.Name);return;
        }
        if(MessageBox.Show(this,on?"通过本机 Codex 联网读取当前账户的额度和重置时间？\r\n不读取对话。仅在本机按账号保存识别摘要、最近额度、7 天采样和 365 天每日汇总。":
            "停止查询并清除本机公开版所有账号的额度、历史及备份？保留的 Codex 图标会切回标有「示例」的演示数据。",
            PortablePreview.Name,MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)return;
        try{PortableQuota.Set(on);}
        catch(Exception){MessageBox.Show(this,"无法保存授权，请检查本机配置目录。");return;}
        connectQuota.Checked=on;if(!on)deferredLogs.Clear();
        if(legacyHistory!=null)legacyHistory.Visible=false;
        ResetPortableQuota();
        if(on&&!displayItems.HasCodex&&!ApplyDisplayProfile(displayItems.SetQuota(CodexStripMode.Both))){
            MessageBox.Show(this,"未能添加额度图标。请在显示项目中重新选择。");}
        NormalizeHistory();if(dockEnabled)SetDockLayout(dockExpanded);else ResizeHistoryView();ApplyAppearance();RefreshModules(DateTime.UtcNow,true);
    }
    private void ResetPortableQuota()
    {
        DetachLog();Interlocked.Increment(ref usageEpoch);
        if(quotaRead!=null)quotaRead.Cancel();
        usageReader.CancelCurrent();usageFailures=0;usageCached=false;usageError=null;
        usage=PortableQuota.Sample?PortablePreview.ExampleUsage():null;
        history.Points.Clear();
        if(PortableQuota.Sample)PortablePreview.ExampleHistory(history,usage);
        ReleaseHistoryLayer();nextUsageRefresh=DateTime.MinValue;
    }
    private void ReadPortableQuota()
    {
        if(!PortableQuota.Live||!WatchQuota||usageBusy||suspended||IsDisposed||Disposing)return;
        usageBusy=true;int epoch=usageEpoch;
        quotaRead=new CancellationTokenSource();var cancel=quotaRead.Token;
        ApplyAppearance();
        ThreadPool.QueueUserWorkItem(delegate{
            string identity=null,error=null;
            UsageSnapshot next=null;
            try{next=SourceReadContext.Run(cancel,()=>usageReader.ReadPortable(key=>identity=key));}
            catch(FileNotFoundException){error="未找到 Codex";}
            catch(InvalidOperationException){error="请登录 Codex";identity=null;}
            catch(InvalidDataException){error="未提供适用额度";identity=null;}
            catch(Exception){error="更新失败";}
            try{
                if(IsDisposed||Disposing)return;
                BeginInvoke((MethodInvoker)delegate{
                    if(IsDisposed||Disposing)return;
                    usageBusy=false;
                    if(quotaRead!=null){quotaRead.Dispose();quotaRead=null;}
                    if(epoch!=usageEpoch||!PortableQuota.Live||!WatchQuota||suspended)return;
                    CompletePortableQuota(next,identity,error);
                });
            }catch(InvalidOperationException){}
        });
    }
    private void CompletePortableQuota(UsageSnapshot next,string identity,string error)
    {
        long now=UsageHistory.Now();
        if(next!=null){
            if(!PortableQuota.Valid(next.FiveHour,300,now))next.FiveHour=null;
            if(!PortableQuota.Valid(next.Weekly,10080,now))next.Weekly=null;
            if(next.FiveHour==null&&next.Weekly==null){next=null;identity=null;error="未提供适用额度";}
        }
        ObservePortable(identity,next);
        usageCached=next==null;
        if(next==null){
            usage=PortableQuota.Recent(identity);
            if(usage==null)PortableQuota.Clear();
            usageFailures=Math.Min(4,usageFailures+1);
        }else{
            usage=next;usageFailures=0;
            PortableQuota.Save(identity,next);
        }
        usageError=error;
        nextUsageRefresh=DateTime.UtcNow.AddSeconds(UsageRetrySeconds(usageFailures));
        ApplyAppearance();UpdateTooltip();
    }
    private void ExpirePortableWindows()
    {
        long now=UsageHistory.Now();
        bool five=usage.FiveHour!=null&&!PortableQuota.Valid(usage.FiveHour,300,now);
        bool week=usage.Weekly!=null&&!PortableQuota.Valid(usage.Weekly,10080,now);
        if(!five&&!week)return;
        if(five)usage.FiveHour=null;
        if(week)usage.Weekly=null;
        if(usage.FiveHour==null&&usage.Weekly==null)usage=null;
        nextUsageRefresh=DateTime.MinValue;
        ApplyAppearance();
    }
    private string PortableStatus()
    {
        if(usage==null)return usageBusy?"查询中":usageError??"等待读取";
        if(usageCached)return "过期 · "+DataStatusText.UnixSeconds(usage.QueriedAt).Value.ToLocalTime().ToString("HH:mm");
        return usageBusy?"更新中":"已更新";
    }
}
