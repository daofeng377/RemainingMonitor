using System;
using System.Drawing;
using System.Drawing.Drawing2D;

// Decorative colors are separate from remaining-amount warning colors.
internal static class VisualStyle
{
    internal static double ReadingSurfaceOpacity(double configured,bool dark)
    {return Math.Max(dark?.94:.97,Math.Max(0,Math.Min(1,configured)));}
    internal static double ReadingTextOpacity(double configured)
    {return Math.Max(.85,Math.Max(0,Math.Min(1,configured)));}
    internal static Color SecondaryText(bool dark)
    {return dark?Color.FromArgb(192,204,221):Color.FromArgb(78,95,118);}
    private static double LinearChannel(int value)
    {double c=value/255.0;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}
    internal static Color ReadingAccent(Color color,bool dark)
    {
        if(dark)return color;
        // Keep the warning hue while making bright yellow/green legible on paper.
        for(int i=0;i<35;i++)
        {
            double light=.2126*LinearChannel(color.R)+.7152*LinearChannel(color.G)+.0722*LinearChannel(color.B);
            if(1.05/(light+.05)>=5)break;
            color=Mix(color,Color.Black,.05f);
        }
        return color;
    }
    internal static Color Mix(Color a,Color b,float amount)
    {return Color.FromArgb((int)(a.R+(b.R-a.R)*amount),(int)(a.G+(b.G-a.G)*amount),(int)(a.B+(b.B-a.B)*amount));}
    internal static Color Surface(bool dark){return dark?Color.FromArgb(29,35,44):Color.White;}
    internal static Color Face(bool dark){return dark?Color.FromArgb(32,40,50):Color.FromArgb(250,252,255);}
    internal static Color Edge(bool dark){return dark?Color.FromArgb(58,70,85):Color.FromArgb(207,219,235);}
    internal static Color Text(bool dark){return dark?Color.FromArgb(240,245,252):Color.FromArgb(25,37,53);}
    internal static Color Track(bool dark){return dark?Color.FromArgb(59,73,90):Color.FromArgb(227,234,241);}
    internal static Color Highlight(bool dark){return dark?Color.FromArgb(156,195,254):Color.FromArgb(50,98,170);}
    internal static Color MetricTone(bool dark,int index,bool unavailable)
    {return unavailable?SecondaryText(dark):index==1?Highlight(dark):Text(dark);}
    internal static void Section(Graphics g,RectangleF box,bool dark)
    {
        using(var shape=Drawing.Rounded(box,Math.Min(8,box.Height/2)))
        using(var ink=new SolidBrush(Face(dark)))g.FillPath(ink,shape);
    }
    internal static void Panel(Graphics g,RectangleF bounds,float radius,bool dark,double opacity,bool history,bool reading=false)
    {
        using(var shape=Drawing.Rounded(bounds,radius))
            PanelSurface(g,bounds,shape,dark,opacity,history,reading);
    }
    private static void PanelSurface(Graphics g,RectangleF bounds,GraphicsPath shape,bool dark,double opacity,bool history,bool reading)
    {
        if(reading)opacity=ReadingSurfaceOpacity(opacity,dark);
        int alpha=(int)(255*Math.Max(0,Math.Min(1,opacity)));
        using(var fill=new SolidBrush(Color.FromArgb(alpha,Surface(dark))))
        using(var pen=new Pen(Color.FromArgb(alpha,Edge(dark)),.9f))
        {g.FillPath(fill,shape);g.DrawPath(pen,shape);}
    }
    internal static void Bar(Graphics g,RectangleF bounds,bool dark,bool weekly,bool unavailable)
    {
        if(bounds.Width<=0||bounds.Height<=0)return;
        float w=Math.Min(10,bounds.Width);
        bounds.X+=(bounds.Width-w)/2;bounds.Width=w;
        using(var path=Drawing.Rounded(bounds,Math.Min(w,bounds.Height)/2))
        using(var ink=new SolidBrush(unavailable?SecondaryText(dark):dark?Color.FromArgb(138,186,255):Color.FromArgb(70,122,202)))
            g.FillPath(ink,path);
    }
    internal static void Progress(Graphics g,RectangleF bounds,Color accent)
    {
        if(bounds.Width<=0)return;
        using(var shape=Drawing.Rounded(bounds,Math.Min(bounds.Height,bounds.Width)/2))
        using(var fill=new SolidBrush(accent))g.FillPath(fill,shape);
    }
    internal static void CompactBase(Graphics g,RectangleF bounds,bool dark)
    {Panel(g,bounds,23,dark,.80,false);}
    internal static void CompactBase(Graphics g,CompactStripLayout layout,bool dark)
    {
        using (var shape = layout.Outline(1))
            PanelSurface(g, new RectangleF(1,1,layout.Footprint.Width-2,layout.Footprint.Height-2),shape,dark,.80,false,false);
    }
    internal static void RingWell(Graphics g,Color tone,bool dark)
    {
        using(var disc=new SolidBrush(Color.FromArgb(dark?10:7,tone)))g.FillEllipse(disc,9,9,34,34);
    }
}
