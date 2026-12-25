using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal sealed class BackupCatalogEntry
{
    internal string Path,Kind,Error;
    internal BackupManifest Manifest;
    internal DateTimeOffset Created;
    internal bool Candidate {get{return Manifest!=null&&Manifest.DataValid&&String.IsNullOrEmpty(Error);}}
    internal string State {get{return !String.IsNullOrEmpty(Error)?"不可用":!Manifest.DataValid?"仅原始副本":"待核对";}}
}
internal sealed partial class BackupService
{
    internal BackupCatalogEntry Describe(string directory)
    {
        string name=System.IO.Path.GetFileName(directory);
        var entry=new BackupCatalogEntry {Path=Path.GetFullPath(directory),Kind=name.StartsWith("before-restore-",StringComparison.Ordinal)?"恢复前副本":name.StartsWith("backup-",StringComparison.Ordinal)?"手动备份":"其他位置"};
        try
        {
            string file=System.IO.Path.Combine(entry.Path,"manifest.json");NoLinks(file);
            if(new FileInfo(file).Length>262144)throw new InvalidDataException("备份清单过大");
            string text=Text(Read(file));var fields=Json().DeserializeObject(text) as Dictionary<string,object>;
            if(fields==null||!fields.ContainsKey("Format")||!fields.ContainsKey("DataValid")||!fields.ContainsKey("Files")||!fields.ContainsKey("CreatedAt"))throw new InvalidDataException("清单缺少必要字段");
            var manifest=Json().Deserialize<BackupManifest>(text);DateTimeOffset created;
            if(manifest==null||manifest.Format!=1||manifest.Files==null||manifest.Files.Count>Names.Length||(manifest.DataValid&&manifest.Files.Count==0)||!DateTimeOffset.TryParse(manifest.CreatedAt,out created))throw new InvalidDataException("备份清单无效");
            foreach(var pair in manifest.Files)if(Array.IndexOf(Names,pair.Key)<0||pair.Value==null||pair.Value.Bytes<0||pair.Value.Sha256==null||pair.Value.Sha256.Length!=64)throw new InvalidDataException("备份清单包含无效文件");
            entry.Manifest=manifest;entry.Created=created;
        }
        catch(IOException e){entry.Error=e.Message;}catch(UnauthorizedAccessException e){entry.Error=e.Message;}
        catch(ArgumentException e){entry.Error=e.Message;}catch(InvalidOperationException e){entry.Error=e.Message;}
        return entry;
    }
    internal List<BackupCatalogEntry> Catalog()
    {
        var entries=new List<BackupCatalogEntry>();NoLinks(BackupRoot);
        if(!Directory.Exists(BackupRoot))return entries;
        foreach(string directory in Directory.GetDirectories(BackupRoot))
        {string name=System.IO.Path.GetFileName(directory);if(name.StartsWith("backup-",StringComparison.Ordinal)||name.StartsWith("before-restore-",StringComparison.Ordinal))entries.Add(Describe(directory));}
        entries.Sort(delegate(BackupCatalogEntry a,BackupCatalogEntry b){int order=b.Created.CompareTo(a.Created);return order!=0?order:String.CompareOrdinal(a.Path,b.Path);});return entries;
    }
}

internal sealed class BackupListDialog:Form
{
    private sealed class BackupRowOrder:IComparer
    {public int Compare(object x,object y){var a=(BackupCatalogEntry)((DataGridViewRow)x).Tag;var b=(BackupCatalogEntry)((DataGridViewRow)y).Tag;int order=b.Created.CompareTo(a.Created);return order!=0?order:String.CompareOrdinal(a.Path,b.Path);}}
    private readonly BackupService backups;
    private readonly Func<string,BackupManifest> inspect;
    private readonly DataGridView table=new DataGridView();
    private readonly TextBox preview=new TextBox();
    private readonly Label status=new Label();
    private readonly Button refresh=new Button(),browse=new Button(),use=new Button();
    private readonly Font body=Typography.Dialog(9.5f);
    private readonly Color normal,warning;
    private bool loading,verifying,filling;
    private int verifyVersion;
    internal string SelectedPath {get;private set;}
    internal BackupManifest SelectedManifest {get;private set;}
    internal BackupListDialog(BackupService service,bool dark,Func<string,BackupManifest> verifier=null)
    {
        backups=service;inspect=verifier??service.Inspect;Text="备份列表";AccessibleName=Text;Font=body;AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(760,555);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);ForeColor=normal=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);warning=dark?Color.FromArgb(244,194,91):Color.FromArgb(133,82,9);
        Controls.Add(new Label {Text="按备份时间排序；选中后核对完整性，确认恢复前保留现有数据。",Bounds=new Rectangle(20,15,720,25)});
        table.Bounds=new Rectangle(20,45,720,220);table.ReadOnly=true;table.AllowUserToAddRows=table.AllowUserToDeleteRows=table.AllowUserToResizeRows=false;table.MultiSelect=false;table.RowHeadersVisible=false;table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        table.BackgroundColor=BackColor;table.EnableHeadersVisualStyles=false;table.ColumnHeadersDefaultCellStyle.BackColor=dark?Color.FromArgb(40,52,70):Color.FromArgb(224,234,246);table.ColumnHeadersDefaultCellStyle.ForeColor=ForeColor;table.DefaultCellStyle.BackColor=BackColor;table.DefaultCellStyle.ForeColor=ForeColor;
        foreach(string title in new[]{"备份时间","类型","累计日期","Token记录","核对状态"})table.Columns.Add(title,title);
        foreach(DataGridViewColumn column in table.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;
        table.Columns[0].Width=190;table.Columns[1].Width=125;table.Columns[2].Width=120;table.Columns[3].Width=130;table.Columns[4].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        status.Bounds=new Rectangle(20,274,720,25);status.Text="正在读取备份列表…";
        preview.Bounds=new Rectangle(20,303,720,190);preview.Multiline=true;preview.ReadOnly=true;preview.ScrollBars=ScrollBars.Vertical;preview.BackColor=BackColor;preview.ForeColor=ForeColor;
        refresh.Text="刷新列表";refresh.Bounds=new Rectangle(20,509,100,30);refresh.Click+=delegate{LoadCatalog();};
        browse.Text="其他位置…";browse.Bounds=new Rectangle(132,509,110,30);browse.Click+=delegate{using(var picker=new FolderBrowserDialog {Description="选择一份余量监控备份",SelectedPath=backups.BackupRoot})if(picker.ShowDialog(this)==DialogResult.OK)SelectExternal(picker.SelectedPath);};
        use.Text="使用此备份";use.Bounds=new Rectangle(476,509,130,30);use.Enabled=false;use.Click+=delegate{if(SelectedManifest!=null&&SelectedPath!=null){DialogResult=DialogResult.OK;Close();}};
        var cancel=new Button {Text="取消",Bounds=new Rectangle(620,509,120,30),DialogResult=DialogResult.Cancel};CancelButton=cancel;
        Controls.AddRange(new Control[]{table,status,preview,refresh,browse,use,cancel});table.SelectionChanged+=delegate{if(!filling)VerifySelected(true);};Shown+=delegate{LoadCatalog();};
    }
    private void Post(Action action)
    {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke((MethodInvoker)delegate{if(!IsDisposed&&!Disposing)action();});}catch(InvalidOperationException){}
    }
    private BackupCatalogEntry Current {get{return table.SelectedRows.Count==1?table.SelectedRows[0].Tag as BackupCatalogEntry:null;}}
    private void LoadCatalog()
    {
        if(loading)return;loading=true;refresh.Enabled=browse.Enabled=false;use.Enabled=false;SelectedPath=null;SelectedManifest=null;verifyVersion++;
        string previous=Current==null?null:Current.Path;status.Text="正在读取备份列表…";
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<BackupCatalogEntry> entries=null;string error=null;
            try{entries=backups.Catalog();}catch(Exception e){error=e.Message;}
            Post(delegate
            {
                filling=true;table.Rows.Clear();if(entries!=null)foreach(var entry in entries)Add(entry);
                table.ClearSelection();table.CurrentCell=null;
                if(table.Rows.Count>0){DataGridViewRow selected=table.Rows[0];foreach(DataGridViewRow row in table.Rows)if(((BackupCatalogEntry)row.Tag).Path==previous)selected=row;table.CurrentCell=selected.Cells[0];selected.Selected=true;}
                filling=false;loading=false;refresh.Enabled=browse.Enabled=true;
                status.Text=error!=null?"无法读取列表："+error:entries.Count==0?"暂无备份，可先在上一个窗口创建。":"共 "+entries.Count+" 份；选中后核对文件。";
                if(table.Rows.Count==0){preview.Text=error??backups.BackupRoot;return;}VerifySelected(true);
            });
        });
    }
    private void Add(BackupCatalogEntry entry)
    {
        int row=table.Rows.Add(Values(entry));table.Rows[row].Tag=entry;
    }
    private static object[] Values(BackupCatalogEntry entry)
    {var m=entry.Manifest;return new object[]{m==null?"时间未知":entry.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),entry.Kind,m==null?"—":m.DailyDates+" 天",m==null?"—":m.TokenRecords.ToString("N0"),entry.State};}
    internal void SelectExternal(string path)
    {
        filling=true;var entry=backups.Describe(path);DataGridViewRow selected=null;
        foreach(DataGridViewRow row in table.Rows)if(String.Equals(((BackupCatalogEntry)row.Tag).Path,entry.Path,StringComparison.OrdinalIgnoreCase)){row.Tag=entry;row.SetValues(Values(entry));selected=row;break;}
        if(selected==null){Add(entry);selected=table.Rows[table.Rows.Count-1];}
        table.Sort(new BackupRowOrder());
        table.ClearSelection();table.CurrentCell=selected.Cells[0];selected.Selected=true;filling=false;VerifySelected(true);
    }
    private void VerifySelected(bool changed)
    {
        if(changed)verifyVersion++;
        SelectedPath=null;SelectedManifest=null;use.Enabled=false;
        var entry=Current;if(entry==null)return;
        preview.Text=(entry.Manifest==null?"":entry.Manifest.Summary+"\r\n\r\n")+"位置："+entry.Path;
        status.ForeColor=normal;
        if(!entry.Candidate){status.Text=String.IsNullOrEmpty(entry.Error)?"仅保留原始文件，不能作为有效备份恢复。":"此备份不可用，原因见下方。";if(!String.IsNullOrEmpty(entry.Error))preview.Text+="\r\n\r\n原因："+entry.Error;status.ForeColor=warning;return;}
        status.Text="正在核对所选备份…";if(verifying)return;verifying=true;int request=verifyVersion;
        ThreadPool.QueueUserWorkItem(delegate
        {
            BackupManifest manifest=null;string error=null;try{manifest=inspect(entry.Path);}catch(Exception e){error=e.Message;}
            Post(delegate
            {
                verifying=false;if(request!=verifyVersion){VerifySelected(false);return;}
                if(Current!=entry)return;
                foreach(DataGridViewRow row in table.Rows)if(row.Tag==entry)row.Cells[4].Value=error==null?"完整有效":"核对失败";
                status.Text=error==null?"核对通过。使用后仍需在上一个窗口确认恢复。":"核对失败，原因见下方。";status.ForeColor=error==null?normal:warning;if(error!=null)preview.Text+="\r\n\r\n原因："+error;
                if(error==null){SelectedPath=entry.Path;SelectedManifest=manifest;preview.Text=manifest.Summary+"\r\n\r\n位置："+entry.Path;use.Enabled=true;}
            });
        });
    }
    protected override void Dispose(bool disposing){base.Dispose(disposing);if(disposing)body.Dispose();}
}
