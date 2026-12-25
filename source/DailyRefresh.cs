using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class DailyUse
{
    public long Seconds,Epoch;
    public double Drop;
    public int Samples;
    public Dictionary<string,DailyUse> OtherCurrencies;
}
internal sealed class DailyRefreshData
{
    public Dictionary<string,int> Approved=new Dictionary<string,int>();
    public Dictionary<string,Dictionary<string,DailyUse>> Days=new Dictionary<string,Dictionary<string,DailyUse>>();
    public string LastPromptDay="",LastPromptEvidence="",LastDecision="",LastDecisionAt="";
}
internal sealed class DailyCursor
{
    internal double Value;
    internal long At,Epoch;
}
internal sealed class RefreshSuggestion
{
    internal RefreshRate Rate;
    internal int Current,Proposed;
    internal DailyUse Use;
    internal bool Enough;
    internal int Days;
    internal string FirstDay="",LastDay="";
    internal string Consumption
    {
        get
        {
            if(Use==null)return "无有效记录，保留";
            string amount=Use.Drop.ToString(Rate.Percent?"0.##":"0.####",CultureInfo.InvariantCulture);
            return Use.Samples+" 个区间 · "+(Use.Seconds/3600.0).ToString("0.##",CultureInfo.InvariantCulture)+" 小时\r\n"+
                amount+(Rate.Percent?" 个百分点":Use.Epoch==2?" 美元":" 元")+" · "+Days+" 天"+(Enough?"":"（不足，保留）");
        }
    }
}
internal sealed class DailyRefreshProposal
{
    internal string Day;
    internal readonly List<RefreshSuggestion> Rows=new List<RefreshSuggestion>();
    internal bool HasChanges { get { foreach(var row in Rows)if(row.Current!=row.Proposed)return true;return false; } }
    internal string Basis
    {
        get
        {
            string first="",last="";
            foreach(var row in Rows)if(row.Use!=null)
            {
                if(first.Length==0||String.CompareOrdinal(row.FirstDay,first)<0)first=row.FirstDay;
                if(last.Length==0||String.CompareOrdinal(row.LastDay,last)>0)last=row.LastDay;
            }
            return first.Length==0?"暂无完整日期的有效记录":first+" 至 "+last+" 的累计有效记录";
        }
    }
    internal string Evidence
    {
        get
        {
            var text=new StringBuilder();
            foreach(var row in Rows)
            {
                text.Append(row.Rate.Name).Append(':').Append(row.Proposed).Append(':');
                if(row.Use!=null)text.Append(row.Use.Epoch).Append(',').Append(row.Use.Samples).Append(',').Append(row.Use.Seconds).Append(',').Append(row.Use.Drop.ToString("R",CultureInfo.InvariantCulture));
                text.Append(';');
            }
            return text.ToString();
        }
    }
}
internal sealed class DailyRefreshPolicy
{
    private readonly string file;
    private readonly RefreshRate[] rates;
    private readonly Dictionary<string,DailyCursor> cursors=new Dictionary<string,DailyCursor>();
    internal DailyRefreshData Data;
    internal string StorageError="";
    internal bool SavedInThisRun { get; private set; }
    internal DailyRefreshPolicy(string path,RefreshRate[] items)
    {
        file=path;rates=items;
        Data=Load(path)??Load(path+".bak");
        if(Data==null)
        {
            Data=new DailyRefreshData();
            foreach(var rate in rates)Data.Approved[rate.Name]=rate.Seconds;
            Data.LastDecision="保留迁移时的刷新间隔；仅在确认后应用每日建议";
            Data.LastDecisionAt=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }
        foreach(var rate in rates)
        {
            RefreshRate captured=rate;
            rate.Sampled=delegate(double value,long at,long epoch){Observe(captured,value,at,epoch);};
            rate.Paused=delegate {cursors.Remove(captured.Name);};
        }
    }
    private DailyRefreshData Load(string path)
    {
        try
        {
            var value=new JavaScriptSerializer {MaxJsonLength=Int32.MaxValue}.Deserialize<DailyRefreshData>(File.ReadAllText(path,Encoding.UTF8));
            if(value==null||value.Approved==null||value.Days==null)return null;
            foreach(var rate in rates)
            {
                int seconds;
                if(!value.Approved.TryGetValue(rate.Name,out seconds)||seconds<rate.Minimum||seconds>rate.Maximum)return null;
            }
            foreach(var day in value.Days)
            {
                DateTime parsed;
                if(!DateTime.TryParseExact(day.Key,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed)||day.Value==null||day.Value.Count>4)return null;
                foreach(var entry in day.Value)
                {
                    DailyUse use=entry.Value;
                    if(!ValidUse(use,false))return null;
                }
            }
            return value;
        }
        catch { return null; }
    }
    private static bool ValidUse(DailyUse use,bool nested)
    {
        if(use==null||use.Seconds<0||use.Seconds>86400||use.Samples<0||use.Epoch<0||Double.IsNaN(use.Drop)||Double.IsInfinity(use.Drop)||use.Drop<0)return false;
        if(use.OtherCurrencies!=null)
        {
            if(nested||use.OtherCurrencies.Count>2)return false;
            long seconds=use.Seconds;
            foreach(var entry in use.OtherCurrencies)
            {
                if(!ValidUse(entry.Value,true)||entry.Key!=entry.Value.Epoch.ToString(CultureInfo.InvariantCulture)||entry.Value.Epoch==use.Epoch)return false;
                seconds+=entry.Value.Seconds;
            }
            if(seconds>86400)return false;
        }
        return true;
    }
    private static DailyUse CopyUse(DailyUse use)
    {return new DailyUse {Seconds=use.Seconds,Drop=use.Drop,Samples=use.Samples,Epoch=use.Epoch};}
    private static DailyUse CurrencyUse(DailyUse use,long epoch)
    {
        if(use.Epoch==epoch)return use;
        DailyUse other;
        return use.OtherCurrencies!=null&&use.OtherCurrencies.TryGetValue(epoch.ToString(CultureInfo.InvariantCulture),out other)?other:null;
    }
    internal int Seconds(RefreshRate rate) {return Data.Approved[rate.Name];}
    internal static DateTime LocalDate(long at)
    {return new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero).AddSeconds(at).LocalDateTime.Date;}
    internal void Observe(RefreshRate rate,double value,long at,long epoch)
    {
        DailyCursor previous;
        if(cursors.TryGetValue(rate.Name,out previous))
        {
            if(at<=previous.At)return;
            long elapsed=at-previous.At;
            bool valid=elapsed<=rate.MaxGap && Math.Abs(epoch-previous.Epoch)<=(rate.Percent?5:0) && value<=previous.Value+0.00000001;
            if(valid && LocalDate(previous.At)==LocalDate(at))
            {
                string day=LocalDate(at).ToString("yyyy-MM-dd");
                Dictionary<string,DailyUse> book;
                if(!Data.Days.TryGetValue(day,out book))Data.Days[day]=book=new Dictionary<string,DailyUse>();
                DailyUse use;
                if(!book.TryGetValue(rate.Name,out use))book[rate.Name]=use=new DailyUse {Epoch=epoch};
                if(!rate.Percent&&use.Epoch!=epoch)
                {
                    if(use.OtherCurrencies==null)use.OtherCurrencies=new Dictionary<string,DailyUse>();
                    use.OtherCurrencies[use.Epoch.ToString(CultureInfo.InvariantCulture)]=CopyUse(use);
                    DailyUse next;
                    string key=epoch.ToString(CultureInfo.InvariantCulture);
                    if(!use.OtherCurrencies.TryGetValue(key,out next))next=new DailyUse {Epoch=epoch};
                    use.OtherCurrencies.Remove(key);
                    use.Seconds=next.Seconds;use.Drop=next.Drop;use.Samples=next.Samples;use.Epoch=epoch;
                }
                long totalSeconds=use.Seconds;
                if(use.OtherCurrencies!=null)foreach(var other in use.OtherCurrencies.Values)totalSeconds+=other.Seconds;
                if(totalSeconds+elapsed<=86400)
                {use.Seconds+=elapsed;use.Drop+=Math.Max(0,previous.Value-value);use.Samples++;}
            }
        }
        cursors[rate.Name]=new DailyCursor {Value=value,At=at,Epoch=epoch};
        // Daily summaries are the long-term sample pool. Do not expire valid history.
    }
    internal DailyRefreshProposal Proposal(DateTime today)
    {
        string day=today.Date.AddDays(-1).ToString("yyyy-MM-dd");
        var proposal=new DailyRefreshProposal {Day=day};
        foreach(var rate in rates)
        {
            var row=new RefreshSuggestion {Rate=rate,Current=Seconds(rate),Proposed=Seconds(rate)};
            long currency=rate.State.Have?rate.State.Epoch:0;
            if(!rate.Percent&&currency==0)
            {
                string latest="";
                foreach(var entry in Data.Days)
                {
                    DailyUse money;
                    if(String.CompareOrdinal(entry.Key,day)<=0&&String.CompareOrdinal(entry.Key,latest)>0&&entry.Value.TryGetValue(rate.Name,out money))
                    {currency=money.Epoch;latest=entry.Key;}
                }
            }
            foreach(var entry in Data.Days)
            {
                DailyUse part;
                if(String.CompareOrdinal(entry.Key,day)>0||!entry.Value.TryGetValue(rate.Name,out part))continue;
                if(!rate.Percent)part=CurrencyUse(part,currency);
                if(part==null||part.Samples==0)continue;
                if(row.Use==null)row.Use=new DailyUse {Epoch=rate.Percent?0:currency};
                row.Use.Seconds+=part.Seconds;row.Use.Drop+=part.Drop;row.Use.Samples+=part.Samples;row.Days++;
                if(row.FirstDay.Length==0||String.CompareOrdinal(entry.Key,row.FirstDay)<0)row.FirstDay=entry.Key;
                if(row.LastDay.Length==0||String.CompareOrdinal(entry.Key,row.LastDay)>0)row.LastDay=entry.Key;
            }
            DailyUse use=row.Use;
            row.Enough=use!=null&&use.Samples>=3&&use.Seconds>=(rate==rates[0]?3600:600);
            if(row.Enough)
            {
                double target=use.Drop>0.00000001?use.Seconds*rate.Unit/(2*use.Drop):Math.Max(row.Current,use.Seconds/2.0);
                int step=rate==rates[0]?60:5;
                int cap=rate.Maximum;
                // Low-level protection is a suggestion too, never an unconfirmed change.
                if(rate.Percent && rate.State.Have && rate.State.LastValue>0 && rate.State.LastValue<=20)
                {
                    if(rate==rates[0])cap=Math.Min(cap,rate.State.LastValue<=5?300:900);
                    if(rate==rates[1])cap=Math.Min(cap,rate.State.LastValue<=5?15:60);
                    if(rate==rates[2])cap=Math.Min(cap,rate.State.LastValue<=5?30:120);
                }
                row.Proposed=(int)Math.Max(rate.Minimum,Math.Min(cap,Math.Ceiling(target/step)*step));
            }
            proposal.Rows.Add(row);
        }
        return proposal;
    }
    internal bool ShouldPrompt(DateTime today,DailyRefreshProposal proposal)
    {return proposal.Day==today.Date.AddDays(-1).ToString("yyyy-MM-dd")&&proposal.HasChanges&&Data.LastPromptDay!=today.ToString("yyyy-MM-dd")&&Data.LastPromptEvidence!=proposal.Evidence;}
    internal bool MarkPrompted(DateTime today)
    {
        string previousDay=Data.LastPromptDay,previousEvidence=Data.LastPromptEvidence;
        Data.LastPromptDay=today.ToString("yyyy-MM-dd");Data.LastPromptEvidence=Proposal(today).Evidence;
        if(Save())return true;
        Data.LastPromptDay=previousDay;Data.LastPromptEvidence=previousEvidence;return false;
    }
    internal bool Decide(DailyRefreshProposal proposal,bool apply,DateTime today)
    {
        if(apply)
        {
            if(proposal.Day!=today.Date.AddDays(-1).ToString("yyyy-MM-dd"))return false;
            foreach(var row in proposal.Rows)
                if(row.Current!=Seconds(row.Rate)||row.Proposed<row.Rate.Minimum||row.Proposed>row.Rate.Maximum)return false;
        }
        var previous=new Dictionary<string,int>(Data.Approved);
        string previousDay=Data.LastPromptDay,previousEvidence=Data.LastPromptEvidence,previousDecision=Data.LastDecision,previousAt=Data.LastDecisionAt;
        if(apply)foreach(var row in proposal.Rows)Data.Approved[row.Rate.Name]=row.Proposed;
        if(proposal.Day==today.Date.AddDays(-1).ToString("yyyy-MM-dd"))
        {Data.LastPromptDay=today.ToString("yyyy-MM-dd");Data.LastPromptEvidence=proposal.Evidence;}
        Data.LastDecision=(apply?"已确认应用":"保持原间隔")+"（依据 "+proposal.Basis+"）";
        Data.LastDecisionAt=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        if(Save())return true;
        Data.Approved=previous;
        Data.LastPromptDay=previousDay;Data.LastPromptEvidence=previousEvidence;Data.LastDecision=previousDecision;Data.LastDecisionAt=previousAt;
        return false;
    }
    private string lastSaved;
    private DateTime lastWrite;
    internal bool Save()
    {
        try
        {
            string temporary=file+".tmp";
            string data=new JavaScriptSerializer {MaxJsonLength=Int32.MaxValue}.Serialize(Data);
            if(StorageError.Length==0&&lastSaved==data&&File.Exists(file)&&File.GetLastWriteTimeUtc(file)==lastWrite)return true;
            File.WriteAllText(temporary,data,Encoding.UTF8);
            if(File.Exists(file))File.Replace(temporary,file,file+".bak");else File.Move(temporary,file);
            lastWrite=File.GetLastWriteTimeUtc(file);lastSaved=data;
            StorageError="";SavedInThisRun=true;return true;
        }
        catch(IOException){StorageError="每日刷新记录保存失败，保持原间隔";return false;}
        catch(UnauthorizedAccessException){StorageError="每日刷新记录无法写入，保持原间隔";return false;}
    }
    internal string Report()
    {
        var text=new StringBuilder("规则：长期保留每日有效统计，累计完整日期的有效时间和下降量生成建议；未使用日期不补零。弹窗确认后才应用，关闭或保持均不修改。\r\n");
        foreach(var rate in rates)text.Append(rate.Name).Append(" 当前固定间隔：").Append(AdaptiveRefresh.Duration(Seconds(rate))).Append("（").Append(Seconds(rate)).Append("秒）\r\n");
        var proposal=Proposal(DateTime.Today);
        text.Append("统计依据：").Append(proposal.Basis).Append("（统计截至 ").Append(proposal.Day).Append("）\r\n");
        foreach(var row in proposal.Rows)text.Append(row.Rate.Name).Append(" 样本：").Append(row.Consumption.Replace("\r\n","；")).Append("；建议 ").Append(AdaptiveRefresh.Duration(row.Proposed)).Append("\r\n");
        text.Append(proposal.HasChanges?(Data.LastPromptDay==DateTime.Today.ToString("yyyy-MM-dd")?"今日已提醒，可右键重新查看":Data.LastPromptEvidence==proposal.Evidence?"样本与建议未变化，不重复自动提醒":"有累计样本建议，等待确认"):"无变化建议或累计有效数据不足").Append("\r\n");
        text.Append("最近操作：").Append(Data.LastDecisionAt).Append(" ").Append(Data.LastDecision);
        if(StorageError.Length>0)text.Append("\r\n").Append(StorageError);
        return text.ToString();
    }
}
internal sealed class DailyRefreshPrompt : Form
{
    private readonly Font bodyFont=Typography.Dialog(10f);
    internal readonly Button ApplyButton=new Button { Text="应用建议",DialogResult=DialogResult.OK,AutoSize=true,Padding=new Padding(14,5,14,5) };
    internal readonly Button KeepButton=new Button { Text="保持原间隔",DialogResult=DialogResult.Cancel,AutoSize=true,Padding=new Padding(14,5,14,5) };
    internal DailyRefreshPrompt(DailyRefreshProposal proposal)
    {
        Text="每日刷新间隔建议";Font=bodyFont;AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(780,490);MinimumSize=new Size(780,490);
        StartPosition=FormStartPosition.CenterScreen;FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
        BackColor=Color.FromArgb(24,29,35);ForeColor=Color.FromArgb(237,241,245);
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(24,18,24,18)};
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,52));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,69));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
        layout.Controls.Add(new Label {Text="按累计有效样本建议刷新间隔",Dock=DockStyle.Fill,AutoSize=false,Font=Typography.Dialog(15.5f,true)},0,0);
        layout.Controls.Add(new Label {Text="依据 "+proposal.Basis+"，不计未使用日期。\r\n点击“应用建议”后才会修改；关闭此窗口将继续使用原间隔。",Dock=DockStyle.Fill},0,1);
        var table=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=4,RowCount=1+proposal.Rows.Count,CellBorderStyle=TableLayoutPanelCellBorderStyle.Single,Padding=new Padding(0)};
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,128));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,95));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,95));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<table.RowCount;i++)table.RowStyles.Add(new RowStyle(SizeType.Percent,100f/table.RowCount));
        string[] heads={"显示项目","当前间隔","建议间隔","累计有效样本与消耗"};
        for(int c=0;c<4;c++)AddCell(table,heads[c],c,0,true);
        for(int i=0;i<proposal.Rows.Count;i++)
        {
            var row=proposal.Rows[i];AddCell(table,row.Rate.Name,0,i+1,false);
            AddCell(table,AdaptiveRefresh.Duration(row.Current),1,i+1,false);
            AddCell(table,AdaptiveRefresh.Duration(row.Proposed),2,i+1,row.Current!=row.Proposed);
            AddCell(table,row.Consumption,3,i+1,false);
        }
        layout.Controls.Add(table,0,2);
        layout.Controls.Add(new Label {Text="按累计有效时间 ÷ 累计下降量，估算一个显示单位所需时间的一半。\r\n长期保留日统计；断线、充值、重置不计入，余额按币种分开。\r\nCodex 两项共用查询，采用较短间隔；样本与建议未变不重复提醒。",Dock=DockStyle.Fill,Padding=new Padding(0,9,0,0),ForeColor=Color.FromArgb(177,189,203)},0,3);
        var buttons=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
        ApplyButton.Enabled=proposal.HasChanges;
        ApplyButton.BackColor=Color.FromArgb(29,118,98);ApplyButton.ForeColor=Color.White;ApplyButton.FlatStyle=FlatStyle.Flat;
        KeepButton.BackColor=Color.FromArgb(47,56,66);KeepButton.ForeColor=ForeColor;KeepButton.FlatStyle=FlatStyle.Flat;
        buttons.Controls.Add(ApplyButton);buttons.Controls.Add(KeepButton);
        layout.Controls.Add(buttons,0,4);Controls.Add(layout);
        CancelButton=KeepButton;ActiveControl=KeepButton;
    }
    private void AddCell(TableLayoutPanel table,string text,int x,int y,bool strong)
    {
        table.Controls.Add(new Label {Text=text,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(8,0,2,0),AutoEllipsis=true,
            ForeColor=strong?Color.FromArgb(88,216,177):ForeColor},x,y);
    }
    protected override void Dispose(bool disposing)
    {
        Font heading=null;
        if(disposing&&Controls.Count>0)
        {
            var layout=Controls[0] as TableLayoutPanel;
            if(layout!=null&&layout.Controls.Count>0)heading=layout.Controls[0].Font;
        }
        base.Dispose(disposing);
        if(disposing){if(heading!=null&&heading!=bodyFont)heading.Dispose();bodyFont.Dispose();}
    }
}
