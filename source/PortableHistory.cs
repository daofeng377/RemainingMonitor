using System;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Windows.Forms;

// A single transaction covers both the rolling observations and the daily totals.
internal sealed class PortableHistory
{
    internal sealed class Day {
        internal double Five,Week;
        internal int FiveSeconds,WeekSeconds;
    }
    internal sealed class Sample {
        internal UsagePoint Point;
        internal bool Continuous;
    }
    internal readonly List<Sample> Rows=new List<Sample>();
    internal readonly SortedDictionary<int,Day> Days=new SortedDictionary<int,Day>();
    private readonly string path,key;
    private bool blocked,dirty,broken,continuous;
    private DateTime retry;
    internal bool Failed { get {return blocked||dirty;} }
    internal string Key {get{return key;}}
    internal static int DateKey(long time){
        return (int)(DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.Date-new DateTime(1970,1,1)).TotalDays;
    }
    internal static string FileFor(string id){
        if(!WindowsPeripherals.ValidKey(id))throw new ArgumentException();
        return PortablePreview.DataFile("codex-history-"+id+".bin");
    }
    internal static void Erase(){
        foreach(string name in Directory.GetFiles(PortablePreview.DataDirectory,"codex-history-*.bin*")){
            string file=Path.GetFileName(name);
            string id=file.Substring(14).Split('.')[0];
            if(!WindowsPeripherals.ValidKey(id))continue;
            string suffix=file.Substring(14+id.Length);
            if(suffix==".bin"||suffix==".bin.bak"||suffix==".bin.tmp"||suffix==".bin.writing"||suffix==".bin.bad")File.Delete(name);
        }
    }
    internal PortableHistory(string id){
        key=id;path=FileFor(id);
        try{Load();}catch(IOException){Block();}catch(UnauthorizedAccessException){Block();}
    }
    private void Block(){blocked=true;retry=DateTime.UtcNow.AddSeconds(30);}
    internal void Pause(){continuous=false;}
    internal static double? Difference(Sample a,Sample b,bool week){
        if(!b.Continuous||b.Point.Time-a.Point.Time>90)return null;
        long reset=week?a.Point.WeekReset:a.Point.FiveReset;
        if(reset>0&&reset<=b.Point.Time)return null;
        return UsageHistory.Delta(a.Point,b.Point,week);
    }
    internal void Record(UsageSnapshot v,bool five,bool week){
        if(v==null||v.Unavailable||v.QueriedAt<=0||v.QueriedAt>UsageHistory.Now()+60){Pause();return;}
        var f=five?v.FiveHour:null;var w=week?v.Weekly:null;
        if(f==null&&w==null){Pause();return;}
        var p=new UsagePoint{Time=v.QueriedAt,Five=f==null?(double?)null:f.RemainingPercent,
            Week=w==null?(double?)null:w.RemainingPercent,FiveReset=f==null?0:f.ResetsAt??0,WeekReset=w==null?0:w.ResetsAt??0,ExpectedSeconds=30};
        if(!Valid(p))return;
        Add(new Sample{Point=p,Continuous=continuous});
        continuous=true;
        if(dirty&&!blocked&&DateTime.UtcNow>=retry)Flush();
    }
    private void Add(Sample row){
        long time=row.Point.Time;
        var prev=Rows.Count==0?null:Rows[Rows.Count-1];
        if(prev!=null&&prev.Point.Time>=time)return;
        int day=DateKey(time);
        if(prev!=null){
            double? f=Difference(prev,row,false),w=Difference(prev,row,true);
            if(f.HasValue||w.HasValue){
                Day d;if(!Days.TryGetValue(day,out d))Days[day]=d=new Day();
                int seconds=(int)(time-prev.Point.Time);
                if(f.HasValue){d.Five+=f.Value;d.FiveSeconds+=seconds;}
                if(w.HasValue){d.Week+=w.Value;d.WeekSeconds+=seconds;}
            }
        }
        Rows.Add(row);dirty=true;Trim(time);
    }
    private void Trim(long time){
        int skip=Math.Max(0,Rows.Count-22000);
        while(skip<Rows.Count&&Rows[skip].Point.Time<time-604800)skip++;
        if(skip>0){Rows.RemoveRange(0,skip);dirty=true;}
        int min=DateKey(time)-364;
        while(Days.Count>0){
            var e=Days.Keys.GetEnumerator();e.MoveNext();int k=e.Current;e.Dispose();
            if(k>=min)break;
            Days.Remove(k);dirty=true;
        }
    }
    private static bool Valid(UsagePoint p){
        return p.Time>0&&(p.Five.HasValue||p.Week.HasValue)&&
            (!p.Five.HasValue||p.Five>=0&&p.Five<=100)&&(!p.Week.HasValue||p.Week>=0&&p.Week<=100)&&
            p.FiveReset>=0&&p.WeekReset>=0&&p.FiveReset<=253402300799L&&p.WeekReset<=253402300799L;
    }
    private byte[] Encode(){
        using(var m=new MemoryStream())using(var writer=new BinaryWriter(m)){
            writer.Write(1);writer.Write(key);writer.Write(Rows.Count);
            foreach(var s in Rows){
                var p=s.Point;writer.Write(p.Time);writer.Write(p.Five??-1);writer.Write(p.Week??-1);
                writer.Write(p.FiveReset);writer.Write(p.WeekReset);writer.Write(s.Continuous);
            }
            writer.Write(Days.Count);
            foreach(var pair in Days){
                var d=pair.Value;writer.Write(pair.Key);writer.Write(d.Five);writer.Write(d.Week);
                writer.Write(d.FiveSeconds);writer.Write(d.WeekSeconds);
            }
            writer.Flush();using(var sha=SHA256.Create())writer.Write(sha.ComputeHash(m.GetBuffer(),0,(int)m.Length));
            return m.ToArray();
        }
    }
    private bool Read(string file,out bool exists){
        exists=true;
        try{
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(stream.Length<40||stream.Length>1100000)return false;
                byte[] bytes=new BinaryReader(stream).ReadBytes((int)stream.Length);
                int end=bytes.Length-32;if(end<8)return false;
                using(var hash=SHA256.Create()){
                    var sum=hash.ComputeHash(bytes,0,end);
                    for(int k=0;k<32;k++)if(sum[k]!=bytes[end+k])return false;
                }
                using(var r=new BinaryReader(new MemoryStream(bytes,0,end))){
                    if(r.ReadInt32()!=1||r.ReadString()!=key)return false;
                    int n=r.ReadInt32();if(n<0||n>22000)return false;
                    var records=new List<Sample>();var days=new SortedDictionary<int,Day>();
                    long last=0,limit=UsageHistory.Now()+60;
                    for(int i=0;i<n;i++){
                        var p=new UsagePoint{Time=r.ReadInt64(),Five=r.ReadDouble(),Week=r.ReadDouble(),FiveReset=r.ReadInt64(),WeekReset=r.ReadInt64(),ExpectedSeconds=30};
                        if(p.Five==-1)p.Five=null;if(p.Week==-1)p.Week=null;
                        if(!Valid(p)||p.Time<=last||p.Time>limit)return false;
                        last=p.Time;records.Add(new Sample{Point=p,Continuous=r.ReadBoolean()});
                    }
                    int count=r.ReadInt32();if(count<0||count>365)return false;
                    for(int i=0;i<count;i++){
                        int date=r.ReadInt32();
                        var d=new Day{Five=r.ReadDouble(),Week=r.ReadDouble(),FiveSeconds=r.ReadInt32(),WeekSeconds=r.ReadInt32()};
                        if(days.ContainsKey(date)||date<0||date>DateKey(limit)||!(d.Five>=0&&d.Five<=2200000&&d.Week>=0&&d.Week<=2200000)||d.FiveSeconds<0||d.WeekSeconds<0)return false;
                        days[date]=d;
                    }
                    if(r.BaseStream.Position!=end)return false;
                    if(Rows.Count>0&&last<=Rows[Rows.Count-1].Point.Time)return false;
                    Rows.Clear();Rows.AddRange(records);Days.Clear();foreach(var d in days)Days.Add(d.Key,d.Value);
                    return true;
                }
            }
        }catch(FileNotFoundException){exists=false;return false;}
        catch(EndOfStreamException){return false;}catch(FormatException){return false;}
    }
    private void Load(){
        bool exists,other;
        bool main=Read(path,out exists);broken=exists&&!main;
        if(!main&&Read(path+".bak",out other))dirty=true;
        if(Read(path+".tmp",out other))dirty=true;
        if(Read(path+".writing",out other))dirty=true;
        Trim(UsageHistory.Now());
    }
    internal bool Maintain(DateTime now){
        if(!Failed||now<retry)return false;
        Flush();return true;
    }
    internal void Flush(){
        if(!Failed)return;
        try{
            if(blocked){
                var saved=new PortableHistory(key);
                if(saved.blocked){Block();return;}
                var pending=Rows.ToArray();Rows.Clear();Rows.AddRange(saved.Rows);
                Days.Clear();foreach(var d in saved.Days)Days.Add(d.Key,d.Value);
                broken=saved.broken;dirty=saved.dirty;blocked=false;
                foreach(var s in pending)Add(s);
                if(!dirty)return;
            }
            byte[] data=Encode();
            string tmp=path+".tmp",stage=path+".writing",bak=path+".bak";
            using(var f=new FileStream(stage,FileMode.Create,FileAccess.Write,FileShare.None)){
                f.Write(data,0,data.Length);f.Flush(true);
            }
            if(File.Exists(tmp))File.Replace(stage,tmp,null);else File.Move(stage,tmp);
            if(File.Exists(path))File.Replace(tmp,path,broken?path+".bad":bak);else File.Move(tmp,path);
            broken=false;
            if(!File.Exists(bak))File.Copy(path,bak);
            dirty=false;retry=DateTime.MinValue;return;
        }catch(IOException){}catch(UnauthorizedAccessException){}
        retry=DateTime.UtcNow.AddSeconds(30);
    }
}

internal sealed partial class BatteryWidget
{
    private PortableHistory portableLog;
    private readonly Dictionary<string,PortableHistory> deferredLogs=new Dictionary<string,PortableHistory>();
    private void DetachLog(){
        if(portableLog!=null){
            portableLog.Pause();
            if(PortableQuota.Recording&&portableLog.Failed)deferredLogs[portableLog.Key]=portableLog;
            portableLog=null;
        }
        historyPage=0;highlightedHistoryBar=-1;
    }
    private void ObservePortable(string key,UsageSnapshot v){
        if(!PortableQuota.Recording||!WindowsPeripherals.ValidKey(key)){DetachLog();return;}
        if(portableLog==null||portableLog.Key!=key){
            DetachLog();
            if(!deferredLogs.TryGetValue(key,out portableLog))portableLog=new PortableHistory(key);
            deferredLogs.Remove(key);
        }
        portableLog.Record(v,displayItems.Shows(DisplayItem.FiveHour),displayItems.Shows(DisplayItem.Week));
    }
    private void RetryLogs(DateTime now){
        if(!PortableQuota.Recording)return;
        if(portableLog!=null&&portableLog.Maintain(now))RenderWidget();
        if(deferredLogs.Count==0)return;
        foreach(string id in new List<string>(deferredLogs.Keys)){
            var log=deferredLogs[id];log.Maintain(now);
            if(!log.Failed)deferredLogs.Remove(id);
        }
    }
    private sealed class Plot {
        internal double[] Totals;
        internal int[] Seconds;
        internal long End;
        internal int LastDate;
        internal double Total;
        internal int Covered;
        internal double? StartLevel,EndLevel;internal bool Reset;
        internal bool Weekly;
        internal string Label(int i){
            if(Weekly)return new DateTime(1970,1,1).AddDays(LastDate-6+i).ToString("M/d");
            return DateTimeOffset.FromUnixTimeSeconds(End-3600+i*300).LocalDateTime.ToString("HH:mm");
        }
        internal string Detail(int i){
            string period=Weekly?Label(i):Label(i)+" – "+Label(i+1);
            return period+"   "+(Seconds[i]==0?"缺少记录":Totals[i].ToString("0.#")+" 个百分点"+
                (Weekly||Seconds[i]<270?" · 已观测 "+Math.Max(1,Seconds[i]/60)+" 分钟":""));
        }
    }
    private Plot PortablePlot(){
        int count=chartWeekly?7:12;
        var data=new Plot{Weekly=chartWeekly,Totals=new double[count],Seconds=new int[count]};
        long now=UsageHistory.Now();
        data.End=now-3600L*historyPage;data.LastDate=PortableHistory.DateKey(now)-7*historyPage;
        if(portableLog==null)return data;
        var rows=portableLog.Rows;
        if(chartWeekly){
            for(int i=0;i<7;i++){
                PortableHistory.Day d;
                if(portableLog.Days.TryGetValue(data.LastDate-6+i,out d)){
                    data.Totals[i]=d.Week;data.Seconds[i]=d.WeekSeconds;
                }
            }
        }else{
            long start=data.End-3600;
            for(int i=rows.Count-1;i>0;i--){
                var b=rows[i];var a=rows[i-1];
                if(b.Point.Time<=start)break;
                if(b.Point.Time>data.End)continue;
                var amount=PortableHistory.Difference(a,b,false);
                if(!amount.HasValue){data.Reset=true;continue;}
                if(!data.EndLevel.HasValue)data.EndLevel=b.Point.Five;
                data.StartLevel=a.Point.Five;
                int j=(int)((b.Point.Time-start-1)/300);
                data.Totals[j]+=amount.Value;
                data.Seconds[j]+=(int)(b.Point.Time-Math.Max(start,a.Point.Time));
            }
        }
        for(int i=0;i<count;i++){data.Total+=data.Totals[i];data.Covered+=data.Seconds[i];}
        return data;
    }
    private int PortableBar(PointF p){
        return p.Y>=280&&p.Y<=355&&p.X>=28&&p.X<388?(int)((p.X-28)*(chartWeekly?7:12)/360):-1;
    }
    private WidgetTarget PortableHit(PointF p){
        var hit=new WidgetTarget();
        if(portableLog!=null&&portableLog.Failed&&p.X>=310&&p.Y<=(historyCollapsed?244:280)){
            hit.Action=WidgetAction.RetryQuotaSave;hit.Bounds=new RectangleF(312,historyCollapsed?211:246,78,28);hit.Hint="重试本地保存";
        }else if(historyCollapsed||p.Y<242){
            if(!historyCollapsed&&p.X>=250&&p.X<362){
                bool week=p.X>=308;
                if(!ShowHistoryPeriod(week))return hit;
                hit.Action=week?WidgetAction.Weekly:WidgetAction.Hourly;
                hit.Bounds=new RectangleF(week?309:253,211,51,26);
                hit.Hint=week?"查看每日消耗":"查看每五分钟消耗";
            }else{
                hit.Action=WidgetAction.ToggleHistory;hit.Bounds=new RectangleF(5,208,historyCollapsed?390:240,32);
                if(!historyCollapsed&&p.X>=362)hit.Bounds=new RectangleF(364,210,32,28);
                hit.Hint=historyCollapsed?"展开消耗记录":"收起消耗记录";
            }
        }else{
            int i=PortableBar(p);
            if(i<0)return hit;
            float step=360f/(chartWeekly?7:12);
            hit.Index=i;hit.Bounds=new RectangleF(28+i*step,280,step,75);
            hit.ShowTooltip=true;hit.Hint=PortablePlot().Detail(i);
        }
        hit.Bounds.Offset(0,displayItems.HistoryDelta);return hit;
    }
    private void ScrollPortable(MouseEventArgs e){
        if(!displayItems.HasHistory||dockEnabled&&!dockExpanded||portableLog==null||e.Delta==0||
           e.Y/scale<displayItems.HeaderHeight)return;
        int max=0;
        if(chartWeekly){
            foreach(int d in portableLog.Days.Keys){max=Math.Max(0,Math.Min(52,(PortableHistory.DateKey(UsageHistory.Now())-d)/7));break;}
        }else if(portableLog.Rows.Count>0)max=(int)Math.Max(0,Math.Min(167,(UsageHistory.Now()-portableLog.Rows[0].Point.Time)/3600));
        historyPage=Math.Min(max,Math.Max(0,historyPage+(e.Delta>0?1:-1)));
        ClearHoverTarget();highlightedHistoryBar=-1;RenderWidget();
    }
    private void DrawPortable(Graphics g){
        var data=PortablePlot();
        Color ink=dark?Color.FromArgb(237,242,250):Color.FromArgb(30,43,61);
        Color dim=dark?Color.FromArgb(173,192,215):Color.FromArgb(72,90,111);
        Color accent=dark?Color.FromArgb(97,220,201):Color.FromArgb(0,114,102);
        Color warn=dark?Color.FromArgb(255,202,105):Color.FromArgb(160,82,0);
        Action<string,float,float,float,float,Color,bool> text=(value,x,y,width,size,color,bold)=>{
            using(var font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(color))
            using(var format=new StringFormat{FormatFlags=StringFormatFlags.NoWrap,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter})
                g.DrawString(value,font,brush,new RectangleF(x,y,width,24),format);
        };
        Action<float,float,float,float,Color> box=(x,y,w,h,color)=>{
            using(var path=Drawing.Rounded(new RectangleF(x,y,w,h),Math.Min(6,Math.Min(w,h)/2)))
            using(var brush=new SolidBrush(color))g.FillPath(brush,path);
        };
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var frame=WidgetLayout.HistoryFrame(historyCollapsed?244:392,0);
        frame.Height-=1;
        VisualStyle.Panel(g,frame,historyCollapsed?10:16,dark,overallOpacity,true,true);
        box(12,218,2.5f,13,accent);text("消耗记录",19,212,65,12,ink,true);text("Codex",87,212,49,10,dim,false);
        using(var pen=new Pen(dim,1.7f)){
            int dy=historyCollapsed?4:-4;
            g.DrawLines(pen,new[]{new PointF(372,224-dy/2),new PointF(377,224+dy/2),new PointF(382,224-dy/2)});
        }
        bool failed=portableLog!=null&&portableLog.Failed;
        bool empty=data.Covered==0;
        string total=data.Total.ToString("0.#")+" 个百分点";
        string period=historyPage>0?"历史片段":chartWeekly?"近 7 天":data.Covered<3570?"已记录":"近 1 小时";
        if(historyCollapsed){
            text(failed?"尚未保存":empty?"等待有效记录":period+"  "+total,143,212,165,11,failed?warn:accent,false);
            if(failed)text("重试",320,212,46,11,warn,true);
            return;
        }
        for(int k=0;k<2;k++){
            if(!ShowHistoryPeriod(k==1))continue;
            bool selected=chartWeekly==(k==1);int x=k==1?309:253;
            if(selected)box(x,211,51,26,Color.FromArgb(38,accent));
            text(k==1?"7 天":"5 小时",x+(k==1?14:8),212,45,11,selected?accent:dim,selected);
        }
        if(failed){text("记录尚未保存，将自动重试",14,246,280,11,warn,false);text("立即重试",318,246,76,11,warn,true);}
        else if(empty){
            bool first=portableLog!=null&&portableLog.Rows.Count==1;
            text(first?"已记录起点":historyPage>0?"此时段没有有效记录":portableLog==null?"等待核对账号":"等待有效记录",13,248,365,13,accent,true);
            text(first?"下一次成功刷新后开始计算消耗。":"未观测的时段不会计为零消耗。",13,280,368,11,dim,false);
            text(data.Label(0)+" — "+data.Label(chartWeekly?6:12)+"    ·    滚轮切换时段",13,360,370,10,dim,false);return;
        }else{
            int missing=Math.Max(0,(int)Math.Round((3600-data.Covered)/60.0,MidpointRounding.AwayFromZero));
            bool partial=!chartWeekly&&missing>0;
            text(partial||chartWeekly?"已记录消耗":period+"消耗",13,246,93,11,dim,false);
            text(total,106,244,166,15,accent,true);
            string note=chartWeekly?"近 7 天 · 每日汇总":partial?"缺少 "+missing+" 分钟记录":"每柱 5 分钟";
            if(chartWeekly&&historyPage>0)note="历史每日汇总";
            if(!chartWeekly&&!partial&&!data.Reset&&data.StartLevel.HasValue&&data.EndLevel.HasValue)
                note="剩余 "+data.StartLevel.Value.ToString("0.#")+"% → "+data.EndLevel.Value.ToString("0.#")+"%";
            text(note,278,246,117,10,partial?warn:dim,false);
        }
        double max=1;foreach(double n in data.Totals)max=Math.Max(max,Math.Ceiling(n));
        float step=360f/data.Totals.Length;
        using(var grid=new Pen(Color.FromArgb(46,dim),.6f))
        using(var dash=new Pen(dim,.8f){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash}){
            for(int k=0;k<3;k++){
                float y=339-k*29;g.DrawLine(grid,28,y,388,y);
                if(k!=1)text((max*k/2).ToString("0.#"),4,y-12,26,8,dim,false);
            }
            for(int i=0;i<data.Totals.Length;i++){
                float x=28+step*i+step*.23f,w=step*.54f;
                float h=Math.Max(2,(float)(58*data.Totals[i]/max));
                if(data.Seconds[i]==0)g.DrawRectangle(dash,x,301,w,38);
                else box(x,339-h,w,h,highlightedHistoryBar==i?ink:accent);
                if(chartWeekly||i%3==0)text(data.Label(i),x-2,341,47,9,dim,false);
            }
            if(!chartWeekly)text(data.Label(12),357,341,42,9,dim,false);
        }
        string caption=chartWeekly?"每日已观测消耗":"每柱 5 分钟";
        if(highlightedHistoryBar>=0&&highlightedHistoryBar<data.Totals.Length)caption=data.Detail(highlightedHistoryBar);
        else caption+="   ·   虚线为缺失   ·   滚轮切换时段";
        text(caption,12,362,378,10,dim,false);
    }
}
