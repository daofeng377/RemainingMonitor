using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class DesktopClientState
{
    internal bool GptOpen,DeepSeekOpen;
}
internal static class DesktopClients
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size,Usage,Id;
        internal IntPtr Heap;
        internal uint Module,Threads,Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Name;
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",EntryPoint="Process32FirstW",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool Process32First(IntPtr snapshot,ref ProcessEntry entry);
    [DllImport("kernel32.dll",EntryPoint="Process32NextW",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool Process32Next(IntPtr snapshot,ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid,out uint session);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr handle,uint flags,StringBuilder name,ref uint length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    internal static bool IsGptPath(string path)
    {
        if(String.IsNullOrEmpty(path) || !Path.GetFileName(path).Equals("ChatGPT.exe",StringComparison.OrdinalIgnoreCase)) return false;
        string app=Path.GetDirectoryName(path), package=app==null?null:Path.GetDirectoryName(app);
        if(app==null || package==null || !Path.GetFileName(app).Equals("app",StringComparison.OrdinalIgnoreCase)) return false;
        string name=Path.GetFileName(package);
        return name.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase) && name.EndsWith("__2p2nqsd0c76g0",StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(Path.GetDirectoryName(package)).Equals("WindowsApps",StringComparison.OrdinalIgnoreCase);
    }
    private static string ImagePath(uint pid)
    {
        IntPtr handle=OpenProcess(0x1000,false,(int)pid);
        if(handle==IntPtr.Zero)return "";
        try { uint length=32768; StringBuilder path=new StringBuilder((int)length); return QueryFullProcessImageName(handle,0,path,ref length)?path.ToString():""; }
        finally { CloseHandle(handle); }
    }
    internal static int MatchProcess(string name,uint session,string path,uint currentSession)
    {
        if(session!=currentSession||String.IsNullOrEmpty(path))return 0;
        if(String.Equals(name,"ChatGPT.exe",StringComparison.OrdinalIgnoreCase)&&IsGptPath(path))return 1;
        if(String.Equals(name,"DeepSeek Harness.exe",StringComparison.OrdinalIgnoreCase)&&String.Equals(Path.GetFileName(path),"DeepSeek Harness.exe",StringComparison.OrdinalIgnoreCase))return 2;
        return 0;
    }
    internal static DesktopClientState Read() {return ReadSelected(true,true);}
    internal static DesktopClientState ReadSelected(bool codex,bool deepSeek)
    {
        if(!codex&&!deepSeek)return new DesktopClientState();
        uint session;
        if(!ProcessIdToSessionId(GetCurrentProcessId(),out session))return LegacyRead(codex,deepSeek);
        return InspectSnapshot(CreateToolhelp32Snapshot(2,0),session,codex,deepSeek);
    }
    private static DesktopClientState ReadSnapshot(IntPtr snapshot,uint session)
    {return InspectSnapshot(snapshot,session,true,true);}
    private static DesktopClientState InspectSnapshot(IntPtr snapshot,uint session,bool codex,bool deepSeek)
    {
        if(snapshot==IntPtr.Zero||snapshot==new IntPtr(-1))return LegacyRead(codex,deepSeek);
        try
        {
            var state=new DesktopClientState();
            var entry=new ProcessEntry {Size=(uint)Marshal.SizeOf(typeof(ProcessEntry))};
            if(!Process32First(snapshot,ref entry))return LegacyRead(codex,deepSeek);
            do
            {
                bool gpt=String.Equals(entry.Name,"ChatGPT.exe",StringComparison.OrdinalIgnoreCase);
                bool ds=String.Equals(entry.Name,"DeepSeek Harness.exe",StringComparison.OrdinalIgnoreCase);
                if((codex&&gpt&&!state.GptOpen)||(deepSeek&&ds&&!state.DeepSeekOpen))
                {
                    uint targetSession;
                    if(ProcessIdToSessionId(entry.Id,out targetSession)&&targetSession==session)
                    {
                        int match=MatchProcess(entry.Name,targetSession,ImagePath(entry.Id),session);
                        if(match==1)state.GptOpen=true;else if(match==2)state.DeepSeekOpen=true;
                    }
                }
                if((!codex||state.GptOpen)&&(!deepSeek||state.DeepSeekOpen))return state;
            }while(Process32Next(snapshot,ref entry));
            // A truncated enumeration is retried through the existing path.
            return Marshal.GetLastWin32Error()==18?state:LegacyRead(codex,deepSeek);
        }
        finally {CloseHandle(snapshot);}
    }
    internal static bool GptOpen() {return ReadSelected(true,false).GptOpen;}
    internal static bool DeepSeekOpen() {return ReadSelected(false,true).DeepSeekOpen;}
    private static DesktopClientState LegacyRead(bool codex,bool deepSeek)
    {
        int session;using(var self=Process.GetCurrentProcess())session=self.SessionId;
        return new DesktopClientState {GptOpen=codex&&LegacyOpen("ChatGPT",true,session),DeepSeekOpen=deepSeek&&LegacyOpen("DeepSeek Harness",false,session)};
    }
    private static bool LegacyOpen(string name,bool gpt,int session)
    {
        Process[] processes=Process.GetProcessesByName(name);
        try
        {
            foreach(Process p in processes)
            {
                try {if(p.SessionId==session&&(gpt?IsGptPath(ImagePath((uint)p.Id)):String.Equals(Path.GetFileName(ImagePath((uint)p.Id)),"DeepSeek Harness.exe",StringComparison.OrdinalIgnoreCase)))return true;}
                catch(InvalidOperationException) { }
                catch(System.ComponentModel.Win32Exception) { }
            }
            return false;
        }
        finally {foreach(Process p in processes)p.Dispose();}
    }
}
internal sealed class DeepSeekBalance
{
    public decimal? Balance;
    public string Currency;
    public long ObservedAt;
    [ScriptIgnore] public bool ClientOpen;
    [ScriptIgnore] public string Error;
    [ScriptIgnore] public bool Waiting;
    internal bool Fresh(DateTimeOffset now) { long age=now.ToUnixTimeMillisecondsCompat()-ObservedAt;return ObservedAt>0 && age>=-60000 && age<=120000; }
    internal bool Available { get { return ClientOpen && !Waiting && Error==null && Balance.HasValue && Fresh(DateTimeOffset.UtcNow); } }
    internal string Status
    {
        get
        {
            if(!ClientOpen)return Balance.HasValue?"客户端未启动 · 最近记录":"客户端未启动";
            if(Waiting)return Balance.HasValue?"等待更新 · 最近记录":"等待更新";
            if(Error!=null)return Balance.HasValue?"读取失败 · 最近记录":"尚未读取余额";
            if(!Balance.HasValue)return "尚未读取余额";
            return Fresh(DateTimeOffset.UtcNow)?"客户端同步":"记录已过期";
        }
    }
    internal string Amount { get { return Balance.HasValue?(Currency=="CNY"?"¥":Currency=="USD"?"$":Currency+" ")+Balance.Value.ToString("0.00",CultureInfo.InvariantCulture):"--"; } }
}
internal static class BalanceTime
{
    internal static long ToUnixTimeMillisecondsCompat(this DateTimeOffset date) { return (long)(date.UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds; }
}
internal static class DeepSeekBalanceReader
{
    private static readonly string Cache=PortablePreview.DataFile("deepseek-cache.json");
    private static readonly object SourceSync=new object();
    private static string sourcePath,lastCacheText;
    private static long sourceLength,sourceWriteTicks;
    private static DeepSeekBalance sourceValue,lastGoodValue;
    private static DeepSeekBalance Copy(DeepSeekBalance value,bool open)
    {return new DeepSeekBalance {Balance=value.Balance,Currency=value.Currency,ObservedAt=value.ObservedAt,ClientOpen=open,Error=value.Error};}
    private static void SaveCache(DeepSeekBalance value)
    {
        if(SourceReadContext.Stopped)return;
        string text=new JavaScriptSerializer().Serialize(value);
        if(text==lastCacheText&&File.Exists(Cache))return;
        try {File.WriteAllText(Cache,text,Encoding.UTF8);lastCacheText=text;}
        catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
    internal static DeepSeekBalance Parse(string json,bool open)
    {
        var serializer=new JavaScriptSerializer { MaxJsonLength=16777216 };
        var root=serializer.DeserializeObject(json) as Dictionary<string,object>;
        if(root==null)throw new InvalidDataException();
        object raw,accountingRaw;
        decimal amount;
        if(!root.TryGetValue("lastBalance",out raw) || raw==null || !Decimal.TryParse(Convert.ToString(raw,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out amount) || amount<0)throw new InvalidDataException();
        var accounting=root.TryGetValue("accounting",out accountingRaw)?accountingRaw as Dictionary<string,object>:null;
        object activeRaw,booksRaw;
        if(accounting==null || !accounting.TryGetValue("active",out activeRaw) || !accounting.TryGetValue("books",out booksRaw))throw new InvalidDataException();
        var books=booksRaw as Dictionary<string,object>; object bookRaw;
        if(books==null || !books.TryGetValue(Convert.ToString(activeRaw,CultureInfo.InvariantCulture),out bookRaw))throw new InvalidDataException();
        var book=bookRaw as Dictionary<string,object>; object timeRaw,currencyRaw;
        long observed;
        if(book==null || !book.TryGetValue("lastAt",out timeRaw) || !Int64.TryParse(Convert.ToString(timeRaw,CultureInfo.InvariantCulture),out observed) || observed<=0 || !book.TryGetValue("currency",out currencyRaw))throw new InvalidDataException();
        string currency=Convert.ToString(currencyRaw,CultureInfo.InvariantCulture).ToUpperInvariant();
        if(currency!="CNY" && currency!="USD")throw new InvalidDataException();
        return new DeepSeekBalance { Balance=amount,Currency=currency,ObservedAt=observed,ClientOpen=open };
    }
    private const string PlatformBalanceUrl="https://platform.deepseek.com/api/v0/users/get_user_summary";
    internal static string HomePath()
    {
        string home=Environment.GetEnvironmentVariable("DSH_HOME",EnvironmentVariableTarget.User);
        if(String.IsNullOrWhiteSpace(home))home=Environment.GetEnvironmentVariable("DSH_HOME");
        if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dsh");
        return home;
    }
    internal static string SourcePath() { return Path.Combine(HomePath(),".dshw-usage.json"); }
    private static string PlatformToken(string path)
    {
        try
        {
            if(!File.Exists(path))return null;
            Match match=Regex.Match(File.ReadAllText(path,Encoding.UTF8),@"(?s)deepseek-account-platform/default:.*?\btoken:\s*([^\s#]+)");
            if(!match.Success)return null;
            string token=match.Groups[1].Value.Trim('"','\'');
            return token.Length==0?null:token;
        }
        catch(IOException) { return null; }
        catch(UnauthorizedAccessException) { return null; }
    }
    private static object Field(Dictionary<string,object> node,string name)
    {
        object value;
        return node!=null && node.TryGetValue(name,out value)?value:null;
    }
    private static int Code(object value)
    {
        int number;
        return value!=null && Int32.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.Integer,CultureInfo.InvariantCulture,out number)?number:-1;
    }
    internal static DeepSeekBalance ParsePlatform(string json,bool open)
    {
        try
        {
            var serializer=new JavaScriptSerializer { MaxJsonLength=4194304 };
            var root=serializer.DeserializeObject(json) as Dictionary<string,object>;
            if(root==null || Code(Field(root,"code"))!=0)return null;
            var data=Field(root,"data") as Dictionary<string,object>;
            if(data==null || Code(Field(data,"biz_code"))!=0)return null;
            var biz=Field(data,"biz_data") as Dictionary<string,object>;
            var wallets=Field(biz,"normal_wallets") as object[];
            if(wallets==null)return null;
            decimal cny=-1,usd=-1;
            foreach(object item in wallets)
            {
                var wallet=item as Dictionary<string,object>;
                if(wallet==null)continue;
                string current=Convert.ToString(Field(wallet,"currency"),CultureInfo.InvariantCulture);
                decimal value;
                if((current!="CNY" && current!="USD") || !Decimal.TryParse(Convert.ToString(Field(wallet,"balance"),CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out value) || value<0)continue;
                if(current=="CNY")cny=value;else usd=value;
            }
            decimal amount;string currency;
            if(cny>0){amount=cny;currency="CNY";}
            else if(usd>0){amount=usd;currency="USD";}
            else if(cny>=0){amount=cny;currency="CNY";}
            else if(usd>=0){amount=usd;currency="USD";}
            else return null;
            return new DeepSeekBalance {Balance=amount,Currency=currency,ObservedAt=DateTimeOffset.UtcNow.ToUnixTimeMillisecondsCompat(),ClientOpen=open};
        }
        catch(InvalidOperationException) { return null; }
        catch(ArgumentException) { return null; }
    }
    private static DeepSeekBalance Fetch(bool open)
    {
        if(SourceReadContext.Stopped)return null;
        try
        {
            string token=PlatformToken(Path.Combine(HomePath(),".credentials.yaml"));
            if(token==null)return null;
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            HttpWebRequest request=(HttpWebRequest)WebRequest.Create(PlatformBalanceUrl);
            request.Method="GET";
            request.Headers["x-dsh-auth-token"]=token;
            request.Accept="application/json";
            request.UserAgent="MouseBattery/1.0";
            request.Timeout=8000;
            request.ReadWriteTimeout=8000;
            request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
            Uri proxy;string configured=Environment.GetEnvironmentVariable("HTTPS_PROXY");
            if(Uri.TryCreate(configured,UriKind.Absolute,out proxy) && (proxy.Scheme=="http" || proxy.Scheme=="https"))request.Proxy=new WebProxy(proxy);
            string json;
            using(SourceReadContext.Watch(request))
            using(WebResponse response=request.GetResponse())
            using(Stream stream=response.GetResponseStream())
            using(StreamReader reader=new StreamReader(stream,Encoding.UTF8))json=reader.ReadToEnd();
            return ParsePlatform(json,open);
        }
        catch(WebException) { return null; }
        catch(IOException) { return null; }
        catch(InvalidOperationException) { return null; }
        catch(NotSupportedException) { return null; }
        catch(Exception) { return null; }
    }
    private static DeepSeekBalance Adopt(DeepSeekBalance value)
    {
        if(SourceReadContext.Stopped)return null;
        lastGoodValue=Copy(value,value.ClientOpen);
        SaveCache(value);
        return value;
    }
    internal static DeepSeekBalance Read(bool open)
    {
        lock(SourceSync)return SourceReadContext.Stopped?null:ReadSource(open);
    }
    private static DeepSeekBalance ReadSource(bool open)
    {
        try
        {
            string path=SourcePath();
            var info=new FileInfo(path);
            long length=info.Length,writeTicks=info.LastWriteTimeUtc.Ticks;
            if(length>16777216)throw new InvalidDataException();
            if(sourceValue!=null&&String.Equals(path,sourcePath,StringComparison.OrdinalIgnoreCase)&&length==sourceLength&&writeTicks==sourceWriteTicks&&!(open&&!sourceValue.Fresh(DateTimeOffset.UtcNow)))
            {
                if(!File.Exists(Cache))SaveCache(sourceValue);
                return Copy(sourceValue,open);
            }
            sourceValue=null;
            DeepSeekBalance value=Parse(File.ReadAllText(path,Encoding.UTF8),open);
            info.Refresh();
            if(SourceReadContext.Stopped)return null;
            if(open && !value.Fresh(DateTimeOffset.UtcNow))
            {
                DeepSeekBalance online=Fetch(open);
                if(online!=null)return Adopt(online);
            }
            if(info.Exists&&info.Length==length&&info.LastWriteTimeUtc.Ticks==writeTicks)
            {sourcePath=path;sourceLength=length;sourceWriteTicks=writeTicks;sourceValue=Copy(value,open);}
            lastGoodValue=Copy(value,open);
            SaveCache(value);
            return value;
        }
        catch
        {
            sourceValue=null;
            if(SourceReadContext.Stopped)return null;
            if(open)
            {
                DeepSeekBalance online=Fetch(open);
                if(online!=null)return Adopt(online);
            }
            DeepSeekBalance cached=lastGoodValue==null?null:Copy(lastGoodValue,open);
            if(cached==null)try { cached=new JavaScriptSerializer().Deserialize<DeepSeekBalance>(File.ReadAllText(Cache,Encoding.UTF8)); } catch { }
            if(cached==null)cached=new DeepSeekBalance();
            cached.ClientOpen=open;cached.Error="unavailable";return cached;
        }
    }
}
internal static class DeepSeekDrawing
{
    internal static void Compact(Graphics g,DeepSeekBalance balance,bool dark)
    {
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        bool available=balance!=null && balance.Available;
        Color tone=available?(balance.Balance.Value>0?(dark?Color.FromArgb(103,185,255):Color.FromArgb(30,117,184)):Color.FromArgb(235,82,95)):(dark?Color.FromArgb(158,169,185):Color.FromArgb(111,124,141));
        VisualStyle.RingWell(g,tone,dark);
        // This is a balance badge, not a percentage gauge: no invented upper limit.
        using(var frame=new Pen(Color.FromArgb(available?230:145,tone),1.7f))g.DrawEllipse(frame,8,8,36,36);
        using(var whale=new System.Drawing.Drawing2D.GraphicsPath())
        using(var ink=new SolidBrush(tone))
        {
            whale.AddBezier(16,19,19,12,28,12,31,18);
            whale.AddBezier(31,18,33,18,34,15,37,15);
            whale.AddBezier(37,15,37,19,35,20,34,21);
            whale.AddBezier(34,21,31,27,21,28,17,23);
            whale.AddBezier(17,23,15,22,15,20,16,19);
            whale.CloseFigure();g.FillPath(ink,whale);
            using(var eye=new SolidBrush(dark?Color.FromArgb(26,39,62):Color.FromArgb(237,243,252)))g.FillEllipse(eye,20,18,1.8f,1.8f);
        }
        string text=balance==null?"--":balance.Amount;
        if(balance!=null && balance.Balance.HasValue && balance.Balance.Value>=10000m)
        {
            decimal value=balance.Balance.Value;
            string symbol=balance.Currency=="CNY"?"¥":balance.Currency=="USD"?"$":"";
            text=symbol+(value/(value>=1000000m?1000000m:1000m)).ToString("0.#",CultureInfo.InvariantCulture)+(value>=1000000m?"M":"K");
        }
        using(var format=new StringFormat(StringFormat.GenericTypographic) {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap})
        using(var ink=new SolidBrush(tone))
        {
            float size=8.5f;
            while(size>6.5f)
            {
                using(var measure=Typography.Latin(size,true))if(g.MeasureString(text,measure,100,format).Width<=32)break;
                size-=.25f;
            }
            using(var number=Typography.Latin(size,true))g.DrawString(text,number,ink,new RectangleF(10,29,32,11),format);
        }
    }
    internal static void Paint(Graphics g,DeepSeekBalance balance,bool dark,string alias=null)
    {
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        bool available=balance!=null && balance.Available;

        Color color=available?(balance.Balance.Value>0?(dark?Color.FromArgb(88,179,241):Color.FromArgb(30,117,184)):Color.FromArgb(235,82,95)):(dark?Color.FromArgb(143,153,170):Color.FromArgb(121,132,148));
        using(Font name=Typography.Latin(11.5f,true))
        using(Font body=Typography.Text(9.5f))
        using(Font amount=Typography.Number(18))
        using(SolidBrush ink=new SolidBrush(color))
        using(SolidBrush muted=new SolidBrush(dark?Color.FromArgb(147,159,177):Color.FromArgb(111,124,141)))
        using(StringFormat status=new StringFormat { Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap })
        {
            if(String.IsNullOrEmpty(alias))g.DrawString("DeepSeek",name,ink,20,174);
            else g.DrawString(alias,body,ink,new RectangleF(20,175,86,18),status);
            g.DrawString(balance==null?"尚未读取余额":balance.Status,body,muted,new RectangleF(110,178,151,17),status);
            Drawing.PaintFitValue(g,balance==null?"--":balance.Amount,amount,ink,new RectangleF(268,166,112,33),StringAlignment.Far,StringAlignment.Center);
        }
    }
}
