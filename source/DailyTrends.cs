using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class TrendDay
{
    public string Date,Source,Currency;
    public long From,Until,Input,Cached,Output,Records,ObservedSeconds;
    public decimal Total;
    public bool Complete;
    internal string Key {get{return Date+"|"+Source+"|"+Currency;}}
}

// Daily summaries survive the rolling detail window. A shorter later window may
// never replace a wider saved day; repeated snapshots replace rather than add.
internal sealed class DailyTrends
{
    internal readonly Dictionary<string,TrendDay> Days=new Dictionary<string,TrendDay>(StringComparer.Ordinal);
    internal long Revision {get;private set;}
    internal bool SavedInThisRun { get; private set; }
    private readonly string file;
    private bool dirty,recovered;
    private bool verifiedBackup;
    internal string BackupStatus {get{return verifiedBackup?"最近核对的运行副本有效":"尚无已验证的运行副本";}}
    private DateTime nextSave=DateTime.MinValue;
    internal string Error="",Notice="";
    internal string StorageStatus {get{return Error.Length>0?Error:dirty?"每日汇总待批量保存":Days.Count==0?"暂无每日汇总":"每日汇总已保存";}}
    internal DailyTrends():this(PortablePreview.DataFile("daily-trends.json")){}
    internal DailyTrends(string path)
    {
        file=path;List<TrendDay> rows=Load(file),backup=Load(file+".bak");verifiedBackup=backup!=null;
        if(rows==null){rows=backup;if(rows!=null){recovered=dirty=true;Notice="已从趋势备份恢复，最近汇总可能缺失。";}
            else if(File.Exists(file)||File.Exists(file+".bak")){Error="长期趋势读取失败，原文件保留。";Notice="部分旧趋势无法恢复。";}}
        if(rows!=null)foreach(var row in rows)Put(row);
        dirty=recovered;
    }
    private static List<TrendDay> Load(string path)
    {
        try
        {
            string json=File.ReadAllText(path);var serializer=new JavaScriptSerializer {MaxJsonLength=16777216};
            var raw=serializer.DeserializeObject(json) as object[];if(raw==null)return null;
            foreach(var item in raw)
            {
                var fields=item as Dictionary<string,object>;if(fields==null)return null;
                foreach(string name in new[]{"Date","Source","Currency","From","Until","Input","Cached","Output","Records","ObservedSeconds","Total","Complete"})
                    if(!fields.ContainsKey(name)||fields[name]==null)return null;
            }
            var rows=serializer.Deserialize<List<TrendDay>>(json);
            if(rows==null)return null;
            foreach(var r in rows)
            {
                DateTime day;
                if(r==null||!DateTime.TryParseExact(r.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day)
                    ||(r.Source!="Codex"&&r.Source!="DeepSeek")||r.Currency==null||r.From<=0||r.Until<=r.From||r.Until-r.From>86400
                    ||r.Total<0||r.Input<0||r.Cached<0||r.Cached>r.Input||r.Output<0||r.Records<0||r.ObservedSeconds<0||r.ObservedSeconds>86400)return null;
                long start=(long)(new DateTimeOffset(day,TimeSpan.FromHours(8)).UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
                if(r.From<start||r.Until>start+86400||r.From>UsageHistory.Now()+60)return null;
                if((r.Source=="Codex"&&r.Currency!="")||(r.Source=="DeepSeek"&&String.IsNullOrWhiteSpace(r.Currency)))return null;
            }
            return rows;
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
        catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
    }
    private void Put(TrendDay row)
    {
        TrendDay old;
        if(Days.TryGetValue(row.Key,out old))
        {
            if(row.From>old.From||row.Until<old.Until)return;
            if(row.From==old.From&&row.Until==old.Until&&row.Total==old.Total&&row.Input==old.Input&&row.Cached==old.Cached
                &&row.Output==old.Output&&row.Records==old.Records&&row.ObservedSeconds==old.ObservedSeconds&&row.Complete==old.Complete)return;
        }
        Days[row.Key]=row;dirty=true;Revision++;
    }
    internal void Observe(TokenSnapshot snapshot)
    {
        if(snapshot==null||!snapshot.Available||snapshot.Partial||snapshot.ReadAt<=0)return;
        long today=DeepSeekHistory.DayStart(snapshot.ReadAt);
        for(int i=7;i>=0;i--)
        {
            long day=today-i*86400L,from=Math.Max(day,snapshot.CoveredFrom),until=Math.Min(day+86400,snapshot.CoveredUntil);
            if(until<=from)continue;
            var row=new TrendDay {Date=DockDrawing.BeijingTime(day).ToString("yyyy-MM-dd"),Source="Codex",Currency="",From=from,Until=until,Complete=from==day&&until==day+86400};
            foreach(var point in snapshot.Points)if(point.Time>=from&&point.Time<until)
            {row.Input+=point.Input;row.Cached+=point.Cached;row.Output+=point.Output;row.Total+=point.Total;row.Records++;}
            Put(row);
        }
    }
    internal void Observe(DeepSeekHistory history)
    {
        if(history==null||history.Points.Count<2)return;
        var rows=new Dictionary<string,TrendDay>(StringComparer.Ordinal);
        for(int i=1;i<history.Points.Count;i++)
        {
            var a=history.Points[i-1];var b=history.Points[i];
            long day=DeepSeekHistory.DayStart(a.Time);
            if(b.Time<=a.Time||b.Time-a.Time>DeepSeekHistory.MaxGapSeconds||b.Time>day+86400||a.Currency!=b.Currency)continue;
            string date=DockDrawing.BeijingTime(day).ToString("yyyy-MM-dd"),key=date+"|DeepSeek|"+a.Currency;
            TrendDay row;
            if(!rows.TryGetValue(key,out row))rows[key]=row=new TrendDay {Date=date,Source="DeepSeek",Currency=a.Currency,From=a.Time,Until=b.Time};
            row.Until=b.Time;row.Total+=Math.Max(0,a.Balance-b.Balance);row.ObservedSeconds+=b.Time-a.Time;row.Records++;
        }
        foreach(var row in rows.Values)Put(row);
    }
    internal bool Maintain(DateTime now)
    {if(!dirty||now<nextSave)return false;return Flush(now);}
    internal bool Flush(DateTime now)
    {
        if(!dirty)return true;
        try
        {
            var primary=Load(file);
            // Merge wider durable days before saving, including after a temporary read lock.
            if(primary!=null)foreach(var row in primary)
            {
                TrendDay current;
                if(!Days.TryGetValue(row.Key,out current)||(row.From<=current.From&&row.Until>=current.Until&&(row.From<current.From||row.Until>current.Until)))Put(row);
            }
            else if(File.Exists(file))
            {
                using(var probe=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){}
                File.Copy(file,file+".corrupt",true);
            }
            var ordered=new List<TrendDay>(Days.Values);ordered.Sort(delegate(TrendDay a,TrendDay b){return String.CompareOrdinal(a.Key,b.Key);});
            string temp=file+".tmp";File.WriteAllText(temp,new JavaScriptSerializer {MaxJsonLength=16777216}.Serialize(ordered));
            if(File.Exists(file))File.Replace(temp,file,primary!=null?file+".bak":null);else File.Move(temp,file);
            if(Load(file+".bak")==null)
            {
                string backup=file+".bak.tmp";File.Copy(file,backup,true);
                if(File.Exists(file+".bak")){File.Copy(file+".bak",file+".bak.corrupt",true);File.Replace(backup,file+".bak",null);}
                else File.Move(backup,file+".bak");
            }
            dirty=recovered=false;verifiedBackup=true;Error="";nextSave=now.AddSeconds(300);SavedInThisRun=true;return true;
        }
        catch(IOException){Error="长期趋势保存失败，记录暂存内存，稍后重试。";}
        catch(UnauthorizedAccessException){Error="长期趋势无法写入，记录暂存内存，稍后重试。";}
        nextSave=now.AddSeconds(60);return false;
    }
    internal List<TrendDay> Range(string source,string currency,int count,long now)
    {
        string first=DockDrawing.BeijingTime(DeepSeekHistory.DayStart(now)-(count-1)*86400L).ToString("yyyy-MM-dd"),last=DockDrawing.BeijingTime(now).ToString("yyyy-MM-dd");
        var rows=new List<TrendDay>();foreach(var row in Days.Values)if(row.Source==source&&row.Currency==currency&&String.CompareOrdinal(row.Date,first)>=0&&String.CompareOrdinal(row.Date,last)<=0)rows.Add(row);
        rows.Sort(delegate(TrendDay a,TrendDay b){return String.CompareOrdinal(a.Date,b.Date);});return rows;
    }
}

internal sealed class DailyTrendsDialog:Form
{
    private readonly ComboBox source=new ComboBox(),scope=new ComboBox();
    private readonly Label summary=new Label(),note=new Label();
    private readonly DataGridView table=new DataGridView();
    private readonly TrendChart chart=new TrendChart();
    private readonly Label detail=new Label();
    private readonly DailyTrends store;
    private List<TrendDay> rows=new List<TrendDay>();
    private long now;
    private readonly Func<long> clock;
    private readonly Timer refreshTimer=new Timer {Interval=1000};
    private long shownRevision=-1;
    private string shownError,shownNotice;
    private bool updatingRows,exporting;
    private readonly List<string> currencies=new List<string>();
    private readonly bool dark;
    private readonly Font body=Typography.Dialog(9.5f);
    private bool fittingDetail;
    internal DailyTrendsDialog(DailyTrends value,bool night,Func<long> readNow=null)
    {
        store=value;dark=night;clock=readNow??(Func<long>)UsageHistory.Now;now=clock();Text="长期用量趋势";AccessibleName=Text;Font=body;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(720,570);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        source.Bounds=new Rectangle(20,18,330,28);source.DropDownStyle=ComboBoxStyle.DropDownList;source.Items.Add("Codex · 本机 Token");currencies.Add("");
        var known=new SortedSet<string>(StringComparer.Ordinal) {"CNY","USD"};foreach(var day in value.Days.Values)if(day.Source=="DeepSeek")known.Add(day.Currency);
        foreach(string currency in known){source.Items.Add("DeepSeek · "+DeepSeekChart.CurrencyName(currency));currencies.Add(currency);}
        scope.Bounds=new Rectangle(370,18,330,28);scope.DropDownStyle=ComboBoxStyle.DropDownList;scope.Items.AddRange(new object[]{"最近30天","最近90天"});
        summary.Bounds=new Rectangle(20,57,680,44);note.Bounds=new Rectangle(20,104,680,44);
        chart.Bounds=new Rectangle(20,150,680,100);chart.Font=body;chart.BackColor=BackColor;chart.Dark=dark;chart.Now=now;
        detail.Bounds=new Rectangle(20,254,680,44);detail.Text="悬停查看准确数值；点击柱子定位明细。";
        chart.DayHovered=delegate(string text){detail.Text=text.Length>0?text:chart.SelectedDate!=null?TrendDisplay.Detail(chart.Find(chart.SelectedDate),chart.SelectedDate):"悬停查看准确数值；点击柱子定位明细。";};
        chart.DayClicked=delegate(string date,TrendDay day){detail.Text=TrendDisplay.Detail(day,date);if(day==null)return;foreach(DataGridViewRow row in table.Rows)if((string)row.Tag==date){table.ClearSelection();row.Selected=true;table.CurrentCell=row.Cells[0];table.FirstDisplayedScrollingRowIndex=row.Index;break;}};
        table.Bounds=new Rectangle(20,306,680,204);table.ReadOnly=true;table.AllowUserToAddRows=table.AllowUserToDeleteRows=table.AllowUserToResizeRows=false;
        table.RowHeadersVisible=false;table.BackgroundColor=BackColor;table.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        table.ColumnHeadersDefaultCellStyle.BackColor=dark?Color.FromArgb(40,52,70):Color.FromArgb(224,234,246);table.ColumnHeadersDefaultCellStyle.ForeColor=ForeColor;table.EnableHeadersVisualStyles=false;
        table.DefaultCellStyle.BackColor=BackColor;table.DefaultCellStyle.ForeColor=ForeColor;
        foreach(string title in new[]{"日期","总量","输入","其中缓存","输出","记录情况"})table.Columns.Add(title,title);
        var close=new Button {Text="关闭",Bounds=new Rectangle(605,526,95,28),DialogResult=DialogResult.Cancel};CancelButton=close;
        var csv=new Button {Text="导出表格…",Bounds=new Rectangle(20,526,110,28)};csv.Click+=delegate{Export(false);};
        var image=new Button {Text="导出图片…",Bounds=new Rectangle(142,526,110,28)};image.Click+=delegate{Export(true);};
        Controls.AddRange(new Control[]{source,scope,summary,note,chart,detail,table,close,csv,image});
        table.SelectionChanged+=delegate{if(!updatingRows&&table.SelectedRows.Count>0){string date=table.SelectedRows[0].Tag as string;if(date!=null){chart.SelectedDate=date;chart.Invalidate();detail.Text=TrendDisplay.Detail(chart.Find(date),date);}}};
        source.SelectedIndexChanged+=delegate{UpdateRows();};scope.SelectedIndexChanged+=delegate{UpdateRows();};scope.SelectedIndex=0;source.SelectedIndex=0;
        refreshTimer.Tick+=delegate{if(!exporting&&!source.DroppedDown&&!scope.DroppedDown)RefreshExisting(clock());};
        Shown+=delegate{RefreshExisting(clock());refreshTimer.Start();};
        VisibleChanged+=delegate{refreshTimer.Enabled=Visible&&IsHandleCreated&&!IsDisposed&&!Disposing;};
    }
    private void Export(bool picture)
    {
#if PORTABLE_PREVIEW
        string folder=PortablePreview.DataFile("exports");
#else
        string folder=InstallationDefaults.TrendExportDirectory;
#endif
        string feedback=null;
        exporting=true;
        try
        {
        using(var dialog=new SaveFileDialog {Title=picture?"导出趋势图片":"导出每日用量表格",Filter=picture?"PNG 图片|*.png":"CSV 表格|*.csv",DefaultExt=picture?"png":"csv",InitialDirectory=folder,FileName="余量监控-"+(source.SelectedIndex==0?"Token":currencies[source.SelectedIndex])+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")})
        {
            try
            {
                Directory.CreateDirectory(folder);if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                string selected=source.SelectedIndex==0?"Codex":"DeepSeek",currency=currencies[source.SelectedIndex];int days=scope.SelectedIndex==0?30:90;
                if(picture)TrendExport.Image(dialog.FileName,rows,selected,currency,days,now,dark);else TrendExport.Csv(dialog.FileName,rows,selected,currency,days,now);
                feedback=(picture?"图片":"表格")+"已导出："+dialog.FileName;
            }
            catch(IOException){feedback="导出失败，请检查目标文件是否被占用。";}
            catch(UnauthorizedAccessException){feedback="无法写入，请选择有权限的保存位置。";}
        }
        }
        finally {exporting=false;RefreshExisting(clock());if(feedback!=null)detail.Text=feedback;}
    }
    internal bool RefreshExisting(long current)
    {
        bool changed=shownRevision!=store.Revision||shownError!=store.Error||shownNotice!=store.Notice||DeepSeekHistory.DayStart(current)!=DeepSeekHistory.DayStart(now)||current<now-60;
        now=current;
        if(!changed)return false;
        UpdateRows(true);return true;
    }
    private void UpdateRows(){now=clock();UpdateRows(false);}
    private void UpdateRows(bool preserve)
    {
        if(source.SelectedIndex<0||scope.SelectedIndex<0)return;
        string selected=preserve?chart.SelectedDate:null,topDate=null;int top=0,horizontal=table.HorizontalScrollingOffset,column=table.CurrentCell==null?0:table.CurrentCell.ColumnIndex;
        var sorted=table.SortedColumn;SortOrder order=table.SortOrder;
        if(preserve&&table.FirstDisplayedScrollingRowIndex>=0){top=table.FirstDisplayedScrollingRowIndex;topDate=table.Rows[top].Tag as string;}
        updatingRows=true;table.SuspendLayout();
        try
        {
        var known=new SortedSet<string>(StringComparer.Ordinal);foreach(var day in store.Days.Values)if(day.Source=="DeepSeek")known.Add(day.Currency);
        foreach(string addedCurrency in known)if(!currencies.Contains(addedCurrency)){currencies.Add(addedCurrency);source.Items.Add("DeepSeek · "+DeepSeekChart.CurrencyName(addedCurrency));}
        bool token=source.SelectedIndex==0;string currency=currencies[source.SelectedIndex];int count=scope.SelectedIndex==0?30:90;
        rows=store.Range(token?"Codex":"DeepSeek",currency,count,now);decimal total=0;table.Rows.Clear();
        foreach(var day in rows)
        {
            total+=day.Total;int index=table.Rows.Add(day.Date,token?TokenSnapshot.Compact((double)day.Total):DeepSeekChart.Money(day.Total,currency),token?TokenSnapshot.Compact(day.Input):"—",token?TokenSnapshot.Compact(day.Cached):"—",token?TokenSnapshot.Compact(day.Output):"—",TrendDisplay.State(day));table.Rows[index].Tag=day.Date;
        }
        string amount=rows.Count==0?"--":token?TokenSnapshot.Compact((double)total)+" Token":DeepSeekChart.Money(total,currency);
        string average=rows.Count==0?"--":token?TokenSnapshot.Compact((double)(total/rows.Count))+" Token":DeepSeekChart.Money(total/rows.Count,currency);
        long cutoff=0;foreach(var day in rows)cutoff=Math.Max(cutoff,day.Until);
        summary.Text="已记录合计："+amount+"    有效日期日均："+average+"\r\n有记录 "+rows.Count+" / "+count+" 天 · 记录截至（北京）："+(cutoff==0?"尚无记录":DockDrawing.BeijingTime(cutoff).ToString("M/d HH:mm:ss"));
        note.Text=(String.IsNullOrEmpty(store.Error)?store.Notice:store.Error)+(token?"本机记录，缓存已含在输入中。":"余额观测，充值与断档不算消耗。")+"\r\n缺失日期不补零；从已有近7天明细开始累积，更早缺失数据无法补造。";
        for(int i=2;i<=4;i++)table.Columns[i].Visible=token;
        chart.Rows=rows;chart.Days=count;chart.Now=now;
        bool inRange=selected!=null&&String.CompareOrdinal(selected,chart.DateAt(0))>=0&&String.CompareOrdinal(selected,chart.DateAt(count-1))<=0;
        chart.SelectedDate=inRange?selected:null;
        if(preserve&&sorted!=null&&order!=SortOrder.None)table.Sort(sorted,order==SortOrder.Descending?ListSortDirection.Descending:ListSortDirection.Ascending);
        table.ClearSelection();table.CurrentCell=null;
        if(inRange)foreach(DataGridViewRow row in table.Rows)if((string)row.Tag==selected){table.CurrentCell=row.Cells[column<table.Columns.Count&&table.Columns[column].Visible?column:0];row.Selected=true;break;}
        if(preserve&&table.Rows.Count>0)
        {
            int anchor=-1;foreach(DataGridViewRow row in table.Rows)if((string)row.Tag==topDate){anchor=row.Index;break;}
            table.FirstDisplayedScrollingRowIndex=anchor>=0?anchor:Math.Min(top,table.Rows.Count-1);table.HorizontalScrollingOffset=horizontal;
        }
        detail.Text=inRange?TrendDisplay.Detail(chart.Find(selected),selected):selected!=null?"所选日期已移出当前范围，可重新选择。":"悬停查看准确数值；点击柱子定位明细。";
        chart.RefreshData(preserve);shownRevision=store.Revision;shownError=store.Error;shownNotice=store.Notice;
        }
        finally {table.ResumeLayout();updatingRows=false;}
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var close=CancelButton as Control;
        if(fittingDetail||close==null||detail.Width<=0)return;
        fittingDetail=true;
        try
        {
            int required=TextRenderer.MeasureText(detail.Text,detail.Font,new Size(detail.Width,Int32.MaxValue),TextFormatFlags.WordBreak).Height+4;
            detail.Height=Math.Max(detail.Font.Height*2+8,required);
            table.Top=detail.Bottom+6;table.Height=Math.Max(80,close.Top-14-table.Top);
        }
        finally {fittingDetail=false;}
    }
    protected override void Dispose(bool disposing){if(disposing){refreshTimer.Stop();refreshTimer.Dispose();}base.Dispose(disposing);if(disposing)body.Dispose();}
}
