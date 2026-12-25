using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using System.Text;

// Active only in the desktop entry point. No device identifiers, error payloads or balances.
internal sealed class StartupTrace
{
    internal static StartupTrace Current;
    private readonly string file;
    private readonly List<string> lines=new List<string>();
    private readonly Dictionary<string,long> waiting=new Dictionary<string,long>();
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private EventWaitHandle exit;
    private bool writeFailed;
    internal StartupTrace(string folder)
    {
        file=Path.Combine(folder,"运行恢复记录.txt");
        try{
            if(File.Exists(file)&&new FileInfo(file).Length<65536)
                lines.AddRange(File.ReadAllLines(file,Encoding.UTF8));
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal void Mark(string message)
    {
        lines.Add(DateTime.Now.ToString("MM-dd HH:mm:ss")+"  "+message);
        if(lines.Count>80)lines.RemoveRange(0,lines.Count-80);
        try{
            string tmp=file+".tmp";
            File.WriteAllLines(tmp,lines,Encoding.UTF8);
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            writeFailed=false;
        }catch(IOException){writeFailed=true;}catch(UnauthorizedAccessException){writeFailed=true;}
    }
    internal void Begin(string reason)
    {
        waiting.Clear();
        Mark(reason);
    }
    internal void Track(string name){waiting[name]=clock.ElapsedMilliseconds;}
    internal void Read(string name,bool success)
    {
        long started;
        if(!success||!waiting.TryGetValue(name,out started))return;
        waiting.Remove(name);
        Mark(name+" 首次成功  "+(clock.ElapsedMilliseconds-started)+" 毫秒");
    }
    internal void Start(string[] args)
    {
        int count=0;
        if(args.Length!=2||args[0]!="--recovered"||!Int32.TryParse(args[1],out count)||count<1||count>3)count=0;
        Begin(count==0?"程序启动":"异常后恢复 "+count+"/3");
        try{
            var dir=AppDomain.CurrentDomain.BaseDirectory;
            var helper=Path.Combine(dir,"GptSync.exe");
            if(!File.Exists(helper)||FileVersionInfo.GetVersionInfo(helper).FileVersion!="1.0.0.1"){
                Mark("恢复助手缺失或版本不匹配");return;
            }
            string token=Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(dir,"startup-session.id"),token);
            exit=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\RemainingExit_"+token);
            using(var self=Process.GetCurrentProcess()){
                string command="--wait-widget "+self.Id+" "+self.StartTime.ToUniversalTime().Ticks+" "+token+" "+count;
                using(var p=Process.Start(new ProcessStartInfo(helper,command){UseShellExecute=false,WorkingDirectory=dir,CreateNoWindow=true})){}
            }
        }catch(Exception e){Mark("恢复助手未能启动 "+e.GetType().Name);}
    }
    internal void Ready()
    {
        using(var self=Process.GetCurrentProcess())
            Mark("窗口就绪  进程启动后 "+Math.Max(0,(DateTime.UtcNow-self.StartTime.ToUniversalTime()).TotalMilliseconds).ToString("0")+" 毫秒");
    }
    internal void Expected(string reason)
    {
        if(exit!=null)exit.Set();
        Mark(reason);
    }
    internal string Report()
    {
        int start=Math.Max(0,lines.Count-16);
        return (writeFailed?"记录写入失败，以下为内存记录。\r\n":"")+
            String.Join("\r\n",lines.GetRange(start,lines.Count-start))+
            "\r\n按本机时间记录。首次成功从开始等待计时，包括等待客户端或设备连接的时间。";
    }
}
internal sealed partial class BatteryWidget
{
    private void TraceReaders(RefreshTargets targets)
    {
        var trace=StartupTrace.Current;
        if(trace==null)return;
        if((targets&RefreshTargets.Battery)!=0)trace.Track("鼠标");
        if((targets&RefreshTargets.Peripherals)!=0)trace.Track("外设");
        if((targets&RefreshTargets.Usage)!=0){trace.Track("Codex");trace.Track("Token");}
        if((targets&RefreshTargets.DeepSeek)!=0)trace.Track("DeepSeek");
        if((targets&RefreshTargets.Nba)!=0)trace.Track("NBA");
        if((targets&RefreshTargets.PremierLeague)!=0)trace.Track("英超");
    }
}
