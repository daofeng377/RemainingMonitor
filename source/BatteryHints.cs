using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

// Only actual reader completions count. Hover, rendering and connection probes
// never create a successful sample or increment the error counter.
internal sealed class BatterySignal
{
    internal DateTime LastGood,UnchangedSince;
    internal int? LastLevel;
    internal int Interval,Failures;
    internal bool? Connected;
    internal bool Expired,Paired;
    private bool lastCharging;
    internal void Pause(bool? connected)
    {
        Connected=connected;Failures=0;UnchangedSince=DateTime.MinValue;Expired=false;
        Interval=0;
    }
    internal void Observe(bool? connected,int? level,bool charging,int interval,DateTime now)
    {
        if(connected==false){Pause(false);return;}
        Connected=connected;
        if(connected!=true||!level.HasValue||level<0||level>100){
            Failures=Math.Min(3,Failures+1);UnchangedSince=DateTime.MinValue;
            return;
        }
        if(UnchangedSince==DateTime.MinValue||LastLevel!=level||now<LastGood||lastCharging!=charging||
            (now-LastGood).TotalSeconds>Interval+Math.Max(10,Interval/5))UnchangedSince=now;
        LastGood=now;LastLevel=level;lastCharging=charging;
        Interval=Math.Max(1,interval);Failures=0;Expired=false;
    }
    internal bool Expire(DateTime now)
    {
        if(Expired||Interval==0||Failures!=0||Connected!=true)return false;
        if(now>=LastGood&&(now-LastGood).TotalSeconds<3.0*Interval+Math.Max(10,Interval/5))return false;
        Expired=true;UnchangedSince=DateTime.MinValue;Connected=null;
        return true;
    }
    internal static string Age(DateTime then,DateTime now)
    {
        if(then==DateTime.MinValue||then>now)return "";
        TimeSpan age=now-then;
        if(age.TotalSeconds<2)return "刚刚";
        if(age.TotalMinutes<1)return (int)age.TotalSeconds+" 秒前";
        if(age.TotalHours<1)return (int)age.TotalMinutes+" 分钟前";
        if(age.TotalDays<1)return (int)age.TotalHours+" 小时前";
        return then.AddHours(8).ToString("yyyy-MM-dd HH:mm")+" 北京时间";
    }
}

internal sealed class BatteryHintCard
{
    internal string Name,Status,Short;
    internal DateTime ReadAt;
    internal int? Level;
    internal PeripheralGlyph Kind;
    internal bool Warning;
    internal readonly List<string> Lines=new List<string>();
    internal readonly List<BatteryHintCard> Others=new List<BatteryHintCard>();
    internal bool Grouped {get{return Others.Count>0;}}
    internal int Width {get{return Grouped?386:326;}}
    internal int Height {get{return Grouped?122+31*Others.Count:95+24*Lines.Count;}}
    internal void Explain(BatterySignal signal,bool? connected,int? level,int? recent,DateTime time,
        bool charging,bool sample,DeviceDischarge stats,bool days,DateTime now)
    {
        bool live=level.HasValue&&!signal.Expired;
        ReadAt=time;
        Level=live?level:null;
        string age=BatterySignal.Age(time,now);
        if(!live){
            string previous=recent.HasValue?"上次 "+recent+"%":"";
            Warning=connected!=false&&(signal.Failures>=3||signal.Expired);
            if(connected==false){
                Status=signal.Paired?"已配对 · 未连接":"未连接";Short="未连接";
                Lines.Add(recent.HasValue?"上次连接时为 "+recent+"%":"尚无有效电量记录");
                Lines.Add("请确认设备已连接本机，连上后自动更新。");
            }else if(!Warning){
                Status=connected==true?"已连接 · 等待电量":"等待确认";
                Short=Status;
                Lines.Add(recent.HasValue?"最近记录 "+recent+"%":"尚无有效电量记录");
                Lines.Add("等待下一次读取，暂不判断为故障。");
            }else if(connected==true&&!signal.Expired){
                Status=Short="已连接 · 暂无电量";
                Lines.Add(recent.HasValue?"最近记录 "+recent+"%":"电脑已识别设备，暂未读到电量。");
                Lines.Add("请唤醒设备，再点「外设」旁的刷新。");
            }else{
                Status="连接状态待确认 · 读取中断";Short="读取中断";
                Lines.Add(recent.HasValue?"最近记录 "+recent+"%":"尚无有效电量记录");
                Lines.Add("等待自动恢复，也可在「外设」旁点刷新。");
            }
            if(recent.HasValue){
                Short+=" · "+previous;
                if(age.Length>0)Lines[0]+="  ·  "+age;
            }
            return;
        }
        Status=sample?"示例数据":charging?"充电中":"已连接";
        Short=(charging?"充电中 · ":"")+level+"%";
        if(sample){Lines.Add("此读数用于演示，不代表真实设备电量。");return;}
        if(age.Length>0)Status+=" · "+age+"读取";
        if(signal.UnchangedSince!=DateTime.MinValue&&now>=signal.UnchangedSince){
            var span=now-signal.UnchangedSince;
            if(span.TotalMinutes>=30){
                string duration=span.TotalHours>=1?(int)span.TotalHours+" 小时":(int)span.TotalMinutes+" 分钟";
                Lines.Add("近 "+duration+" 持续读到 "+level+"%");
            }
        }
        var step=stats==null?"":stats.Step();
        if(step.Length>0){
            if(stats.Steps.Count>=3&&stats.Steps[0]>1&&stats.Steps.TrueForAll(n=>n==stats.Steps[0]))
                step+="，可能分档上报。";
            Lines.Add(step);
        }
        if(!charging&&!PortablePreview.Active){
            string estimate=stats==null?"预计续航  ·  正在积累掉电记录":stats.Estimate(days);
            Lines.AddRange(estimate.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries));
        }
        if(Lines.Count==0)Lines.Add(charging?"充电期间暂停估算续航。":"电量以设备上报为准。");
    }

    internal void Paint(Graphics g,bool dark,float scale)
    {
        var state=g.Save();
        g.ScaleTransform(scale,scale);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        Color fg=VisualStyle.Text(dark),dim=VisualStyle.SecondaryText(dark);
        Color accent=VisualStyle.ReadingAccent(Drawing.Accent(Level,!Level.HasValue),dark);
        Color edge=dark?Color.FromArgb(64,80,101):Color.FromArgb(195,211,230);
        Color info=Warning?(dark?Color.FromArgb(255,193,118):Color.FromArgb(151,75,5)):
            Level.HasValue?(dark?Color.FromArgb(101,222,198):Color.FromArgb(10,109,91)):dim;
        g.Clear(dark?Color.FromArgb(32,43,60):Color.FromArgb(244,249,255));
        using(var title=Typography.Heading(13))
        using(var body=Typography.Text(11.5f))
        using(var strong=Typography.Heading(12))
        using(var number=Typography.Number(21))
        using(var ink=new SolidBrush(fg))
        using(var rule=new Pen(edge))
        using(var fmt=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
        {
            g.DrawRectangle(rule,0,0,Width-1,Height-1);
            using(var track=new Pen(edge,2.7f))g.DrawEllipse(track,16,17,40,40);
            if(Level>0)using(var arc=new Pen(accent,2.7f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                g.DrawArc(arc,16,17,40,40,-90,Level.Value*3.6f);
            Glyph(g,Kind,36,37,17,Level.HasValue?accent:dim);
            g.DrawString(Name,title,ink,new RectangleF(67,11,Width-155,25),fmt);
            ink.Color=info;
            Drawing.PaintFitValue(g,Status,body,ink,new RectangleF(67,36,Width-148,23),StringAlignment.Near,StringAlignment.Center,true);
            ink.Color=Level.HasValue?accent:dim;
            Drawing.PaintFitValue(g,Level.HasValue?Level+"%":"—",number,ink,new RectangleF(Width-79,14,64,44),StringAlignment.Far,StringAlignment.Center,true);
            g.DrawLine(rule,16,72,Width-16,72);
            int y=80;
            if(Grouped){
                foreach(var row in Others){
                    Glyph(g,row.Kind,29,y+14,14,dim);
                    ink.Color=fg;
                    g.DrawString(row.Name,body,ink,new RectangleF(48,y,130,28),fmt);
                    ink.Color=row.Level.HasValue?VisualStyle.ReadingAccent(Drawing.Accent(row.Level,false),dark):dim;
                    Drawing.PaintFitValue(g,row.Short,body,ink,new RectangleF(181,y,Width-198,28),StringAlignment.Far,StringAlignment.Center,true);
                    y+=31;
                }
                g.DrawLine(rule,16,y+2,Width-16,y+2);
                ink.Color=VisualStyle.Highlight(dark);
                g.DrawString("展开后悬停对应设备，可查看详情。",body,ink,new RectangleF(16,y+8,Width-32,24),fmt);
            }else{
                foreach(string line in Lines){
                    bool estimate=line.StartsWith("预计续航");
                    ink.Color=estimate?VisualStyle.Highlight(dark):y==80?fg:dim;
                    Drawing.PaintFitValue(g,line,estimate||y==80?strong:body,ink,new RectangleF(16,y,Width-32,24),StringAlignment.Near,StringAlignment.Center,true);
                    y+=24;
                }
            }
        }
        g.Restore(state);
    }
    private static void Glyph(Graphics g,PeripheralGlyph kind,float x,float y,float h,Color color)
    {
        if(kind==PeripheralGlyph.Unknown){using(var p=new Pen(color,1.6f))g.DrawEllipse(p,x-5,y-5,10,10);return;}
        if(kind==PeripheralGlyph.Keyboard)h*=.7f;
        PeripheralGlyphs.Paint(g,kind,color,x-PeripheralGlyphs.Width(kind,h)/2,y-h/2,h);
    }
}
internal sealed partial class BatteryWidget
{
    private readonly BatterySignal mouseSignal=new BatterySignal();
    private BatteryHintCard shownCard;
    private float shownCardScale;
    private void PauseBatterySignals()
    {
        mouseSignal.Pause(null);
        if(!PortablePreview.Active)batteryNeedsRefresh=true;
        foreach(var device in peripherals.Values){
            device.Signal=null;device.Live=false;device.Charging=false;device.Status="等待更新";
        }
    }

    private void ExpireBatteryReadings(DateTime now)
    {
        if(!widgetVisible)return;
        bool redraw=false;
        if(!PortablePreview.Active&&WatchMouse&&!batteryNeedsRefresh&&mouseSignal.Expire(now)){
            batteryNeedsRefresh=true;redraw=true;
        }
        foreach(string key in displayItems.VisibleDeviceKeys){
            PeripheralReading device;
            if(!peripherals.TryGetValue(key,out device)||!device.Live||device.Signal==null||!device.Signal.Expire(now))continue;
            device.Live=false;device.Charging=false;device.Status="读取中断 · 最近记录";
            redraw=true;
        }
        if(redraw){ClearHoverTarget();ApplyAppearance();}
    }
    private BatteryHintCard DescribeBattery(DisplayItem item,DateTime now)
    {
        bool mouse=item==DisplayItem.Battery;
        string key=mouse?BatteryLifeStore.MouseKey:displayItems.DeviceKey(item);
        PeripheralReading device=null;
        if(!mouse)peripherals.TryGetValue(key,out device);
        var stats=batteryLife.Get(key);
        var card=new BatteryHintCard{Kind=displayItems.DeviceGlyph(item),Name=displayItems.ModelName(item)};
        if(displayItems.HasAlias(item))card.Name=displayItems.Label(item)+" · "+card.Name;
        var signal=mouse?mouseSignal:(device==null?null:device.Signal)??new BatterySignal();
        bool sample=mouse&&PortablePreview.Active;
        bool? connected=mouse?reading.Connected:signal.Connected;
        int? live=mouse?(BatteryUnavailable()?null:lastLevel):device!=null&&device.Live?device.Battery:null;
        if(live.HasValue)connected=true;
        int? recent=signal.LastLevel;
        DateTime time=signal.LastGood;
        if(mouse&&batteryUpdated.HasValue){recent=lastLevel;time=batteryUpdated.Value.UtcDateTime;}
        if(device!=null&&device.Recent!=null){
            recent=device.Recent.Battery;time=new DateTime(device.Recent.ReadAt,DateTimeKind.Utc);
        }
        if(!recent.HasValue&&stats!=null&&stats.LastRead>0){
            recent=stats.Level;time=DockDrawing.BeijingTime(stats.LastRead).UtcDateTime;
        }
        bool charging=mouse?reading.Charging:device!=null&&device.Charging;
        bool days=mouse||card.Kind==PeripheralGlyph.Mouse||card.Kind==PeripheralGlyph.Keyboard;
        card.Explain(signal,connected,live,recent,time,charging,sample,stats,days,now);
        return card;
    }
    private BatteryHintCard BuildBatteryCard(DisplayItem item,bool compact)
    {
        DateTime now=DateTime.UtcNow;
        var card=DescribeBattery(item,now);
        if(compact)foreach(var other in displayItems.PinnedPeripherals)
            if(other!=item)card.Others.Add(DescribeBattery(other,now));
        return card;
    }
}

