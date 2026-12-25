using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

internal static class TrendExport
{
    internal static string CsvCell(string text)
    {
        string value=text??"",trimmed=value.TrimStart();
        if(trimmed.Length>0&&"=+-@".IndexOf(trimmed[0])>=0)value="'"+value;
        return "\""+value.Replace("\"","\"\"")+"\"";
    }
    internal static void Csv(string path,List<TrendDay> rows,string source,string currency,int days,long now)
    {
        var text=new StringBuilder("日期,来源,币种,总量,输入,其中缓存,输出,记录数,观测秒数,记录情况,范围开始(北京),范围结束(北京)\r\n");
        long first=DeepSeekHistory.DayStart(now)-(days-1)*86400L;
        for(int i=0;i<days;i++)
        {
            string date=DockDrawing.BeijingTime(first+i*86400L).ToString("yyyy-MM-dd"),number="";
            var row=rows.Find(delegate(TrendDay d){return d.Date==date;});
            if(row!=null)number=row.Total.ToString(CultureInfo.InvariantCulture);
            string[] values={date,source,currency,number,row==null||source!="Codex"?"":row.Input.ToString(CultureInfo.InvariantCulture),row==null||source!="Codex"?"":row.Cached.ToString(CultureInfo.InvariantCulture),row==null||source!="Codex"?"":row.Output.ToString(CultureInfo.InvariantCulture),row==null?"":row.Records.ToString(CultureInfo.InvariantCulture),row==null?"":row.ObservedSeconds.ToString(CultureInfo.InvariantCulture),TrendDisplay.State(row),row==null?"":DockDrawing.BeijingTime(row.From).ToString("yyyy-MM-dd HH:mm:ss"),row==null?"":DockDrawing.BeijingTime(row.Until).ToString("yyyy-MM-dd HH:mm:ss")};
            for(int c=0;c<values.Length;c++){if(c>0)text.Append(',');text.Append(CsvCell(values[c]));}text.Append("\r\n");
        }
        File.WriteAllText(path,text.ToString(),new UTF8Encoding(true));
    }
    internal static void Image(string path,List<TrendDay> rows,string source,string currency,int days,long now,bool dark)
    {
        Color background=dark?Color.FromArgb(24,30,42):Color.FromArgb(248,250,254),foreground=dark?Color.WhiteSmoke:Color.FromArgb(28,43,63);
        using(var bitmap=new Bitmap(1200,720))using(var g=Graphics.FromImage(bitmap))
        using(var title=Typography.Dialog(20,true))using(var body=Typography.Dialog(12))using(var brush=new SolidBrush(foreground))
        using(var chart=new TrendChart {Size=new Size(1120,270),Now=now,Rows=new List<TrendDay>(rows),Days=days,Dark=dark,BackColor=background,Font=body})
        {
            g.Clear(background);g.DrawString("余量监控 · "+(source=="Codex"?"本机 Token":DeepSeekChart.CurrencyName(currency))+" · 最近"+days+"天",title,brush,40,25);
            decimal total=0;long cutoff=0;foreach(var day in rows){total+=day.Total;cutoff=Math.Max(cutoff,day.Until);}
            var sum=new TrendDay {Source=source,Currency=currency,Total=total};
            g.DrawString("已记录合计："+(rows.Count==0?"未知":TrendDisplay.Value(sum))+"  · 有记录 "+rows.Count+" / "+days+" 天",body,brush,42,78);
            g.DrawString("记录截至（北京）："+(cutoff==0?"暂无记录":DockDrawing.BeijingTime(cutoff).ToString("yyyy-MM-dd HH:mm:ss")),body,brush,42,108);
            using(var plot=new Bitmap(chart.Width,chart.Height)){chart.DrawToBitmap(plot,new Rectangle(Point.Empty,plot.Size));g.DrawImageUnscaled(plot,40,150);}
            int shown=0;
            for(int i=rows.Count-1;i>=0&&shown<7;i--,shown++)
            {var row=rows[i];g.DrawString(row.Date+"    "+TrendDisplay.Value(row)+"    "+TrendDisplay.State(row),body,brush,42,440+shown*28);}
            g.DrawString("缺失日期不补零；缓存已含在输入中。不同币种分开统计。",body,brush,42,680);
            bitmap.Save(path,ImageFormat.Png);
        }
    }
}
