using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed class StorageStatusItem
{
    internal string Name,Read,Save,Backup;
    internal bool Warning;
}

internal sealed class StorageToolsDialog:Form
{
    private readonly Label[] statuses=new Label[3];
    private readonly Label feedback=new Label();
    private readonly Timer timer=new Timer {Interval=1000};
    private readonly Func<StorageStatusItem[]> read;
    private readonly Font body=Typography.Dialog(9.5f),heading=Typography.Dialog(11,true);
    private readonly Color normal,warning;
    private string selected;
    internal StorageToolsDialog(Func<StorageStatusItem[]> status,Func<string> create,Action<string,string> restore,BackupService backups,bool dark,Action rollback=null)
    {
        read=status;Text="保存与备份";AccessibleName=Text;Font=body;AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;ClientSize=new Size(650,470);
        BackColor=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254);ForeColor=normal=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);warning=dark?Color.FromArgb(244,194,91):Color.FromArgb(133,82,9);
        Controls.Add(new Label {Text="读取、保存和备份分别显示；备份保存在 D 盘。",Bounds=new Rectangle(20,15,610,25)});
        for(int i=0;i<3;i++)
        {
            int y=48+i*96;var panel=new Panel {Bounds=new Rectangle(20,y,610,88),BackColor=dark?Color.FromArgb(33,43,59):Color.FromArgb(235,241,250)};Controls.Add(panel);
            statuses[i]=new Label {Bounds=new Rectangle(12,8,586,74)};panel.Controls.Add(statuses[i]);
        }
        var make=new Button {Text="立即备份",Bounds=new Rectangle(20,347,110,30)};
        var browse=new Button {Text="备份列表…",Bounds=new Rectangle(142,347,110,30)};
        var apply=new Button {Text="恢复所选备份…",Bounds=new Rectangle(264,347,140,30),Enabled=false};
        var close=new Button {Text="关闭",Bounds=new Rectangle(530,347,100,30),DialogResult=DialogResult.Cancel};CancelButton=close;
        feedback.Bounds=new Rectangle(20,390,610,64);feedback.AutoEllipsis=true;feedback.Text="恢复前会核对备份内容，并自动保留当前数据。";
        if(rollback!=null)
        {
            var version = new Button { Text="回退程序…", Bounds=new Rectangle(416,347,103,30) };
            version.Click+=delegate
            {
                try { rollback(); }
                catch(IOException) { feedback.Text="无法打开程序回退工具，请检查工具是否安装。"; }
                catch(System.ComponentModel.Win32Exception) { feedback.Text="无法启动程序回退工具，请从项目目录重新打开。"; }
            };
            Controls.Add(version);
        }
        make.Click+=delegate
        {
            try {selected=create();feedback.Text="备份完成："+selected;apply.Enabled=true;}
            catch(Exception e){feedback.Text="备份未完成："+e.Message;}
        };
        browse.Click+=delegate
        {
            using(var chooser=new BackupListDialog(backups,dark))
            {if(chooser.ShowDialog(this)!=DialogResult.OK)return;selected=chooser.SelectedPath;var manifest=chooser.SelectedManifest;feedback.Text="已选备份："+manifest.CreatedAt+"\r\n累计 "+manifest.DailyDates+" 天 · 趋势 "+manifest.TrendRows+" 条 · Token "+manifest.TokenRecords+" 条";apply.Enabled=true;}
        };
        apply.Click+=delegate
        {
            try
            {
                var manifest=backups.Inspect(selected);
                if(MessageBox.Show(this,manifest.Summary+"\r\n\r\n恢复将替换设置和历史，保留当前程序版本并重新启动。恢复前自动备份当前数据。是否继续？","确认恢复",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                restore(selected,manifest.ManifestHash);DialogResult=DialogResult.OK;Close();
            }
            catch(Exception e){feedback.Text="恢复未启动："+e.Message;}
        };
        Controls.AddRange(new Control[]{make,browse,apply,close,feedback});timer.Tick+=delegate{UpdateStatus();};Shown+=delegate{UpdateStatus();timer.Start();};UpdateStatus();
    }
    private void UpdateStatus()
    {
        var rows=read();for(int i=0;i<3&&i<rows.Length;i++){var row=rows[i];statuses[i].Text=row.Name+" · "+row.Read+"\r\n保存："+row.Save+"\r\n备份："+row.Backup;statuses[i].ForeColor=row.Warning?warning:normal;}
    }
    protected override void Dispose(bool disposing){if(disposing){timer.Stop();timer.Dispose();}base.Dispose(disposing);if(disposing){body.Dispose();heading.Dispose();}}
}
