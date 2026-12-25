using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class IncidentHistoryDialog : Form
{
    private readonly IncidentHistory history;
    private readonly Label summary = new Label();
    private readonly DataGridView table = new DataGridView();
    private readonly TextBox detail = new TextBox();
    private readonly Timer timer = new Timer { Interval = 1000 };
    private readonly Font body = Typography.Dialog(9.5f);
    private int shownRevision = -1;

    internal IncidentHistoryDialog(IncidentHistory history, bool dark)
    {
        this.history = history;
        Text = AccessibleName = "异常记录";
        Font = body;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(770, 470);
        BackColor = dark ? Color.FromArgb(24, 30, 42) : Color.FromArgb(248, 250, 254);
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(28, 43, 63);

        summary.Bounds = new Rectangle(20, 16, 730, 48);
        table.Bounds = new Rectangle(20, 70, 730, 245);
        table.ReadOnly = true;
        table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
        table.MultiSelect = table.RowHeadersVisible = false;
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        table.BackgroundColor = BackColor;
        table.EnableHeadersVisualStyles = false;
        table.ColumnHeadersDefaultCellStyle.BackColor = dark ? Color.FromArgb(40, 52, 70) : Color.FromArgb(224, 234, 246);
        table.ColumnHeadersDefaultCellStyle.ForeColor = ForeColor;
        table.DefaultCellStyle.BackColor = BackColor;
        table.DefaultCellStyle.ForeColor = ForeColor;
        foreach (string name in new[] { "来源", "状态", "首次异常（北京）", "恢复时间（北京）" })
        {
            int index = table.Columns.Add(name, name);
            table.Columns[index].SortMode = DataGridViewColumnSortMode.NotSortable;
            table.Columns[index].FillWeight = index == 0 ? 85 : index == 1 ? 55 : 130;
        }
        detail.Bounds = new Rectangle(20, 325, 730, 86);
        detail.ReadOnly = detail.Multiline = true;
        detail.ScrollBars = ScrollBars.Vertical;
        detail.BackColor = BackColor;
        detail.ForeColor = ForeColor;
        var close = new Button { Text = "关闭", Bounds = new Rectangle(645, 425, 105, 30), DialogResult = DialogResult.Cancel };
        CancelButton = close;
        Controls.AddRange(new Control[] { summary, table, detail, close });
        table.SelectionChanged += delegate { ShowDetail(); };
        timer.Tick += delegate { RefreshRows(); };
        Shown += delegate { RefreshRows(); timer.Start(); };
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (shownRevision == history.Revision) return;
        shownRevision = history.Revision;
        var selected = Current();
        var records = history.Latest();
        int top = table.FirstDisplayedScrollingRowIndex;
        var anchor = top >= 0 ? table.Rows[top].Tag as IncidentRecord : null;
        int selection = 0, scroll = -1;
        table.Rows.Clear();
        foreach (var item in records)
        {
            int row = table.Rows.Add(IncidentHistory.Title(item.Kind), history.State(item),
                IncidentHistory.Beijing(item.Started), IncidentHistory.Beijing(item.Recovered));
            table.Rows[row].Tag = item;
            if (Object.ReferenceEquals(item, selected)) selection = row;
            if (Object.ReferenceEquals(item, anchor)) scroll = row;
        }
        if (records.Count > 0)
        {
            table.CurrentCell = table.Rows[selection].Cells[0];
            if (scroll >= 0) table.FirstDisplayedScrollingRowIndex = scroll;
        }
        summary.Text = records.Count == 0 ? "暂无异常记录。" : "共 " + records.Count + " 条。待恢复和待复核的事件排在前面。";
        if (history.Notice.Length > 0) summary.Text += "\r\n" + history.Notice;
        ShowDetail();
    }

    private IncidentRecord Current()
    {
        return table.SelectedRows.Count == 1 ? table.SelectedRows[0].Tag as IncidentRecord : null;
    }

    private void ShowDetail()
    {
        var item = Current();
        if (item == null)
        {
            detail.Text = table.Rows.Count == 0 ? "刷新或保存报告异常时，组件会自动记录。" : "";
            return;
        }
        detail.Text = IncidentHistory.Reason(item.Kind) + "\r\n最近一次记录（北京）：" +
            IncidentHistory.Beijing(item.LastFailed) + "   ·   记录次数：" + item.Failures +
            (history.State(item) == "待复核" ? "\r\n等待该来源下一次实际检查确认状态。" : "");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Stop(); timer.Dispose(); }
        base.Dispose(disposing);
        if (disposing) body.Dispose();
    }
}
