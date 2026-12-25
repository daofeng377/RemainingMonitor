using System;
using System.Collections.Generic;
using System.Drawing;

internal enum WidgetHealthLevel { None,Delayed,SaveFailed }
internal struct WidgetHealthInput
{
    internal DateTime StartedUtc,QuietUntilUtc,UsageQuietUntilUtc,DeepSeekQuietUntilUtc;
    internal bool GptOpen,DeepSeekOpen,MouseConnected,TokenPartial,SportsPaused;
    internal long BatteryAt,UsageAt,TokenAt,DeepSeekAt,NbaAt;
    internal int BatterySeconds,UsageSeconds,DeepSeekSeconds,NbaSeconds;
    internal string QuotaSaveError,TokenSaveError,DeepSeekSaveError,TrendSaveError,DailySaveError,SettingsError;
}
internal sealed class WidgetHealthState
{
    internal static readonly WidgetHealthState Normal=new WidgetHealthState();
    internal WidgetHealthLevel Level;
    internal string Text="";
    internal bool BatteryDelayed,UsageDelayed,TokenDelayed,DeepSeekDelayed,NbaDelayed;
}
internal static class WidgetHealth
{
    private static long Unix(DateTime value){return (long)(value-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;}
    private static bool Late(long at,int seconds,WidgetHealthInput input,DateTime now,int sourceGrace=0)
    {
        long current=Unix(now),age=current-(at>0?at:Unix(input.StartedUtc));
        long limit=at>0?Math.Max(sourceGrace,Math.Max(60,2L*Math.Max(1,seconds)+30)):Math.Max(60,Math.Min(180,Math.Max(1,seconds)+30));
        return at>current+60||age>limit;
    }
    internal static WidgetHealthState Evaluate(WidgetHealthInput input,DateTime now)
    {
        List<string> messages=null;
        SaveError(ref messages,input.QuotaSaveError,"额度历史保存异常");SaveError(ref messages,input.TokenSaveError,"Token历史保存异常");SaveError(ref messages,input.DeepSeekSaveError,"DeepSeek历史保存异常");SaveError(ref messages,input.TrendSaveError,"长期趋势保存异常");SaveError(ref messages,input.DailySaveError,"每日统计保存异常");SaveError(ref messages,input.SettingsError,"设置保存异常");
        bool failed=messages!=null;
        bool quiet=now<input.QuietUntilUtc;
        bool battery=!quiet&&input.MouseConnected&&Late(input.BatteryAt,input.BatterySeconds,input,now);
        bool usage=!quiet&&now>=input.UsageQuietUntilUtc&&input.GptOpen&&Late(input.UsageAt,input.UsageSeconds,input,now);
        bool token=!quiet&&now>=input.UsageQuietUntilUtc&&input.GptOpen&&(input.TokenPartial||Late(input.TokenAt,input.UsageSeconds,input,now));
        // The local balance source is deliberately accepted for two minutes.
        // Allow that valid cache plus the next scheduled check and its completion.
        bool deepSeek=!quiet&&now>=input.DeepSeekQuietUntilUtc&&input.DeepSeekOpen&&Late(input.DeepSeekAt,input.DeepSeekSeconds,input,now,150+Math.Max(1,input.DeepSeekSeconds));
        bool nba=!quiet&&!input.SportsPaused&&Late(input.NbaAt,input.NbaSeconds,input,now);
        if(battery||usage||token||deepSeek||nba)
        {
            if(messages==null)messages=new List<string>();
            if(battery)messages.Add("鼠标电量长时间未更新");if(usage)messages.Add("Codex额度长时间未更新");
            if(token)messages.Add(input.TokenPartial?"Token记录尚未完整读取":"Token记录长时间未更新");
            if(deepSeek)messages.Add("DeepSeek余额长时间未更新");if(nba)messages.Add(SportsLeague.Active.Name+"数据长时间未更新");
        }
        if(messages==null)return WidgetHealthState.Normal;
        return new WidgetHealthState {Level=failed?WidgetHealthLevel.SaveFailed:WidgetHealthLevel.Delayed,Text=String.Join("；",messages.ToArray()),BatteryDelayed=battery,UsageDelayed=usage,TokenDelayed=token,DeepSeekDelayed=deepSeek,NbaDelayed=nba};
    }
    private static void SaveError(ref List<string> messages,string error,string description)
    {if(String.IsNullOrEmpty(error))return;if(messages==null)messages=new List<string>();messages.Add(description);}
    internal static RectangleF Badge(SizeF size,bool compact)
    {return compact?new RectangleF(size.Width-16,8,7,7):new RectangleF(WidgetLayout.StatusLink.Right-8,WidgetLayout.StatusLink.Top+5,7,7);}
    internal static bool Hit(PointF point,RectangleF badge)
    {badge.Inflate(3,3);return badge.Contains(point);}
    internal static void Paint(Graphics g,WidgetHealthState state,SizeF size,bool compact,bool dark)
    {
        PaintAt(g,state,Badge(size,compact),dark);
    }
    internal static void PaintAt(Graphics g,WidgetHealthState state,RectangleF r,bool dark)
    {
        if(state.Level==WidgetHealthLevel.None)return;
        using(var edge=new Pen(dark?Color.FromArgb(22,28,40):Color.White,1.5f))
        using(var fill=new SolidBrush(state.Level==WidgetHealthLevel.SaveFailed?Color.FromArgb(226,79,88):Color.FromArgb(245,184,66)))
        using(var mark=new SolidBrush(Color.White))
        {g.FillEllipse(fill,r);g.DrawEllipse(edge,r);g.FillRectangle(mark,r.X+3,r.Y+1.4f,1,2.3f);g.FillEllipse(mark,r.X+3,r.Y+4.5f,1,1);}
    }
}
