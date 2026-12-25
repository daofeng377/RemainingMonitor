using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal enum DiagnosticLevel { Info,Pass,Attention,Error }
internal sealed class DiagnosticFinding
{
    internal string Name,Detail;
    internal DiagnosticLevel Level;
    internal string State {get{return Level==DiagnosticLevel.Pass?"正常":Level==DiagnosticLevel.Attention?"注意":Level==DiagnosticLevel.Error?"异常":"信息";}}
}
internal sealed class DiagnosticSnapshot
{
    internal DateTimeOffset CapturedAt=DateTimeOffset.UtcNow;
    internal bool DataInFlight;
    internal readonly List<DiagnosticFinding> Rows=new List<DiagnosticFinding>();
}
internal sealed class DiagnosticReport
{
    internal DateTimeOffset CapturedAt,CompletedAt;
    internal readonly List<DiagnosticFinding> Rows=new List<DiagnosticFinding>();
    internal void Add(string name,DiagnosticLevel level,string detail){Rows.Add(new DiagnosticFinding {Name=name,Level=level,Detail=detail});}
    internal string Summary
    {
        get {int pass=0,attention=0,error=0;foreach(var row in Rows){if(row.Level==DiagnosticLevel.Pass)pass++;if(row.Level==DiagnosticLevel.Attention)attention++;if(row.Level==DiagnosticLevel.Error)error++;}return "完成："+pass+" 项正常，"+attention+" 项注意，"+error+" 项异常。";}
    }
    private static string Beijing(DateTimeOffset at){return at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss zzz",CultureInfo.InvariantCulture);}
    internal string Text
    {
        get
        {
            var text=new StringBuilder("余量监控｜运行检查报告\r\n状态快照（北京）：").Append(Beijing(CapturedAt)).Append("\r\n检查完成（北京）：").Append(Beijing(CompletedAt)).Append("\r\n").Append(Summary).Append("\r\n\r\n");
            foreach(var row in Rows)text.Append('[').Append(row.State).Append("] ").Append(row.Name).Append("\r\n").Append(row.Detail).Append("\r\n\r\n");
            return text.Append("报告仅包含状态、数量与结构检查结果，不包含聊天正文、凭据或原始缓存。\r\n这是单次运行快照，资源读数不能单独证明性能变差或内存泄漏。\r\n").ToString();
        }
    }
    internal void Save(string path)
    {
        string target=Path.GetFullPath(path),temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";bool created=false;
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){created=true;byte[] bytes=new UTF8Encoding(true).GetPreamble(),content=Encoding.UTF8.GetBytes(Text);stream.Write(bytes,0,bytes.Length);stream.Write(content,0,content.Length);stream.Flush(true);}
            if(File.Exists(target))File.Replace(temp,target,null);else File.Move(temp,target);
        }
        finally {if(created&&File.Exists(temp))File.Delete(temp);}
    }
}

internal sealed partial class BackupService
{
    private static string DiagnosticStamp(string path)
    {var info=new FileInfo(path);info.Refresh();return info.Exists?info.Length+":"+info.LastWriteTimeUtc.Ticks:"missing";}
    private Dictionary<string,byte[]> DiagnosticRead(out bool moving,out List<string> unreadable,Action afterRead)
    {
        var stamps=new Dictionary<string,string>();var bytes=new Dictionary<string,byte[]>();unreadable=new List<string>();moving=false;long total=0;
        foreach(string name in Names)
        {
            string path=Path.Combine(Root,name);
            try {stamps[name]=DiagnosticStamp(path);if(stamps[name]!="missing"){var value=Read(path);if(total+value.Length>134217728)throw new InvalidDataException("Diagnostic read limit");bytes[name]=value;total+=value.Length;}}
            catch(InvalidDataException){unreadable.Add(name);}catch(IOException){unreadable.Add(name);}catch(UnauthorizedAccessException){unreadable.Add(name);}
        }
        if(afterRead!=null)afterRead();
        foreach(var pair in stamps)
        {try{if(DiagnosticStamp(Path.Combine(Root,pair.Key))!=pair.Value)moving=true;}catch(IOException){moving=true;}catch(UnauthorizedAccessException){moving=true;}}
        return bytes;
    }
    private static void DiagnosticGroup(DiagnosticReport report,Dictionary<string,byte[]> data,string title,string[] names)
    {
        var group=new Dictionary<string,byte[]>();var missing=new List<string>();foreach(string name in names)if(data.ContainsKey(name))group[name]=data[name];else if(name!="usage-history.json.bak")missing.Add(name);
        if(group.Count==0){report.Add(title,DiagnosticLevel.Attention,"尚无可读取的文件。缺失记录不按零计算。\r\n"+String.Join("、",names));return;}
        try {DiagnosticSchema(group);Validate(group);report.Add(title,missing.Count==0?DiagnosticLevel.Pass:DiagnosticLevel.Attention,"已读取并核对结构："+String.Join("、",new List<string>(group.Keys).ToArray())+(missing.Count==0?"":"\r\n尚无文件："+String.Join("、",missing.ToArray())));}
        catch(ArgumentException){report.Add(title,DiagnosticLevel.Error,"文件结构未通过检查。原文件保持，先查看保存与备份，再按需要恢复有效副本。");}
        catch(InvalidOperationException){report.Add(title,DiagnosticLevel.Error,"文件结构未通过检查。原文件保持，先查看保存与备份，再按需要恢复有效副本。");}
        catch(InvalidDataException){report.Add(title,DiagnosticLevel.Error,"文件结构或缓存配对未通过检查。请等待下一次正常同步；持续出现时查看保存与备份。");}
        catch(IOException){report.Add(title,DiagnosticLevel.Error,"文件内容或缓存配对未通过检查。请等待下一次正常同步；持续出现时查看保存与备份。");}
    }
    private static void DiagnosticSchema(Dictionary<string,byte[]> data)
    {
        foreach(var item in data)
        {
            if(item.Key=="settings.ini")continue;
            object raw=Json().DeserializeObject(Text(item.Value));var fields=raw as Dictionary<string,object>;
            if(item.Key=="daily-refresh.json"||item.Key=="daily-refresh.json.bak")
            {if(fields==null||!fields.ContainsKey("Days")||!fields.ContainsKey("Approved")||!(fields["Days"] is Dictionary<string,object>)||!(fields["Approved"] is Dictionary<string,object>))throw new InvalidDataException();}
            if(item.Key=="token-history.json")
            {if(fields==null||!fields.ContainsKey("Points")||!(fields["Points"] is object[])||!fields.ContainsKey("Available")||!(fields["Available"] is bool)||!fields.ContainsKey("Partial")||!(fields["Partial"] is bool))throw new InvalidDataException();}
            if(item.Key=="usage-history.json"||item.Key=="usage-history.json.bak")RequiredRows(item.Value,new[]{"Time"});
            if(item.Key=="refresh-rates.json"&&fields==null)throw new InvalidDataException();
            if(item.Key=="usage-cache.json")
            {long at;if(fields==null||!fields.ContainsKey("QueriedAt")||!Int64.TryParse(Convert.ToString(fields["QueriedAt"],CultureInfo.InvariantCulture),out at)||at<=0||!fields.ContainsKey("FiveHour")||!fields.ContainsKey("Weekly"))throw new InvalidDataException();}
            if(item.Key=="deepseek-cache.json")
            {long at;decimal balance;if(fields==null||!fields.ContainsKey("ObservedAt")||!Int64.TryParse(Convert.ToString(fields["ObservedAt"],CultureInfo.InvariantCulture),out at)||at<=0||!fields.ContainsKey("Balance")||!Decimal.TryParse(Convert.ToString(fields["Balance"],CultureInfo.InvariantCulture),NumberStyles.Number,CultureInfo.InvariantCulture,out balance)||balance<0||!fields.ContainsKey("Currency")||String.IsNullOrWhiteSpace(fields["Currency"] as string))throw new InvalidDataException();}
        }
    }
    internal DiagnosticReport Diagnose(DiagnosticSnapshot snapshot,Action afterRead=null,Action<string> writeProbe=null)
    {
        var report=new DiagnosticReport {CapturedAt=snapshot.CapturedAt};foreach(var row in snapshot.Rows)report.Add(row.Name,row.Level,row.Detail);
        try
        {
            NoLinks(Root);bool moving;List<string> unreadable;var data=DiagnosticRead(out moving,out unreadable,afterRead);
            if(moving)data=DiagnosticRead(out moving,out unreadable,afterRead);
            if(moving||snapshot.DataInFlight)report.Add("本地文件检查",DiagnosticLevel.Attention,"运行数据正在同步或检查期间持续更新，本次暂缓结构核对。请同步结束后重新检查。");
            else
            {
                if(unreadable.Count>0)report.Add("文件读取权限",DiagnosticLevel.Attention,"文件被占用或暂时无法读取，请稍后重试："+String.Join("、",unreadable.ToArray()));
                // A locked file is not reclassified as missing or damaged by a group check.
                var blocked=new HashSet<string>(unreadable);
                string[][] groups={new[]{"token-history.json","token-history.json.scan.json"},new[]{"daily-refresh.json","daily-refresh.json.bak"},new[]{"deepseek-history.json","deepseek-history.json.bak"},new[]{"daily-trends.json","daily-trends.json.bak"},new[]{"refresh-rates.json","usage-cache.json","usage-history.json","usage-history.json.bak","deepseek-cache.json"}};
                string[] titles={"Token缓存与扫描配对","每日统计文件","余额历史及运行副本","长期趋势及运行副本","其他运行数据结构"};
                for(int i=0;i<groups.Length;i++){bool skip=false;foreach(string name in groups[i])if(blocked.Contains(name))skip=true;if(!skip)DiagnosticGroup(report,data,titles[i],groups[i]);}
                report.Add("设置文件",data.ContainsKey("settings.ini")?DiagnosticLevel.Pass:DiagnosticLevel.Attention,data.ContainsKey("settings.ini")?"设置文件可读取；报告不导出设置原文。":"设置文件尚无可读取记录。");
            }
            try
            {
                if(writeProbe!=null)writeProbe(Root);else DiagnosticWriteProbe(Root);
                report.Add("数据目录写入",DiagnosticLevel.Pass,"独立临时文件写入及清理成功："+Root);
            }
            catch(IOException){report.Add("数据目录写入",DiagnosticLevel.Error,"目录暂时不能完成写入或临时文件清理，请检查是否被占用及磁盘空间。");}
            catch(UnauthorizedAccessException){report.Add("数据目录写入",DiagnosticLevel.Error,"当前程序没有完成数据目录写入或清理所需的权限。");}
            try
            {
                var entries=Catalog();int candidates=0,unavailable=0;foreach(var entry in entries)if(entry.Candidate)candidates++;else unavailable++;
                report.Add("整套备份清单",entries.Count==0||unavailable>0?DiagnosticLevel.Attention:DiagnosticLevel.Pass,"共 "+entries.Count+" 份，清单可读取 "+candidates+" 份，不可选用 "+unavailable+" 份。\r\n"+BackupRoot+"\r\n这里只检查清单；完整文件校验请在备份列表选中后查看。");
            }
            catch(IOException){report.Add("整套备份清单",DiagnosticLevel.Attention,"备份目录暂时不能读取；当前运行数据保持。");}
            catch(InvalidDataException){report.Add("整套备份清单",DiagnosticLevel.Attention,"备份路径或清单不可用，请在备份列表查看。");}
            catch(UnauthorizedAccessException){report.Add("整套备份清单",DiagnosticLevel.Attention,"当前程序没有备份目录的读取权限。");}
        }
        catch(IOException){report.Add("本地文件检查",DiagnosticLevel.Attention,"文件路径或读取条件暂时不可用，检查未完成。");}
        catch(InvalidDataException){report.Add("本地文件检查",DiagnosticLevel.Attention,"文件路径或读取条件不符合检查要求，检查未完成。");}
        catch(UnauthorizedAccessException){report.Add("本地文件检查",DiagnosticLevel.Attention,"当前程序没有读取所需权限，检查未完成。");}
        report.CompletedAt=DateTimeOffset.UtcNow;return report;
    }
    private static void DiagnosticWriteProbe(string directory)
    {
        string path=Path.Combine(directory,".diagnostic-probe-"+Guid.NewGuid().ToString("N")+".tmp");bool created=false;
        try {using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){created=true;stream.WriteByte(0);stream.Flush(true);}}
        finally {if(created)File.Delete(path);}
    }
}

internal sealed class DiagnosticsDialog:Form
{
#if PORTABLE_PREVIEW
    internal static string ExportRoot { get { return PortablePreview.DataFile("diagnostics"); } }
#else
    internal const string ExportRoot=InstallationDefaults.DiagnosticDirectory;
#endif
    private readonly Func<DiagnosticSnapshot> capture;
    private readonly Func<DiagnosticSnapshot,DiagnosticReport> inspect;
    private readonly Label status=new Label();
    private readonly DataGridView table=new DataGridView();
    private readonly TextBox detail=new TextBox();
    private readonly Button run=new Button(),save=new Button();
    private readonly Font body=Typography.Dialog(9.5f);
    private readonly bool dark;
    private DiagnosticReport report;
    private bool busy,fitting;
    internal DiagnosticsDialog(Func<DiagnosticSnapshot> snapshot,Func<DiagnosticSnapshot,DiagnosticReport> check,bool night)
    {
        capture=snapshot;inspect=check;dark=night;Text="运行检查";AccessibleName=Text;Font=body;AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(740,550);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        status.Bounds=new Rectangle(20,15,700,40);status.Text="正在检查…";
        table.Bounds=new Rectangle(20,62,700,245);table.ReadOnly=true;table.AllowUserToAddRows=table.AllowUserToDeleteRows=table.AllowUserToResizeRows=false;table.MultiSelect=false;table.RowHeadersVisible=false;table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;table.BackgroundColor=BackColor;
        table.EnableHeadersVisualStyles=false;table.ColumnHeadersDefaultCellStyle.BackColor=dark?Color.FromArgb(40,52,70):Color.FromArgb(224,234,246);table.ColumnHeadersDefaultCellStyle.ForeColor=ForeColor;table.DefaultCellStyle.BackColor=BackColor;table.DefaultCellStyle.ForeColor=ForeColor;
        foreach(string name in new[]{"检查项目","结果","说明"}){table.Columns.Add(name,name);table.Columns[table.Columns.Count-1].SortMode=DataGridViewColumnSortMode.NotSortable;}
        table.Columns[0].Width=180;table.Columns[1].Width=75;table.Columns[2].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        detail.Bounds=new Rectangle(20,320,700,165);detail.Multiline=true;detail.ReadOnly=true;detail.ScrollBars=ScrollBars.Vertical;detail.BackColor=BackColor;detail.ForeColor=ForeColor;
        run.Text="重新检查";run.Bounds=new Rectangle(20,506,110,30);run.Click+=delegate{Run();};
        save.Text="保存报告…";save.Bounds=new Rectangle(142,506,120,30);save.Enabled=false;save.Click+=delegate{Export();};
        var close=new Button {Text="关闭",Bounds=new Rectangle(610,506,110,30),DialogResult=DialogResult.Cancel};CancelButton=close;
        Controls.AddRange(new Control[]{status,table,detail,run,save,close});table.SelectionChanged+=delegate{if(table.SelectedRows.Count==1){var row=table.SelectedRows[0].Tag as DiagnosticFinding;if(row!=null)detail.Text=row.Name+" · "+row.State+"\r\n\r\n"+row.Detail;}};Shown+=delegate{Run();};
    }
    private void Run()
    {
        if(busy)return;DiagnosticSnapshot snapshot;
        try{snapshot=capture();}catch{status.Text="无法读取当前状态，请稍后重新检查。";return;}
        busy=true;run.Enabled=save.Enabled=false;status.Text="正在检查本机记录…";
        ThreadPool.QueueUserWorkItem(delegate
        {
            DiagnosticReport result;
            try{result=inspect(snapshot);}catch{result=new DiagnosticReport {CapturedAt=snapshot.CapturedAt,CompletedAt=DateTimeOffset.UtcNow};result.Add("运行检查",DiagnosticLevel.Attention,"本次检查未完成，请稍后重试。报告未包含原始异常内容。");}
            if(IsDisposed||Disposing||!IsHandleCreated)return;
            try{BeginInvoke((MethodInvoker)delegate
            {
                if(IsDisposed||Disposing)return;report=result;busy=false;run.Enabled=save.Enabled=true;status.Text=report.Summary+"\r\n选择项目查看说明；可将全部结果保存到 D 盘。";table.Rows.Clear();
                int first=0;
                foreach(var row in report.Rows){int at=table.Rows.Add(row.Name,row.State,row.Detail.Replace("\r\n","；"));table.Rows[at].Tag=row;table.Rows[at].DefaultCellStyle.ForeColor=row.Level==DiagnosticLevel.Error?(dark?Color.FromArgb(255,137,145):Color.FromArgb(166,38,49)):row.Level==DiagnosticLevel.Attention?(dark?Color.FromArgb(244,194,91):Color.FromArgb(133,82,9)):ForeColor;if(row.Level>report.Rows[first].Level)first=at;}
                if(table.Rows.Count>0){table.ClearSelection();table.CurrentCell=table.Rows[first].Cells[0];table.Rows[first].Selected=true;}
            });}catch(InvalidOperationException){}
        });
    }
    private void Export()
    {
        if(report==null||busy)return;
        try
        {
            Directory.CreateDirectory(ExportRoot);
            using(var picker=new SaveFileDialog {Title="保存运行检查报告",Filter="文本报告|*.txt",DefaultExt="txt",InitialDirectory=ExportRoot,FileName="余量监控-运行检查-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")})
            {if(picker.ShowDialog(this)!=DialogResult.OK)return;report.Save(picker.FileName);detail.Text="报告已保存："+picker.FileName;}
        }
        catch(IOException){detail.Text="报告未保存，请检查文件是否被占用或选择其他位置。";}
        catch(UnauthorizedAccessException){detail.Text="无法写入这个位置，请选择有权限的文件夹。";}
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);if(fitting||detail.Top<=0||status.Width<=0)return;fitting=true;
        try {status.Height=Math.Max(status.Font.Height*2+8,TextRenderer.MeasureText(status.Text,status.Font,new Size(status.Width,Int32.MaxValue),TextFormatFlags.WordBreak).Height+4);table.Top=status.Bottom+8;table.Height=Math.Max(100,detail.Top-table.Top-12);}
        finally {fitting=false;}
    }
    protected override void Dispose(bool disposing){base.Dispose(disposing);if(disposing)body.Dispose();}
}
