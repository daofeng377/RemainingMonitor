using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal enum DockCorner { None, TopLeft, TopRight, BottomLeft, BottomRight }

internal sealed class DisplayArea
{
    internal string Device;
    internal Rectangle Work;
    internal bool Primary;
    internal float Scale;
}
internal static class DisplayPlacement
{
    internal static DisplayArea[] Screens()
    {
        var screens=Screen.AllScreens;var result=new DisplayArea[screens.Length];
        for(int i=0;i<screens.Length;i++)result[i]=Describe(screens[i]);
        return result;
    }

    internal static DisplayArea Describe(Screen screen)
    { return new DisplayArea { Device=screen.DeviceName, Work=screen.WorkingArea, Primary=screen.Primary, Scale=ReadScale(screen.Bounds) }; }

    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle,string className,string title,uint style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr module,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point,uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor,int kind,out uint x,out uint y);

    private static float ReadScale(Rectangle monitor)
    {
        // The widget may still be on the source monitor when the pointer enters another one.
        var center = new Point(monitor.Left + monitor.Width/2, monitor.Top + monitor.Height/2);
        var probe = CreateWindowEx(0, "STATIC", null, 0x80000000u, center.X, center.Y, 1, 1,
            IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if (probe != IntPtr.Zero)
        {
            try
            {
                uint dpi = GetDpiForWindow(probe);
                if (dpi > 0) return ValidScale(dpi / 96f);
            }
            catch(EntryPointNotFoundException) { }
            finally { DestroyWindow(probe); }
        }
        try
        {
            uint x,y;
            if (GetDpiForMonitor(MonitorFromPoint(center,2),0,out x,out y)==0 && x>0) return ValidScale(x/96f);
        }
        catch(EntryPointNotFoundException) { }
        catch(DllNotFoundException) { }
        return 0;
    }

    internal static float TargetScale(DisplayArea target, float fallback)
    { return target.Scale > 0 ? ValidScale(target.Scale) : ValidScale(fallback); }

    internal static Point GrabLocation(Point pointer, PointF logicalGrip, float scale)
    { return new Point(pointer.X-(int)Math.Round(logicalGrip.X*scale),pointer.Y-(int)Math.Round(logicalGrip.Y*scale)); }
    internal static DisplayArea Choose(DisplayArea[] screens,string device,Rectangle previous)
    {
        if(screens==null||screens.Length==0)return null;
        foreach(var screen in screens)if(screen.Device==device)return screen;
        DisplayArea best=null;long overlap=0;
        foreach(var screen in screens){var shared=Rectangle.Intersect(screen.Work,previous);long size=(long)Math.Max(0,shared.Width)*Math.Max(0,shared.Height);if(size>overlap){overlap=size;best=screen;}}
        if(best!=null)return best;
        foreach(var screen in screens)if(screen.Primary)return screen;
        return screens[0];
    }
    private static int Map(int position,int oldStart,int oldLength,int oldSize,int start,int length,int size,float oldScale,float scale)
    {
        int travel=Math.Max(0,length-size),previousTravel=Math.Max(0,oldLength-oldSize);
        if(previousTravel==0)return start;
        int offset=Math.Max(0,Math.Min(previousTravel,position-oldStart)),end=previousTravel-offset;
        if(offset<=24*oldScale)return start+Math.Min(travel,(int)Math.Round(offset/oldScale*scale));
        if(end<=24*oldScale)return start+travel-Math.Min(travel,(int)Math.Round(end/oldScale*scale));
        return start+(int)Math.Round(offset/(double)previousTravel*travel);
    }
    internal static Rectangle Reflow(Rectangle oldArea,Rectangle previous,float oldScale,Rectangle area,Size size,float scale,string side,DockCorner corner=DockCorner.None)
    {
        oldScale=ValidScale(oldScale);scale=ValidScale(scale);
        int x=previous.Left,y=previous.Top;
        if(oldArea.Width>0&&oldArea.Height>0)
        {x=Map(x,oldArea.Left,oldArea.Width,previous.Width,area.Left,area.Width,size.Width,oldScale,scale);y=Map(y,oldArea.Top,oldArea.Height,previous.Height,area.Top,area.Height,size.Height,oldScale,scale);}
        return DockDrawing.Place(area,side,new Point(x+size.Width/2,y),size,corner);
    }
    internal static float ValidScale(float value){return Single.IsNaN(value)||Single.IsInfinity(value)||value<.5f||value>4?1:value;}
    internal static string AreaText(Rectangle area){return String.Join(",",new[]{area.X.ToString(CultureInfo.InvariantCulture),area.Y.ToString(CultureInfo.InvariantCulture),area.Width.ToString(CultureInfo.InvariantCulture),area.Height.ToString(CultureInfo.InvariantCulture)});}
    internal static Rectangle ReadArea(string text)
    {
        var parts=text.Split(',');int x,y,w,h;
        if(parts.Length!=4||!Int32.TryParse(parts[0],out x)||!Int32.TryParse(parts[1],out y)||!Int32.TryParse(parts[2],out w)||!Int32.TryParse(parts[3],out h)||Math.Abs((long)x)>1000000||Math.Abs((long)y)>1000000||w<=0||h<=0||w>100000||h>100000)return Rectangle.Empty;
        return new Rectangle(x,y,w,h);
    }
}
