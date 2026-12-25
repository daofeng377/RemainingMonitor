using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

// Only the live, expanded widget may advance a day. Settings previews read a sample.
internal sealed class CatRotation
{
    internal sealed class State
    {
        public string Day {get;set;}
        public int Current {get;set;}
        public int[] Pool {get;set;}
        public State(){}
    }

    readonly string path;
    readonly Random random;
    State state,pending;
    DateTime lastDate,pendingDate;
    bool loaded;
    internal CatRotation(string file,int? seed=null)
    {path=file;random=new Random(seed??Guid.NewGuid().GetHashCode());}

    static bool Valid(State value,out DateTime date)
    {
        date=DateTime.MinValue;
        return value!=null && DateTime.TryParseExact(value.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out date) && value.Current>=0 && value.Current<PixelTabby.Count &&
            value.Pool!=null && value.Pool.Length<PixelTabby.Count &&
            value.Pool.All(x=>x>=0 && x<PixelTabby.Count && x!=value.Current) &&
            value.Pool.Distinct().Count()==value.Pool.Length;
    }

    void Read()
    {
        if(path==null)return;
        try
        {
            var f=new FileInfo(path);
            if(!f.Exists || f.Length>2048)return;
            var value=new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(path));
            DateTime day;
            if(Valid(value,out day)){state=value;lastDate=day;}
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
        catch(ArgumentException){}
        catch(InvalidOperationException){}
        catch(FormatException){}
        catch(OverflowException){}
    }

    void Save()
    {
        if(path==null)return;
        string temp=path+".tmp";
        try
        {
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(state),new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);
            else File.Move(temp,path);
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }

    internal int ForDay(DateTime local,bool commit=true)
    {
        local=local.Date;
        if(!loaded){Read();loaded=true;}
        if(state!=null && local==lastDate)return state.Current;
        if(pending==null || pendingDate!=local)
        {
            pending=Draw(local);
            pendingDate=local;
        }
        if(!commit)return pending.Current;
        lastDate=local;
        state=pending;
        pending=null;
        Save();
        return state.Current;
    }

    State Draw(DateTime local)
    {
        int last=state==null?-1:state.Current;
        var pool=state==null?null:(int[])state.Pool.Clone();
        if(pool==null || pool.Length==0)pool=Enumerable.Range(0,PixelTabby.Count).ToArray();
        int i=random.Next(pool.Length);
        // Only a fresh bag can contain the previous day. Exclude it uniformly.
        if(pool.Length>1 && pool[i]==last)i=(i+1+random.Next(pool.Length-1))%pool.Length;
        int selected=pool[i];
        pool[i]=pool[pool.Length-1];
        Array.Resize(ref pool,pool.Length-1);
        return new State {Day=local.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),Current=selected,Pool=pool};
    }
}

// Keep only the visible pair and its short blink. Never start a timer for a collapsed strip.
internal sealed class CatPlayback : IDisposable
{
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly Bitmap[] frames=new Bitmap[4];
    int last=-1,mode;
    bool dark,wink;
    float scale;
    internal bool Playing {get{return timer.Enabled;}}
    internal CatPlayback(Action render)
    {
        timer.Tick+=delegate
        {
            wink=!wink;
            timer.Interval=wink?180:8500;
            render();
        };
    }
    internal void SetActive(bool active)
    {
        if(active==timer.Enabled)return;
        wink=false;
        if(active){timer.Interval=6800;timer.Start();}
        else {timer.Stop();Release();}
    }
    void Release()
    {
        for(int i=0;i<frames.Length;i++)if(frames[i]!=null){frames[i].Dispose();frames[i]=null;}
    }
    public void Dispose(){timer.Dispose();Release();}
    internal void Paint(Graphics g,SelectedPanelLayout layout,int n,bool night)
    {
        int variant=(layout.CatLeft?1:0)+(layout.CatMiddle?2:0);
        float dpi;
        using(var matrix=g.Transform)dpi=matrix.Elements[0];
        if(dpi!=scale || n!=last || variant!=mode || dark!=night)
        {
            Release();scale=dpi;last=n;mode=variant;dark=night;
        }
        if(layout.CatLeft)Cell(g,WidgetLayout.BatteryFrame,layout.CatMiddle?2:0,0);
        if(layout.CatMiddle)Cell(g,WidgetLayout.ScheduleFrame,layout.CatLeft?3:1,1);
    }
    void Cell(Graphics g,RectangleF r,int kind,int index)
    {
        if(wink && kind!=3)index+=2;
        if(frames[index]==null)
        {
            var image=new Bitmap(Math.Max(1,(int)Math.Ceiling(r.Width*scale)),Math.Max(1,(int)Math.Ceiling(r.Height*scale)),PixelFormat.Format32bppPArgb);
            try
            {
                using(var layer=Graphics.FromImage(image))
                {
                    layer.ScaleTransform(scale,scale);
                    PixelTabby.Art(layer,new RectangleF(PointF.Empty,r.Size),last,kind,dark,wink);
                }
                frames[index]=image;
            }
            catch{image.Dispose();throw;}
        }
        var saved=g.Save();
        try
        {
            g.ResetTransform();
            g.DrawImageUnscaled(frames[index],(int)Math.Round(r.Left*scale),(int)Math.Round(r.Top*scale));
        }
        finally{g.Restore(saved);}
    }
}

internal static partial class PixelTabby
{
    internal static readonly CatRotation Daily=new CatRotation(PortablePreview.DataFile("cat-days.json"));
    internal static void Cards(Graphics g,SelectedPanelLayout layout,DateTime day,bool dark,CatPlayback live)
    {
        if(!layout.HasCat)return;
        int n=Daily.ForDay(day,live!=null);
        if(layout.CatLeft)VisualStyle.Section(g,WidgetLayout.BatteryFrame,dark);
        if(layout.CatMiddle)VisualStyle.Section(g,WidgetLayout.ScheduleFrame,dark);
        if(live!=null)live.Paint(g,layout,n,dark);
        else
        {
            if(layout.CatLeft)Art(g,WidgetLayout.BatteryFrame,n,layout.CatMiddle?2:0,dark);
            if(layout.CatMiddle)Art(g,WidgetLayout.ScheduleFrame,n,layout.CatLeft?3:1,dark);
        }
    }
    internal static readonly string[,] Lines={
        {"屋顶夜班","键盘我来暖，","字你来打。","我没睡，","我在后台运行。"},
        {"樱花来信","春天路过，","落我头上。","花是捡的，","春天是送你的。"},
        {"灯塔与海","风往哪吹，","我往哪晃。","鱼我摸过了，","现在轮到你。"},
        {"雨天借伞","小雨包邮，","彩虹另送。","伞有点小，","耳朵借你躲雨。"},
        {"露营之夜","火生好了，","故事呢？","棉花糖烤好了，","糊的那面归我。"},
        {"像素冒险","先存个档，","再去冒险。","别慌，","我还有八条命。"},
        {"窗边咖啡","咖啡续杯，","小猫续睡。","今天的拿铁，","拉了个猫爪。"},
        {"雪地脚印","有点冷？","借你条尾巴。","雪地上的梅花，","是我盖的章。"},
        {"压哨三分","叫个暂停，","喝口水。","这球进了，","算你的助攻。"},
        {"喵星来电","信号很好，","喵星收到。","地球呼叫小猫。","收到，正在飘。"},
        {"尾巴书签","书翻一页，","我翻个身。","你读到哪儿，","我尾巴夹哪儿。"},
        {"深夜面馆","面好了，","别让它加班。","面要趁热吃，","活可以凉一凉。"},
        {"极光电台","现在播放，","呼噜协奏曲。","戴上耳机，","世界调小两格。"},
        {"云端飞行","云层很软，","适合打盹。","风向刚好，","寄朵云给你。"},
        {"风车花田","今日收成，","两斤阳光。","我种了一条鱼，","明年能收一池吗？"},
        {"荷塘船长","荷叶一撑，","我就是船长。","新学了门外语。","喵……呱！"}
    };
    internal static int Count { get { return Lines.GetLength(0); } }

    internal static void Art(Graphics g,RectangleF box,int n,int kind,bool dark,bool wink=false)
    {
        var saved=g.Save();
        try
        {
            using(var path=Drawing.Rounded(RectangleF.Inflate(box,-.8f,-.8f),8.5f))g.SetClip(path,CombineMode.Intersect);
            g.TranslateTransform(box.X,box.Y);
            g.SmoothingMode=SmoothingMode.None;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            var light=VisualStyle.Text(dark);
            var accent=n==0 && kind==3?C(0x8ce2d4):C(Accents[n]);
            if(!dark)accent=Color.FromArgb((int)(accent.R*.46),(int)(accent.G*.46),(int)(accent.B*.46));
            if(kind==0)
            {
                if(n==0)Roof(g);
                else {g.ScaleTransform(2,2);new Canvas(g).Scene(n);}
                if(wink)Spark(g,n==0?96:34,n==0?17:9,n==0?1.7f:1,0xfff4b1);
            }
            else if(kind==1)
            {
                if(n==0)
                {
                    Typist(g);
                    if(wink)
                    {
                        Block(g,0xf6a545,24,25,4,4);Block(g,0xf6a545,40,25,4,4);
                        Block(g,0x493340,23,27,6,2);Block(g,0x493340,39,27,6,2);
                    }
                }
                else
                {
                    var icon=g.Save();g.TranslateTransform(2,0);g.ScaleTransform(2,2);
                    Portrait(new Canvas(g),n,false,wink);g.Restore(icon);
                }
                Letter(g,Lines[n,1],73,13,84,20,12.5f,light,true);
                Letter(g,Lines[n,2],73,35,84,20,12.5f,accent,true);
            }
            else if(kind==2)
            {
                if(n==0){if(wink)g.TranslateTransform(0,-1);Snooze(g);}
                else{g.TranslateTransform(33,0);g.ScaleTransform(2,2);Portrait(new Canvas(g),n,true,wink);}
            }
            else
            {
                Sprite(g,12,13,2,".bbb..bbb.",".bbb..bbb.",".bb...bb..","b....b....");
                Letter(g,Lines[n,3],39,11,118,22,13.5f,light,true);
                Letter(g,Lines[n,4],39,34,118,22,13.5f,accent,true);
            }
        }
        finally{g.Restore(saved);}
    }
}
