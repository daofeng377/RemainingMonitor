using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

internal sealed class UsagePoint
{
    public long Time { get; set; }
    public double? Five { get; set; }
    public double? Week { get; set; }
    public long FiveReset { get; set; }
    public long WeekReset { get; set; }
    public int ExpectedSeconds { get; set; }
    public WeekResetEvent WeekResetEvent { get; set; }
}
internal sealed class UsageHistory
{
    internal readonly List<UsagePoint> Points = new List<UsagePoint>();
    private readonly string path;
    private bool readBlocked,repair,invalidMain,seedBackup,invalidBackup;
    private DateTime mainWrite;
    private long lastSaved;
    private DateTime retryAt;
    internal string StorageError {get;private set;}
    internal string RecoveryNotice {get;private set;}
    internal int Pending {get;private set;}
    internal bool NeedsSave {get{return readBlocked||repair||Pending>0||seedBackup;}}
    internal string SaveTime {get{return lastSaved==0?"暂无":DataStatusText.UnixSeconds(lastSaved).Value.ToLocalTime().ToString("MM-dd HH:mm");}}
    internal string StorageStatus {get{return StorageError.Length>0?StorageError:RecoveryNotice.Length>0?RecoveryNotice:
        lastSaved==0?"暂无额度历史":"上次保存记录 "+SaveTime;}}
    internal UsageHistory():this(!PortablePreview.Active){}
    internal UsageHistory(bool readSaved):this(readSaved?PortablePreview.DataFile("usage-history.json"):null,true){}
    internal UsageHistory(string file,bool writable)
    {
        path=writable?file:null;StorageError=RecoveryNotice="";
        if(file==null)return;
        try{Load(file);if(writable&&NeedsSave)Flush();}
        catch(IOException){ReadFailure();}
        catch(UnauthorizedAccessException){ReadFailure();}
    }
    private void ReadFailure()
    {
        readBlocked=true;StorageError="额度历史读取受阻，稍后重试";
        retryAt=DateTime.UtcNow.AddSeconds(30);
    }
    private static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=8388608};}
    // Only a missing file is absent. Sharing and permission errors must not masquerade as corruption.
    private static List<UsagePoint> Read(string file,out bool present)
    {
        present=true;
        try{
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                if(stream.Length>8388608)return null;
                using(var reader=new StreamReader(stream,new System.Text.UTF8Encoding(false,true)))
                    return ParseRows(reader.ReadToEnd());
            }
        }
        catch(FileNotFoundException){present=false;return null;}
        catch(DirectoryNotFoundException){present=false;return null;}
        catch(System.Text.DecoderFallbackException){return null;}
    }
    internal static List<UsagePoint> ParseRows(string text)
    {
        try{
            var rows=Json().Deserialize<List<UsagePoint>>(text);
            if(rows==null||rows.Count==0||rows.Count>22000)return null;
            long last=0,limit=Now()+60;
            foreach(var p in rows){
                if(p==null||p.Time<=last||p.Time>limit||!Valid(p.Five)||!Valid(p.Week)||
                   (!p.Five.HasValue&&!p.Week.HasValue)||p.FiveReset<0||p.WeekReset<0||
                   p.FiveReset>253402300799L||p.WeekReset>253402300799L)return null;
                last=p.Time;
            }
            return rows;
        }
        catch(ArgumentException){}catch(InvalidOperationException){}catch(FormatException){}
        catch(OverflowException){}catch(InvalidCastException){}
        return null;
    }
    private static long End(List<UsagePoint> rows){return rows==null||rows.Count==0?0:rows[rows.Count-1].Time;}
    private void Load(string file)
    {
        bool exists,hasTemp=false,hasBackup=false,hasWriting=false;
        var main=Read(file,out exists);
        mainWrite=File.GetLastWriteTimeUtc(file);
        var staged=File.Exists(file+".tmp")?Read(file+".tmp",out hasTemp):null;
        var writing=File.Exists(file+".tmp.writing")?Read(file+".tmp.writing",out hasWriting):null;
        if(End(writing)>End(staged))staged=writing;
        List<UsagePoint> backup=null;
        if(main==null)backup=Read(file+".bak",out hasBackup);
        else{
            try{backup=Read(file+".bak",out hasBackup);}
            catch(IOException){hasBackup=true;backup=main;}
            catch(UnauthorizedAccessException){hasBackup=true;backup=main;}
        }
        invalidBackup=hasBackup&&backup==null;
        var best=main??backup;
        bool useTemp=staged!=null&&End(staged)>End(best);
        if(useTemp){
            long savedEnd=End(best);
            var merged=best==null?new List<UsagePoint>():new List<UsagePoint>(best);
            foreach(var row in staged)if(row.Time>savedEnd)merged.Add(row);
            best=merged;
        }
        var pending=new List<UsagePoint>(Points);
        Points.Clear();
        if(best!=null)Points.AddRange(best);
        lastSaved=End(main);
        long diskEnd=End(best);
        foreach(var point in pending)if(point.Time>diskEnd)Points.Add(point);
        Trim();
        for(int i=0;i<Points.Count;i++){
            var p=Points[i];
            if(p.WeekResetEvent==null||!p.WeekResetEvent.Valid(p.Time))
                p.WeekResetEvent=i==0?null:WeekResetEvent.Detect(Points[i-1],p);
        }
        invalidMain=exists&&main==null;
        readBlocked=false;StorageError="";
        Pending=Points.FindAll(p=>p.Time>diskEnd).Count;
        repair=Points.Count>0&&best!=main;
        seedBackup=Points.Count>0&&(invalidBackup||!hasBackup);
        if(useTemp)RecoveryNotice="已找回上次未完成的额度记录";
        else if(main==null&&backup!=null)RecoveryNotice="已从备用文件恢复额度历史";
        else if(invalidMain||main==null&&File.Exists(file+".bak"))RecoveryNotice="额度记录损坏，原文件保留";
        else if((hasTemp||hasWriting)&&staged==null)RecoveryNotice="已忽略不完整的临时记录";
    }
    private static void Stage(string file,string text)
    {
        byte[] data=System.Text.Encoding.UTF8.GetBytes(text);
        using(var stream=new FileStream(file,FileMode.Create,FileAccess.Write,FileShare.None)){
            stream.Write(data,0,data.Length);stream.Flush(true);
        }
    }
    private void SaveFailed()
    {
        StorageError=Pending>0?"额度历史保存失败，"+Pending+" 条待重试":"额度历史保护失败，稍后重试";
        retryAt=DateTime.UtcNow.AddSeconds(30);
    }
    internal bool Flush()
    {
        if(path==null)return true;
        if(!NeedsSave&&StorageError.Length==0)return true;
        try{
            if(readBlocked)Load(path);
            if(NeedsSave&&File.Exists(path)&&File.GetLastWriteTimeUtc(path)!=mainWrite){
                bool present;
                var existing=Read(path,out present);
                if(existing!=null&&End(existing)>lastSaved)throw new IOException("文件已由其他进程更新");
                invalidMain=present&&existing==null;
            }
            if(Points.Count==0||!NeedsSave){StorageError="";return true;}
            string backup=path+".bak";
            if(Pending>0||repair){
                string temp=path+".tmp";
                // Keep the last complete stage until its replacement has reached disk.
                string stage=temp+".writing";
                Stage(stage,Json().Serialize(Points));
                if(File.Exists(temp))File.Replace(stage,temp,null);else File.Move(stage,temp);
                if(File.Exists(path)){
                    string old=invalidMain?path+".invalid-"+Guid.NewGuid().ToString("N"):backup;
                    File.Replace(temp,path,old);
                    if(!invalidMain)invalidBackup=false;
                }else File.Move(temp,path);
                invalidMain=repair=false;Pending=0;lastSaved=End(Points);
                mainWrite=File.GetLastWriteTimeUtc(path);
            }
            seedBackup=invalidBackup||!File.Exists(backup);
            if(seedBackup){
                File.Copy(path,backup+".tmp",true);
                if(invalidBackup&&File.Exists(backup))
                    File.Replace(backup+".tmp",backup,backup+".invalid-"+Guid.NewGuid().ToString("N"));
                else File.Move(backup+".tmp",backup);
                invalidBackup=seedBackup=false;
            }
            StorageError="";retryAt=DateTime.MinValue;
            return true;
        }
        catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidOperationException){}catch(ArgumentException){}
        SaveFailed();return false;
    }
    internal bool Maintain(DateTime now)
    {
        if(!NeedsSave||(now<retryAt&&retryAt-now<=TimeSpan.FromSeconds(30)))return false;
        Flush();return true;
    }
    private static bool Valid(double? v) { return !v.HasValue || (!double.IsNaN(v.Value) && !double.IsInfinity(v.Value) && v.Value >= 0 && v.Value <= 100); }
    private void Trim()
    {
        long now = Now(), cutoff = now - 7 * 86400;
        Points.RemoveAll(delegate(UsagePoint p) { return p.Time < cutoff || p.Time > now + 60; });
        if (Points.Count > 22000) Points.RemoveRange(0, Points.Count - 22000);
    }
    internal static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds; }
    internal void Record(UsageSnapshot snapshot,int expectedSeconds=30)
    {
        if(snapshot==null||snapshot.QueriedAt<=0||snapshot.QueriedAt>Now()+60||
            snapshot.FiveHour==null&&snapshot.Weekly==null||
            snapshot.FiveHour!=null&&(!Valid(snapshot.FiveHour.RemainingPercent)||snapshot.FiveHour.ResetsAt<0||snapshot.FiveHour.ResetsAt>253402300799L)||
            snapshot.Weekly!=null&&(!Valid(snapshot.Weekly.RemainingPercent)||snapshot.Weekly.ResetsAt<0||snapshot.Weekly.ResetsAt>253402300799L))return;
        if (Points.Count > 0 && snapshot.QueriedAt <= Points[Points.Count-1].Time) return;
        Points.Add(new UsagePoint { Time=snapshot.QueriedAt, ExpectedSeconds=Math.Max(15,Math.Min(300,expectedSeconds)),
            Five=snapshot.FiveHour == null ? (double?)null : snapshot.FiveHour.RemainingPercent,
            Week=snapshot.Weekly == null ? (double?)null : snapshot.Weekly.RemainingPercent,
            FiveReset=snapshot.FiveHour == null ? 0 : (snapshot.FiveHour.ResetsAt ?? 0),
            WeekReset=snapshot.Weekly == null ? 0 : (snapshot.Weekly.ResetsAt ?? 0) });
        if(Points.Count>1)Points[Points.Count-1].WeekResetEvent=WeekResetEvent.Detect(Points[Points.Count-2],Points[Points.Count-1]);
        Trim();
        if(path==null)return;
        Pending=Math.Min(Points.Count,Pending+1);
        if(StorageError.Length>0&&!readBlocked)StorageError="额度历史保存失败，"+Pending+" 条待重试";
        if(StorageError.Length==0||DateTime.UtcNow>=retryAt)Flush();
    }
    internal static double? Delta(UsagePoint a, UsagePoint b, bool weekly)
    {
        double? av=weekly ? a.Week : a.Five, bv=weekly ? b.Week : b.Five;
        long ar=weekly ? a.WeekReset : a.FiveReset, br=weekly ? b.WeekReset : b.FiveReset;
        if (!av.HasValue || !bv.HasValue || b.Time <= a.Time || b.Time-a.Time > Math.Max(300,Math.Min(360,a.ExpectedSeconds+60))
            || bv.Value > av.Value || av.Value>100 || bv.Value<0) return null;
        if(Math.Abs(ar-br)>5){
            // A full, unused window can advertise "now + duration" until the first request
            // fixes its start. Only join a drop if this start is inside the observed pair.
            long duration=weekly?604800L:18000L;
            long start=br-duration;
            if(av.Value!=100||bv.Value>=100||br<=ar||ar<=b.Time||
                Math.Abs(ar-duration-a.Time)>5||start<a.Time||start>b.Time)return null;
        }
        return av.Value-bv.Value;
    }
    internal double? Sum(bool weekly,long start,long end)
    {
        double sum=0; bool any=false;
        for(int i=1;i<Points.Count;i++)
            if(Points[i-1].Time >= start && Points[i].Time <= end)
            { double? d=Delta(Points[i-1],Points[i],weekly); if(d.HasValue){sum+=d.Value;any=true;} }
        return any ? (double?)sum : null;
    }
    internal double? HourRate(bool weekly,long now)
    {
        double sum=0;long seconds=0;
        for(int i=1;i<Points.Count;i++)
            if(Points[i-1].Time >= now-3600 && Points[i].Time <= now)
            { double? d=Delta(Points[i-1],Points[i],weekly); if(d.HasValue){sum+=d.Value;seconds+=Points[i].Time-Points[i-1].Time;} }
        return seconds>=300 ? (double?)(sum*3600/seconds) : null;
    }
}
// A forecast only uses activity observed on this machine. Never save it as a reading.
internal sealed class QuotaForecast
{
    internal string Text;
    internal bool Risk, Estimated;
    private long threshold = long.MaxValue;
    internal long Threshold { get { return threshold; } }
    internal bool WeeklyRisk { get; private set; }
    private double margin = double.MaxValue;

    internal static QuotaForecast Create(UsageHistory history, UsageSnapshot usage, bool five, bool week, long now)
    {
        var best = new QuotaForecast();
        if (usage == null || usage.Unavailable || usage.QueriedAt > now + 60 || usage.QueriedAt < now - 360) return best;
        if (five) best.Compare(history, usage.FiveHour, false, now);
        if (week) best.Compare(history, usage.Weekly, true, now);
        if (best.Text == null) best.Text = (five ? "5 小时" : "7 天") + " · 样本不足";
        return best;
    }

    private void Compare(UsageHistory history, UsageWindow window, bool weekly, long now)
    {
        if (window == null || !window.ResetsAt.HasValue) return;
        long reset = window.ResetsAt.Value;
        double left = window.RemainingPercent;
        if (reset <= now || reset > now + (weekly ? 604800 : 18000) + 60 ||
            double.IsNaN(left) || left < 0 || left > 100) return;
        string prefix = weekly ? "7 天 · " : "5 小时 · ";
        if (left <= 5)
        {
            if (threshold > now || (threshold == now && left < margin))
                { WeeklyRisk=weekly;Set(prefix + "已到 5% 提醒线", now, left); }
            return;
        }

        // Count short working stretches around actual drops. A long quiet spell,
        // a reset or a break in sampling ends the stretch.
        double recentDrop = 0, pastDrop = 0;
        long recentSeconds = 0, pastSeconds = 0, lastDrop = 0, previousStart = 0;
        int recentChanges = 0;
        var days = new Dictionary<long,long>();
        for (int i = history.Points.Count - 1; i > 0; i--)
        {
            var a = history.Points[i-1];
            var b = history.Points[i];
            if (b.Time > now) continue;
            if (a.Time < now - 7 * 86400) break;
            double? drop = UsageHistory.Delta(a,b,weekly);
            if (!drop.HasValue || (weekly ? a.WeekReset : a.FiveReset) <= b.Time)
            {
                previousStart = 0;
                continue;
            }
            if (drop.Value > 0) previousStart = b.Time;
            if (previousStart == 0 || previousStart - a.Time > 600) continue;
            long elapsed = b.Time - a.Time;
            long day = WeeklyView.DayStart(a.Time);
            long duration;
            days.TryGetValue(day,out duration);
            days[day] = duration + elapsed;
            if (a.Time >= now - 3600 && Math.Abs((weekly ? b.WeekReset : b.FiveReset) - reset) <= 5)
            {
                recentSeconds += elapsed;
                recentDrop += drop.Value;
                if (drop.Value > 0)
                {
                    recentChanges++;
                    if (lastDrop == 0) lastDrop = b.Time;
                }
            }
            else
            {
                pastDrop += drop.Value;
                pastSeconds += elapsed;
            }
        }
        if (recentSeconds < 600 || recentChanges < 2 || lastDrop < now - 600) return;
        double rate = recentDrop / recentSeconds;
        if (pastSeconds >= 3600) rate = rate * .8 + pastDrop / pastSeconds * .2;
        double secondsToLimit = (left - 5) / rate;
        double available = reset - now;
        double until = secondsToLimit;
        if (weekly && available > 3600 && secondsToLimit > 3600)
        {
            // Model the first hour at the current pace, then use prior working
            // time per calendar day, including days without usage.
            long today = WeeklyView.DayStart(now);
            long work = 0, earliest = today;
            foreach (var pair in days)
            {
                if (pair.Key >= today) continue;
                earliest = Math.Min(earliest, pair.Key);
                work += pair.Value;
            }
            if (today - earliest < 2 * 86400 || work < 1800) return;
            double duty = (double)work / (today - earliest);
            available = 3600 + (available - 3600) * duty;
            until = 3600 + (secondsToLimit - 3600) / duty;
        }
        double remaining = left - rate * available;
        if (until < reset - now)
        {
            long at = now + (long)Math.Ceiling(until);
            if (at >= threshold) return;
            var date = DockDrawing.BeijingTime(at);
            string time = date.ToString(date.Date == DockDrawing.BeijingTime(now).Date ? "HH:mm" : "M/d HH:mm", CultureInfo.InvariantCulture);
            WeeklyRisk=weekly;
            Set(prefix + "预计 " + time + " 降至 5%", at, remaining);
        }
        else if (!Risk && remaining < margin)
            Set(prefix + "重置时预计剩 " + remaining.ToString("0",CultureInfo.InvariantCulture) + "%", long.MaxValue, remaining);
    }

    private void Set(string text, long at, double remaining)
    {
        Text = text;
        Estimated = true;
        threshold = at;
        margin = remaining;
        Risk = at != long.MaxValue;
    }
}

// Charge a measured change once, to its observation time. Only coverage time
// can be split across column boundaries, never the amount of a change.
internal sealed class QuotaColumns
{
    internal readonly double?[] Values;
    internal readonly long[] Seconds;
    internal readonly long Start, End;
    internal long Covered;
    internal double Maximum = 1;
    internal readonly List<ObservationInterval> Gaps = new List<ObservationInterval>();

    internal QuotaColumns(UsageHistory history,long start,long end,int width,int count)
    {
        Start = start;
        End = end;
        if (width <= 0 || count <= 0 || end < start || end-start > (long)width*count)
            throw new ArgumentOutOfRangeException("end");
        Values = new double?[count];
        Seconds = new long[count];
        long cursor = start;
        int first = history.Points.Count - 1;
        while (first > 0 && history.Points[first-1].Time > start) first--;
        for (int i = Math.Max(1,first); i < history.Points.Count; i++)
        {
            var a = history.Points[i-1];
            var b = history.Points[i];
            if (a.Time < start || b.Time > end || b.Time <= cursor) continue;
            var drop = UsageHistory.Delta(a,b,false);
            if (!drop.HasValue) continue;
            if (a.Time > cursor) Gaps.Add(new ObservationInterval(cursor,a.Time));
            cursor = a.Time;
            while (cursor < b.Time)
            {
                int cell = (int)((cursor-start)/width);
                long stop = Math.Min(b.Time,start+(cell+1)*width);
                Seconds[cell] += stop-cursor;
                Covered += stop-cursor;
                cursor = stop;
            }
            int index = (int)((b.Time-1-start)/width);
            Values[index] = (Values[index] ?? 0) + drop.Value;
            Maximum = Math.Max(Maximum,Values[index].Value);
        }
        if (cursor < end) Gaps.Add(new ObservationInterval(cursor,end));
    }

    internal string Duration
    {
        get
        {
            if (Covered == 0) return "未记录";
            return "已记录 " + (Covered < 60 ? "<1" : (Covered/60).ToString()) + " 分";
        }
    }

    internal string MissingRange()
    {
        ObservationInterval longest = new ObservationInterval();
        int significant = 0;
        foreach (var gap in Gaps)
        {
            if (gap.End-gap.Start < 60) continue;
            significant++;
            if (gap.End-gap.Start > longest.End-longest.Start) longest = gap;
        }
        if (significant == 0) return Covered == End-Start ? "记录完整" : "未覆盖 " + ObservationCoverage.Duration(End-Start-Covered);
        return DockDrawing.BeijingTime(longest.Start).ToString("HH:mm") + "–" +
            DockDrawing.BeijingTime(longest.End).ToString("HH:mm") + (significant>1 ? " 等 "+significant+" 段缺少记录" : " 缺少记录");
    }
}

internal static class DockDrawing
{
    internal static Rectangle Place(Rectangle area, bool right, int y, Size size)
    {
        return new Rectangle(right ? area.Right-size.Width : area.Left,
            Math.Max(area.Top,Math.Min(y,area.Bottom-size.Height)),size.Width,size.Height);
    }
    internal static string NearestEdge(Rectangle area,Rectangle bounds)
    {
        int left=Math.Abs(bounds.Left-area.Left),right=Math.Abs(area.Right-bounds.Right),top=Math.Abs(bounds.Top-area.Top);
        if(top<=left && top<=right)return "Top";
        return left<=right ? "Left" : "Right";
    }
    internal static string SnapEdge(Rectangle area,Rectangle bounds,int threshold)
    {
        DockCorner corner;
        return SnapEdge(area,bounds,threshold,out corner);
    }
    internal static string SnapEdge(Rectangle area,Rectangle bounds,int threshold,out DockCorner corner)
    {
        int left=Math.Max(0,bounds.Left-area.Left),right=Math.Max(0,area.Right-bounds.Right);
        int top=Math.Max(0,bounds.Top-area.Top),bottom=Math.Max(0,area.Bottom-bounds.Bottom);
        corner = DockCorner.None;
        if (Math.Min(left,right) <= threshold && Math.Min(top,bottom) <= threshold)
            corner = top <= bottom ? (left <= right ? DockCorner.TopLeft : DockCorner.TopRight) :
                (left <= right ? DockCorner.BottomLeft : DockCorner.BottomRight);
        int nearest=Math.Min(Math.Min(left,right),Math.Min(top,bottom));
        if(nearest>threshold)return "Free";
        if(top==nearest)return "Top";
        if(bottom==nearest)return "Bottom";
        return left<=right ? "Left" : "Right";
    }
    internal static Rectangle Place(Rectangle area,string side,Point anchor,Size size,DockCorner corner=DockCorner.None)
    {
        int x = side == "Top" || side == "Bottom" || side == "Free" ? anchor.X-size.Width/2 :
            side == "Right" ? area.Right-size.Width : area.Left;
        int y = side == "Top" ? area.Top : side == "Bottom" ? area.Bottom-size.Height : anchor.Y;
        if (corner == DockCorner.TopLeft || corner == DockCorner.BottomLeft) x = area.Left;
        else if (corner == DockCorner.TopRight || corner == DockCorner.BottomRight) x = area.Right-size.Width;

        if (corner == DockCorner.TopLeft || corner == DockCorner.TopRight) y = area.Top;
        else if (corner == DockCorner.BottomLeft || corner == DockCorner.BottomRight) y = area.Bottom-size.Height;
        return new Rectangle(Math.Max(area.Left,Math.Min(x,area.Right-size.Width)),
            Math.Max(area.Top,Math.Min(y,area.Bottom-size.Height)),size.Width,size.Height);
    }
    internal static void DragOutline(Graphics g,Size size,CompactStripLayout layout=default(CompactStripLayout))
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(GraphicsPath path=!layout.Footprint.IsEmpty ? layout.Outline(1.5f) :
            Drawing.Rounded(new RectangleF(1.5f,1.5f,size.Width-3,size.Height-3),Math.Min(22,Math.Min(size.Width,size.Height)/2-2)))
        using(Pen pen=new Pen(Color.FromArgb(255,72,190,240),2.5f)) g.DrawPath(pen,path);
    }
    internal static Bitmap SnapGuide(Bitmap strip, CompactStripLayout layout, float scale)
    {
        var preview = new Bitmap(strip.Width, strip.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using (var g = Graphics.FromImage(preview))
            using (var tint = new ImageAttributes())
            {
                tint.SetColorMatrix(new ColorMatrix { Matrix33 = .32f });
                g.DrawImage(strip, new Rectangle(Point.Empty, preview.Size), 0, 0, strip.Width, strip.Height, GraphicsUnit.Pixel, tint);
                g.ScaleTransform(scale, scale);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var shape = layout.Outline(1.5f))
                using (var edge = new Pen(Color.FromArgb(235, 228, 241, 255), 1.4f) { DashStyle = DashStyle.Dash })
                    g.DrawPath(edge, shape);
            }
            return preview;
        }
        catch { preview.Dispose(); throw; }
    }
    private static Color Alpha(Color c,double opacity) { return Color.FromArgb((int)(Math.Max(0,Math.Min(1,opacity))*255),c); }
    // Fit only horizontally, keeping the active label's larger height and a clear gap between columns.
    internal static void ChartLabel(Graphics g,string text,Font font,Brush ink,RectangleF bounds)
    {
        using(var format=new StringFormat(StringFormat.GenericTypographic) { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.NoClip })
        {
            float width=g.MeasureString(text,font,PointF.Empty,format).Width;
            float fit=width>0?Math.Min(1,(bounds.Width-4)/width):1;
            GraphicsState state=g.Save();
            g.TranslateTransform(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
            g.ScaleTransform(fit,1);
            g.DrawString(text,font,ink,new PointF(0,0),format);
            g.Restore(state);
        }
    }
    private static readonly DisplayItem[] DefaultStrip={DisplayItem.Battery,DisplayItem.CodexQuota,DisplayItem.DeepSeek};
    internal static Bitmap Compact(Size size,float scale,bool dark,int? battery,bool offline,UsageSnapshot usage,double mouseOpacity,double fiveOpacity,double weekOpacity,DeepSeekBalance balance=null,DisplayItems display=null,LeagueSnapshot sports=null,IDictionary<string,PeripheralReading> peripherals=null,CompactStripLayout? stripLayout=null,DisplayItem[] stripOrder=null,int emptySlot=-1,
        SportsStripStatus sportsStatus=default(SportsStripStatus),bool hideSportsBadge=false,DisplayItem? featured=null)
    {
        Bitmap result=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
        using(Graphics g=Graphics.FromImage(result))
        {
            g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
            double?[] values={battery.HasValue?(double?)battery.Value:null,usage==null||usage.FiveHour==null?(double?)null:usage.FiveHour.RemainingPercent,usage==null||usage.Weekly==null?(double?)null:usage.Weekly.RemainingPercent};
            double[] opacity={Math.Max(.80,mouseOpacity),Math.Max(.80,fiveOpacity),Math.Max(.80,weekOpacity)};
            var strip=stripOrder??(display==null?DefaultStrip:display.CompactItems);
            if(!featured.HasValue&&display!=null)featured=display.LowestPeripheral(battery,offline,peripherals,null);
            int count=strip.Length;
            var layout = stripLayout ?? new CompactStripLayout(count,size.Width>size.Height,DockCorner.None);
            if (layout.Bent || !layout.Tail.IsEmpty) VisualStyle.CompactBase(g,layout,dark);
            else VisualStyle.CompactBase(g,new RectangleF(1,1,size.Width/scale-2,size.Height/scale-2),dark);
            for(int slot=0;slot<count;slot++)
            {
                if (slot==emptySlot) continue;
                GraphicsState state=g.Save();
                var bounds = layout.Slot(slot);
                g.TranslateTransform(bounds.X,bounds.Y);
                var item=strip[slot];
                if(featured.HasValue&&DisplayItems.PeripheralRow(item))item=featured.Value;
                if(item==DisplayItem.DeepSeek){DeepSeekDrawing.Compact(g,balance,dark);g.Restore(state);continue;}
                if(item==DisplayItem.Nba){CompactSchedule(g,sports,dark,sportsStatus,hideSportsBadge);g.Restore(state);continue;}
                if (item == DisplayItem.CodexQuota)
                {
                    CompactCodexQuota(g, usage, dark, opacity[1], opacity[2]);
                    g.Restore(state);
                    continue;
                }
                if (DisplayItems.IsDevice(item))
                {
                    PeripheralReading reading = null;
                    if (peripherals != null) peripherals.TryGetValue(display.DeviceKey(item), out reading);
                    var glyph=reading!=null&&reading.Headset?PeripheralGlyph.Headphones:display.DeviceGlyph(item);
                    if(glyph==PeripheralGlyph.Unknown)CompactPeripheral(g,display.Label(item),reading,dark);
                    else PeripheralRing(g,glyph,reading,dark);
                    g.Restore(state);
                    continue;
                }
                int i=item==DisplayItem.Battery?0:item==DisplayItem.FiveHour?1:2;
                float y=8; bool unavailable=(i==0&&offline)||(i>0&&(usage==null||usage.Unavailable));
                Color c=Drawing.Accent(values[i].HasValue?(int?)Math.Round(values[i].Value):null,unavailable);
                if(unavailable)c=dark?Color.FromArgb(202,202,202):Color.FromArgb(96,96,96);
                c=Alpha(c,Drawing.ColorOpacity(opacity[i]));
                Color role=unavailable?Color.FromArgb(142,153,171):i==0?Color.FromArgb(58,191,174):i==1?Color.FromArgb(108,153,240):Color.FromArgb(167,134,235);
                VisualStyle.RingWell(g,role,dark);
                using(Pen track=new Pen(Alpha(role,unavailable?.40:.45),2.5f))
                    g.DrawEllipse(track,8,y,36,36);
                using(Pen arc=new Pen(c,2.5f))
                {
                    arc.StartCap=arc.EndCap=LineCap.Round;
                    if(values[i].HasValue && !unavailable && values[i].Value>0)g.DrawArc(arc,8,y,36,36,-90,(float)(360*Math.Min(100,values[i].Value)/100));
                    if(i==0)Drawing.MouseGlyph(g,c,20,y+10,.46f);
                    else if(i==1){g.DrawEllipse(arc,19,y+11,14,14);g.DrawLine(arc,26,y+14,26,y+18);g.DrawLine(arc,26,y+18,30,y+20);}
                    else{g.DrawRectangle(arc,19,y+12,14,13);g.DrawLine(arc,19,y+16,33,y+16);g.DrawLine(arc,23,y+10,23,y+14);g.DrawLine(arc,29,y+10,29,y+14);}
                }
                if (PortablePreview.Active && PortablePreview.IsSample(item))
                    using (var font=Typography.Text(8))
                    using (var ink=new SolidBrush(dark?Color.WhiteSmoke:Color.FromArgb(28,43,63)))
                        ChartLabel(g,"示例",font,ink,new RectangleF(11,32,30,12));
                g.Restore(state);
            }
        }
        return result;
    }
    private static readonly Lazy<Bitmap> WhiteBlossom = new Lazy<Bitmap>(() => LoadBlossom("White"));
    private static readonly Lazy<Bitmap> BlackBlossom = new Lazy<Bitmap>(() => LoadBlossom("Black"));

    private static Bitmap LoadBlossom(string variant)
    {
        using (var stream = typeof(DockDrawing).Assembly.GetManifestResourceStream("RemainingMonitor.OpenAI.OAI_OpenAI-Blossom_" + variant + ".png"))
        {
            if (stream == null) return null;
            using (var source = Image.FromStream(stream))
            {
                var image = new Bitmap(144, 144, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(image))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(source, new Rectangle(0, 0, image.Width, image.Height));
                }
                return image;
            }
        }
    }

    internal static bool Blossom(Graphics g,bool dark,RectangleF box)
    {
        var logo=PortablePreview.Active?null:(dark?WhiteBlossom.Value:BlackBlossom.Value);
        if(logo==null)return false;
        var state=g.Save();
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.DrawImage(logo,box);
        g.Restore(state);
        return true;
    }

    private static void CompactCodexQuota(Graphics g, UsageSnapshot usage, bool dark, double fiveOpacity, double weekOpacity)
    {
        bool recent = usage == null || usage.Unavailable;
        VisualStyle.RingWell(g, Color.FromArgb(142, 153, 171), dark);
        if(PortableQuota.Live||PortablePreview.Active&&usage==null){
            if(usage==null)using(var pending=new Pen(Alpha(VisualStyle.SecondaryText(dark),.4),2.6f)){
                g.DrawEllipse(pending,5,5,42,42);g.DrawEllipse(pending,10,10,32,32);
            }
            if(usage!=null)foreach(var w in new[]{usage.FiveHour,usage.Weekly}){
                if(w==null)continue;
                int r=w==usage.FiveHour?21:16;
                var tone=Drawing.Accent((int)Math.Round(w.RemainingPercent),recent);
                using(var track=new Pen(Alpha(tone,.26),2.6f))g.DrawEllipse(track,26-r,26-r,2*r,2*r);
                if(w.RemainingPercent>0)using(var arc=new Pen(Alpha(tone,recent?.62:1),2.6f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                    g.DrawArc(arc,26-r,26-r,2*r,2*r,-90,(float)(3.6*w.RemainingPercent));
            }
            using(var f=Typography.Text(10))using(var b=new SolidBrush(VisualStyle.Text(dark)))
                ChartLabel(g,"AI",f,b,new RectangleF(8,18,36,16));
            return;
        }
        CompactQuotaHalf(g, usage == null ? null : usage.FiveHour, false, recent, fiveOpacity);
        CompactQuotaHalf(g, usage == null ? null : usage.Weekly, true, recent, weekOpacity);

        if(!Blossom(g,dark,new RectangleF(7,7,38,38)))
            using (var font = Typography.Text(8))
            using (var ink = new SolidBrush(VisualStyle.SecondaryText(dark)))
                ChartLabel(g, PortablePreview.Active ? "示例" : "Codex", font, ink, new RectangleF(8, 18, 36, 16));
    }

    private static void CompactQuotaHalf(Graphics g, UsageWindow window, bool weekly, bool recent, double opacity)
    {
        bool unavailable = recent || window == null;
        int? remaining = window == null ? (int?)null : (int)Math.Round(window.RemainingPercent, MidpointRounding.AwayFromZero);
        var tone = Drawing.Accent(remaining, unavailable);
        var ring = new RectangleF(6, 6, 40, 40);
        float start = weekly ? 170 : 190;
        float sweep = weekly ? -160 : 160;

        // A red track at zero distinguishes a known empty balance from missing data.
        Color trackTone = !unavailable && window.RemainingPercent == 0 ? tone : Drawing.Accent(null, true);
        using (var track = new Pen(Alpha(trackTone, .38), 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(track, ring, start, sweep);
        if (window != null && window.RemainingPercent > 0)
            using (var progress = new Pen(Alpha(tone, unavailable ? .62 : Drawing.ColorOpacity(opacity)), 2.5f)
                { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(progress, ring, start, sweep * (float)Math.Min(100, window.RemainingPercent) / 100);
    }
    private static void PeripheralRing(Graphics g,PeripheralGlyph glyph,PeripheralReading reading,bool dark)
    {
        bool live=reading!=null&&reading.Live&&reading.Battery.HasValue;
        Color ink=live?Drawing.Accent(reading.Battery,false):VisualStyle.SecondaryText(dark);
        Color role=live?Color.FromArgb(58,191,174):Color.FromArgb(142,153,171);
        VisualStyle.RingWell(g,role,dark);
        using(var track=new Pen(Alpha(role,live?.45:.40),2.5f))g.DrawEllipse(track,8,8,36,36);
        if(live&&reading.Battery>0)
            using(var pen=new Pen(ink,2.5f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                g.DrawArc(pen,8,8,36,36,-90,3.6f*reading.Battery.Value);
        float h=glyph==PeripheralGlyph.Keyboard?12:glyph==PeripheralGlyph.Gamepad?14:glyph==PeripheralGlyph.Mouse?18:16;
        PeripheralGlyphs.Paint(g,glyph,ink,26-PeripheralGlyphs.Width(glyph,h)/2,26-h/2,h);
    }
    private static void CompactPeripheral(Graphics g,string name,PeripheralReading reading,bool dark)
    {
        bool live=reading!=null&&reading.Live;
        bool known=reading!=null&&reading.Battery.HasValue;
        Color ink=live?Drawing.Accent(reading.Battery,false):VisualStyle.SecondaryText(dark);
        VisualStyle.RingWell(g,ink,dark);
        using(var outline=new Pen(Alpha(ink,.52),2.5f))g.DrawEllipse(outline,8,8,36,36);
        using(var small=Typography.Text(7))
        using(var muted=new SolidBrush(VisualStyle.SecondaryText(dark)))
        using(var format=new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center,
            Trimming=StringTrimming.EllipsisCharacter, FormatFlags=StringFormatFlags.NoWrap })
            g.DrawString(name,small,muted,new RectangleF(10,12,32,12),format);
        using(var font=Typography.Text(10))
        using(var brush=new SolidBrush(ink))
            ChartLabel(g,known?reading.Battery.Value+"%":"—",font,brush,new RectangleF(9,23,34,16));
    }
    private static void SportsBadge(Graphics g,SportsStripStatus status,Color tint,bool dark)
    {
        if (!status.Interrupted && status.LiveCount<2) return;
        var background=dark?Color.FromArgb(38,54,75):Color.FromArgb(235,244,251);
        using(var rim=new SolidBrush(background)) g.FillEllipse(rim,29,3,20,20);
        if (status.Interrupted)
        {
            using(var pen=new Pen(dark?Color.FromArgb(203,217,236):Color.FromArgb(68,86,105),1.4f)
                {StartCap=LineCap.Round,EndCap=LineCap.Round})
            {
                g.DrawArc(pen,31.8f,9,14.4f,14.4f,225,90);
                g.DrawArc(pen,35,12.2f,8,8,225,90);
                g.DrawLine(pen,39,16,39,16.5f);
                pen.Color=background;pen.Width=3.6f;g.DrawLine(pen,34,8,44,18);
                pen.Color=dark?Color.White:Color.FromArgb(61,78,100);pen.Width=1.55f;
                g.DrawLine(pen,34,8,44,18);
            }
        }
        else
        {
            using(var fill=new SolidBrush(tint))g.FillEllipse(fill,30.5f,4.5f,17,17);
            using(var ink=new SolidBrush(dark?Color.FromArgb(10,55,45):Color.White))
            using(var font=Typography.Number(12))
            using(var format=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                g.DrawString(status.LiveCount.ToString(),font,ink,new PointF(39,12.5f),format);
        }
    }

    private static void CompactSchedule(Graphics g,LeagueSnapshot sports,bool dark,SportsStripStatus status,bool hideBadge)
    {
        if(SportsLeague.Dual)
        {
            bool live=status.LiveCount>0;
            Color tint=live?(dark?Color.FromArgb(82,225,180):Color.FromArgb(0,132,96)):
                (dark?Color.FromArgb(163,179,198):Color.FromArgb(90,109,129));
            VisualStyle.RingWell(g,tint,dark);
            using(var outline=new Pen(Alpha(tint,live?1:.62),2.4f))g.DrawEllipse(outline,8,8,36,36);
            using(var mark=new Pen(tint,1.8f))
            {
                mark.StartCap=mark.EndCap=LineCap.Round;
                g.DrawLine(mark,20,17,32,17);
                g.DrawLine(mark,20,17,20,23);
                g.DrawLine(mark,32,17,32,23);
                g.DrawArc(mark,20,17,12,12,0,180);
                g.DrawLine(mark,16,19.5f,20,19.5f);
                g.DrawLine(mark,32,19.5f,36,19.5f);
                g.DrawArc(mark,16,14,11,11,94,86);
                g.DrawArc(mark,25,14,11,11,0,86);
                g.DrawLine(mark,26,29,26,34);
                g.DrawLine(mark,21.5f,34,30.5f,34);
            }
            if (!hideBadge) SportsBadge(g,status,tint,dark);
            return;
        }
        var game=DisplayValue.Game(sports);
        string league = (sports == null ? SportsLeague.Active : sports.League).Name;
        Color color=game.Quiet?VisualStyle.SecondaryText(dark):dark?Color.FromArgb(249,171,103):Color.FromArgb(130,64,25);
        VisualStyle.RingWell(g,color,dark);
        using(var outline=new Pen(Alpha(color,.55),2.3f))g.DrawEllipse(outline,8,8,36,36);
        using(var font=Typography.Text(9.5f))
        using(var ink=new SolidBrush(color))
        {
            if(game.Value.IndexOf(':')>=0)
            {
                if(game.Value.IndexOf('/')<0)ChartLabel(g,game.Value,font,ink,new RectangleF(10,17,32,18));
                else
                {
                    ChartLabel(g,league,font,ink,new RectangleF(10,13,32,13));
                    ChartLabel(g,game.Value.Substring(game.Value.Length-5),font,ink,new RectangleF(10,25,32,13));
                }
            }
            else ChartLabel(g,league,font,ink,new RectangleF(10,17,32,18));
        }
    }
    internal static long HistoryBarStart(long now,int index)
    {
        if(index<0 || index>=48)throw new ArgumentOutOfRangeException("index");
        return now/1800*1800-(47-index)*1800;
    }
    internal static DateTimeOffset BeijingTime(long at)
    { return new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero).AddSeconds(at).ToOffset(TimeSpan.FromHours(8)); }
    internal static string HistoryBarLabel(long now,int index)
    { return BeijingTime(HistoryBarStart(now,index)).ToString("HH:mm",CultureInfo.InvariantCulture); }
    internal static int HistoryPageFirst(int page)
    { return 36-12*Math.Max(0,Math.Min(3,page)); }
    internal static int HistoryBarAt(PointF point,int page=0)
    {
        int column=WidgetLayout.HourlyColumn(point);
        return column<0?-1:HistoryPageFirst(page)+column;
    }
    internal static int HistoryNavigationAt(PointF point)
    {
        if(WidgetLayout.Navigation(true).Contains(point))return 1;
        if(WidgetLayout.Navigation(false).Contains(point))return -1;
        return 0;
    }
    internal static string HistoryPageRange(long now,int page)
    {
        int first=HistoryPageFirst(page);
        DateTimeOffset from=BeijingTime(HistoryBarStart(now,first)),to=BeijingTime(HistoryBarStart(now,first+11)+1800);
        return from.ToString("M/d HH:mm",CultureInfo.InvariantCulture)+"–"+
            to.ToString(from.Date==to.Date?"HH:mm":"M/d HH:mm",CultureInfo.InvariantCulture)+
            " · "+(Math.Max(0,Math.Min(3,page))+1)+"/4";
    }
    internal static string HistoryBarDetail(UsageHistory history,bool weekly,long now,int index,TokenSnapshot tokens=null,QuotaColumns chart=null)
    {
        long start=HistoryBarStart(now,index),end=start+1800;
        DateTimeOffset from=BeijingTime(start),to=BeijingTime(end);
        string range=from.ToString("M/d HH:mm",CultureInfo.InvariantCulture)+"–"+
            to.ToString(from.Date==to.Date?"HH:mm":"M/d HH:mm",CultureInfo.InvariantCulture);
        double? value=chart==null?history.Sum(weekly,start,Math.Min(now,end)):chart.Values[index];
        if(chart!=null)range+=" · 已记录 "+ObservationCoverage.Duration(chart.Seconds[index]);
        return range+" · "+(now<end?"记录中 · ":"")+
            (value.HasValue?value.Value.ToString("0.#",CultureInfo.InvariantCulture)+"%":"--%")+
            (tokens==null?"":" · "+TokenSnapshot.Exact(tokens.Sum(start,Math.Min(now+1,end)))+" Token");
    }
    private static void SourceSwitch(Graphics g,bool dark,bool deepSeek,bool unavailable,Color accent,Color subtle,Color fg)
    {
        for(int i=0;i<2;i++)
        {
            bool chosen=(i==1)==deepSeek;
            var r=WidgetLayout.HistoryLocal(WidgetLayout.Source(i==1));
            if(chosen)using(var pen=new Pen(accent,1.5f))g.DrawLine(pen,r.Left+5,r.Bottom-1,r.Right-5,r.Bottom-1);
            using(var font=Typography.Latin(11,chosen))
            using(var ink=new SolidBrush(chosen?accent:subtle))
                ChartLabel(g,i==0?"Codex":"DeepSeek",font,ink,r);
        }
    }
    private static string SummaryAmount(UsageHistory history,DeepSeekHistory balance,bool deepSeek,bool weekly,long start,long now)
    {
        if(deepSeek)
        {
            if(balance==null)return "--";
            string currency=balance.ActiveCurrency(now);
            return DeepSeekChart.Money(balance.Sum(start,now,currency),currency);
        }
        double? spent=history.Sum(weekly,start,now);
        return spent.HasValue?spent.Value.ToString("0.#",CultureInfo.InvariantCulture)+"%":"--";
    }

    private static void FoldArrow(Graphics g,float x,float y,bool down,Color color)
    {
        float d=down?2:-2;
        using(var p=new Pen(color,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
            g.DrawLines(p,new[]{new PointF(x-4,y-d),new PointF(x,y+d),new PointF(x+4,y-d)});
    }

    private static void HistorySummary(Graphics g,bool dark,UsageHistory history,bool weekly,double opacity,bool unavailable,
        DeepSeekHistory balance,bool deepSeek)
    {
        var r=WidgetLayout.HistorySummary;
        VisualStyle.Panel(g,r,14,dark,opacity,true,true);
        Color fg=VisualStyle.Text(dark),soft=VisualStyle.SecondaryText(dark);
        Color first=unavailable?soft:dark?Color.FromArgb(101,222,198):Color.FromArgb(15,112,94);
        Color last=unavailable?soft:dark?Color.FromArgb(183,167,250):Color.FromArgb(103,73,161);
        long now=UsageHistory.Now();
        using(var body=Typography.Text(11))
        using(var heading=Typography.Heading(12))
        using(var number=Typography.Number(16))
        using(var source=Typography.Number(11))
        using(var ink=new SolidBrush(fg))
        using(var divider=new Pen(VisualStyle.Edge(dark),.85f))
        {
            Action<string,Font,Color,float,float> label=(text,font,tone,x,w)=>{
                ink.Color=tone;
                Drawing.PaintFitValue(g,text,font,ink,new RectangleF(x,r.Top,w,r.Height),StringAlignment.Near,StringAlignment.Center,true);
            };
            float y=r.Top+r.Height/2;
            VisualStyle.Progress(g,new RectangleF(11,y-7,3,14),first);
            label("消耗记录",heading,fg,21,55);
            if(!deepSeek&&!PortablePreview.Active&&history.StorageError.Length>0){
                FoldArrow(g,76,y,true,soft);return;
            }
            label(PortablePreview.Active?"示例":deepSeek?"DeepSeek":weekly?"Codex 7天":"Codex",PortablePreview.Active?body:source,VisualStyle.Highlight(dark),77,49);
            g.DrawLine(divider,131,y-8,131,y+8);
            g.DrawLine(divider,240,y-8,240,y+8);
            label("近 1 小时",body,soft,140,51);
            long hourEnd = deepSeek || weekly ? now : HourEnd(history,now);
            label(SummaryAmount(history,balance,deepSeek,weekly,hourEnd-3600,hourEnd),number,first,195,41);
            label("近 24 小时",body,soft,250,59);
            label(SummaryAmount(history,balance,deepSeek,weekly,now-86400,now),number,last,313,51);
            FoldArrow(g,376,y,true,soft);
        }
    }

    internal static void MissingBar(Graphics g,Color tone,float x,float floor,float width)
    {
        using (var pen = new Pen(Alpha(tone,.72),1) { DashStyle=DashStyle.Dash })
        using (var path = Drawing.Rounded(new RectangleF(x,floor-16,width,16),2))
            g.DrawPath(pen,path);
    }

    internal static long HourEnd(UsageHistory history,long now)
    {
        if (history.Points.Count == 0) return now;
        var last = history.Points[history.Points.Count-1];
        int grace = Math.Min(360,Math.Max(60,last.ExpectedSeconds+60));
        return last.Five.HasValue && last.Time<=now && now-last.Time<=grace ? last.Time : now;
    }

    private static void HourDetail(Graphics g,QuotaColumns hour,bool dark,bool unavailable,Font body,SolidBrush ink)
    {
        ChartLabel(g,"近 1 小时  ·  每格 5 分钟",body,ink,new RectangleF(18,274,151,18));
        ChartLabel(g,hour.Covered>0?hour.Duration+"钟":hour.Duration,body,ink,new RectangleF(281,274,102,18));
        for (int i=0;i<12;i++)
        {
            float x=22+i*30;
            if (!hour.Values[i].HasValue) MissingBar(g,ink.Color,x,344,25);
            else
            {
                float height = Math.Max(2,(float)(hour.Values[i].Value/hour.Maximum*42));
                var rect = new RectangleF(x,344-height,25,height);
                if (hour.Values[i]>0)
                {
                    Color fill = unavailable ? ink.Color : dark ? Color.FromArgb(101,222,198) : Color.FromArgb(15,112,94);
                    using(var path=Drawing.Rounded(rect,Math.Min(2,height/2)))
                    using(var brush=new SolidBrush(fill))g.FillPath(brush,path);
                }
                else g.FillRectangle(ink,rect);
            }
        }
        ChartLabel(g,BeijingTime(hour.Start).ToString("HH:mm"),body,ink,new RectangleF(15,349,46,17));
        ChartLabel(g,BeijingTime(hour.End).ToString("HH:mm"),body,ink,new RectangleF(338,349,46,17));
        ChartLabel(g,hour.MissingRange(),body,ink,new RectangleF(64,349,272,17));
        ChartLabel(g,"虚线框表示缺少记录  ·  短横线表示已记录零消耗",body,ink,new RectangleF(20,370,360,17));
    }

    internal static void History(Graphics g,bool dark,UsageHistory history,bool weekly,double backgroundOpacity = .80,bool unavailable=false,int highlightedBar=-1,int page=0,TokenSnapshot tokens=null,UsageSnapshot snapshot=null,int resetOffset=0,DeepSeekHistory deepHistory=null,bool deepSeek=false,bool showSourceSwitch=true,bool showHourly=true,bool showWeekly=true,bool collapsed=false,bool focusHour=false)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(collapsed)
        {
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            HistorySummary(g,dark,history,weekly,backgroundOpacity,unavailable,deepHistory,deepSeek);
            return;
        }
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        GraphicsState saved=g.Save();g.TranslateTransform(0,WidgetLayout.HistoryOffset);
        Color fg=unavailable?(dark?Color.FromArgb(151,163,180):Color.FromArgb(123,134,151)):(dark?Color.FromArgb(235,239,246):Color.FromArgb(37,47,63));
        Color subtle=VisualStyle.SecondaryText(dark);
        Color c=unavailable?subtle:VisualStyle.Highlight(dark);
        var frame=WidgetLayout.HistoryLocal(WidgetLayout.HistoryFrame(weekly&&!deepSeek?WeeklyDrawing.ExpandedHeight(history,highlightedBar):430,0));
        frame.Height-=1; // Keep the antialiased edge inside the last physical row at fractional DPI.
        VisualStyle.Panel(g,frame,16,dark,backgroundOpacity,true,true);
        using(Font heading=Typography.Heading(12))
        using(Font body=Typography.Text(10.5f))
        using(SolidBrush primary=new SolidBrush(fg))
        using(SolidBrush secondary=new SolidBrush(subtle))
        using(SolidBrush accent=new SolidBrush(c))
        using(Pen grid=new Pen(Alpha(subtle,.18),1))
        {

            g.DrawString("消耗记录",heading,primary,13,178);
            FoldArrow(g,77,186,false,c);
            if(PortablePreview.Active)g.DrawString("示例",body,secondary,97,179);
            else if(!showSourceSwitch&&unavailable)g.DrawString("最近记录",body,secondary,98,179);
            if(!PortablePreview.Active&&showSourceSwitch)SourceSwitch(g,dark,deepSeek,unavailable,c,subtle,fg);
            if(!deepSeek&&!PortablePreview.Active)TokenDetails.PaintLink(g,dark);
            foreach(bool tab in new bool[]{false,true})
            {
                if(tab?!showWeekly:!showHourly)continue;
                RectangleF r=WidgetLayout.HistoryLocal(WidgetLayout.Tab(tab));
                bool chosen=tab==weekly;
                Color selectedColor=unavailable?fg:c;
                if(chosen)using(var pill=Drawing.Rounded(r,7))
                using(var fill=new SolidBrush(Alpha(c,.16)))g.FillPath(fill,pill);
                using(Font tabFont=chosen?Typography.Heading(11):Typography.Text(11))
                using(var tabInk=new SolidBrush(chosen?selectedColor:Alpha(subtle,.85)))
                using(var centeredTab=new StringFormat(StringFormat.GenericTypographic) { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap })
                    g.DrawString(tab?(deepSeek?"近7天":"7 天"):(deepSeek?"近1天":"5 小时"),tabFont,tabInk,r,centeredTab);
            }
            long now=UsageHistory.Now();
            if(deepSeek)
            {
                DeepSeekHistory data=deepHistory==null?new DeepSeekHistory():deepHistory;
                if(weekly)DeepSeekChart.Week(g,dark,data,unavailable);
                else DeepSeekChart.Hourly(g,dark,data,unavailable,highlightedBar,page);
                g.Restore(saved);return;
            }
            if(weekly)
            {
                WeeklyDrawing.Paint(g,dark,history,tokens,snapshot,unavailable,highlightedBar,now,resetOffset);
                g.Restore(saved);return;
            }
            long hourEnd = HourEnd(history,now);
            double? last=history.Sum(weekly,hourEnd-3600,hourEnd),rate=history.HourRate(weekly,hourEnd),total=history.Sum(weekly,now-86400,now);
            var hour = new QuotaColumns(history,hourEnd-3600,hourEnd,300,12);
            string[] labels={"近1小时 · "+hour.Duration,"额度消耗率","近 24 小时"};
            double?[] nums={last,rate,total};
            double?[] tokenNums={tokens==null?null:tokens.Sum(hourEnd-3600,hourEnd+1),
                tokens==null?null:tokens.ObservedRate(history,weekly,hourEnd),tokens==null?null:tokens.Sum(now-86400,now+1)};
            for(int i=0;i<3;i++)
            {
                DashboardDrawing.UsageMetric(g,dark,i,unavailable,labels[i],nums[i],tokenNums[i],false);
            }
            if (focusHour)
            {
                HourDetail(g,hour,dark,unavailable,body,secondary);
                g.Restore(saved);
                return;
            }
            string tokenNote="柱高为额度 · 数字为本机Token（含缓存）· 虚线框缺记录";
            if(tokens==null || (!tokens.Available && tokens.Points.Count==0))tokenNote+=" · 待读取";
            else if(!tokens.Available)tokenNote+=" · 最近记录";
            else if(tokens.Partial)tokenNote+=" · 部分记录";
            if(unavailable && !tokenNote.Contains("最近记录"))tokenNote+=" · 最近记录";
            if(PortablePreview.Active)tokenNote="柱高代表示例额度消耗";
            using(Font note=Typography.Text(10))
                Drawing.PaintFitValue(g,tokenNote,note,secondary,new RectangleF(20,274,360,15),StringAlignment.Near);
            var chart = new QuotaColumns(history,HistoryBarStart(now,0),now,1800,48);
            var bars = chart.Values;
            double maximum=chart.Maximum;
            int first=HistoryPageFirst(page);
            bool selected=highlightedBar>=first && highlightedBar<first+12;
            float floor=343;
            if(selected)
                using(SolidBrush selection=new SolidBrush(Alpha(c,.14)))g.FillRectangle(selection,22+(highlightedBar-first)*30,302,26,65);
            g.DrawLine(grid,20,floor,380,floor);
            using(Pen guide=new Pen(Alpha(subtle,.08),.7f)){g.DrawLine(guide,20,floor-20,380,floor-20);g.DrawLine(guide,20,floor-40,380,floor-40);}
            for(int i=0;i<12;i++)
            {
                if(!bars[first+i].HasValue)
                {
                    if (HistoryBarStart(now,first+i)<now) MissingBar(g,subtle,26+i*30,floor,18);
                    continue;
                }
                float h=(float)(bars[first+i].Value/maximum*40),x=26+i*30;
                RectangleF column=new RectangleF(x,floor-Math.Max(2,h),18,Math.Max(2,h));
                if(bars[first+i].Value>0)VisualStyle.Bar(g,column,dark,weekly,unavailable);
                else using(SolidBrush fill=new SolidBrush(Alpha(subtle,.35)))g.FillRectangle(fill,column);
            }
            if(!PortablePreview.Active)
            using(Font tokenLabel=Typography.Latin(9))
            using(Font activeTokenLabel=Typography.Latin(11,true))
            using(SolidBrush quietToken=new SolidBrush(Alpha(subtle,.75)))
            {
                for(int i=0;i<12;i++)
                {
                    long start=HistoryBarStart(now,first+i);
                    double? count=tokens==null?null:tokens.Sum(start,Math.Min(now+1,start+1800));
                    if(!bars[first+i].HasValue && (!count.HasValue || count.Value==0))continue;
                    float h=bars[first+i].HasValue?(float)(bars[first+i].Value/maximum*40):16;
                    bool active=!unavailable && bars[first+i].HasValue && bars[first+i].Value>0;
                    ChartLabel(g,TokenSnapshot.Compact(count),active?activeTokenLabel:tokenLabel,unavailable?secondary:active?accent:quietToken,new RectangleF(20+i*30,floor-Math.Max(2,h)-16,30,14));
                }
            }
            using(Font timeFont=Typography.Latin(9.5f))
            using(Font activeTimeFont=Typography.Latin(11.5f,true))
            using(SolidBrush activeTime=new SolidBrush(unavailable?fg:c))
            using(SolidBrush quietTime=new SolidBrush(Alpha(subtle,.75)))
            using(StringFormat centered=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap })
            using(SolidBrush disabled=new SolidBrush(Alpha(subtle,.30)))
            using(Font navigationFont=Typography.Latin(18))
            {
                for(int i=0;i<12;i++)
                {
                    bool consumed=bars[first+i].HasValue && bars[first+i].Value>0;
                    ChartLabel(g,HistoryBarLabel(now,first+i),consumed && !unavailable?activeTimeFont:timeFont,consumed?activeTime:quietTime,new RectangleF(20+i*30,349,30,17));
                }
                string caption=selected?HistoryBarDetail(history,weekly,now,highlightedBar,tokens,chart):HistoryPageRange(now,page);
                using(Font footer=Typography.Text(9.5f))
                    Drawing.PaintFitValue(g,caption,footer,secondary,new RectangleF(45,370,310,17),StringAlignment.Center,StringAlignment.Center);
                using(SolidBrush controlBackground=new SolidBrush(Alpha(subtle,.10)))
                    foreach(RectangleF bounds in new RectangleF[]{WidgetLayout.HistoryLocal(WidgetLayout.Navigation(true)),WidgetLayout.HistoryLocal(WidgetLayout.Navigation(false))})
                        using(GraphicsPath control=Drawing.Rounded(bounds,5))g.FillPath(controlBackground,control);
                g.DrawString("‹",navigationFont,page<3?primary:disabled,WidgetLayout.HistoryLocal(WidgetLayout.Navigation(true)),centered);
                g.DrawString("›",navigationFont,page>0?primary:disabled,WidgetLayout.HistoryLocal(WidgetLayout.Navigation(false)),centered);
            }
        }
        g.Restore(saved);
    }
}








