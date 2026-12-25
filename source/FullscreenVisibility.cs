using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class FullscreenVisibility
{
    private static readonly IntPtr Bottom = new IntPtr(1);
    private static readonly IntPtr Topmost = new IntPtr(-1);
    private const uint NoSize=1,NoMove=2,NoZOrder=4,NoActivate=16,ShowWindow=64,NoOwnerZOrder=512;
    [StructLayout(LayoutKind.Sequential)]
    private struct Position
    {
        internal IntPtr Window, After;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    // SW_SHOWNOACTIVATE alone can still put an ordinary window above other apps.
    // Constrain this widget's own z-order before the show/restore becomes visible.
    internal static void KeepOnDesktop(IntPtr position)
    {
        if(position==IntPtr.Zero)return;
        var p=(Position)Marshal.PtrToStructure(position,typeof(Position));
        bool showing=(p.Flags&ShowWindow)!=0;
        if(!showing && (p.Flags&NoZOrder)!=0)return;
        if((p.Flags&NoZOrder)==0 && p.After==Topmost)return;
        p.After=Bottom;
        p.Flags=(p.Flags&~NoZOrder)|NoOwnerZOrder;
        if(showing)p.Flags|=NoActivate;
        Marshal.StructureToPtr(p,position,false);
    }
    internal static void SetLayer(IntPtr window,bool onTop)
    {
        SetWindowPos(window,onTop?Topmost:Bottom,0,0,0,0,NoMove|NoSize|NoActivate|NoOwnerZOrder);
    }

    private const int WindowStyle = -16;
    private const int Caption = 0x00C00000;
    private const int ResizeFrame = 0x00040000;
    private const int ExtendedFrameBounds = 9;
    private const uint NearestMonitor = 2;
    private static readonly uint ThisProcess = GetCurrentProcessId();

    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out WindowRect bounds);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out WindowRect data, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        internal int Left, Top, Right, Bottom;
        internal Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
    }

    internal static bool ForegroundCoversWidget(IntPtr widget)
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == GetShellWindow()) return false;
        uint process;
        if (GetWindowThreadProcessId(foreground, out process) == 0 || process == ThisProcess || IsIconic(foreground)) return false;
        IntPtr monitor = MonitorFromWindow(widget, NearestMonitor);
        if (monitor == IntPtr.Zero || monitor != MonitorFromWindow(foreground, NearestMonitor)) return false;

        int style = GetWindowLong(foreground, WindowStyle);
        if (IsNormalMaximized(style, IsZoomed(foreground))) return false;
        WindowRect frame;
        if (DwmGetWindowAttribute(foreground, ExtendedFrameBounds, out frame, 16) != 0 && !GetWindowRect(foreground, out frame)) return false;
        if (!CoversScreen(frame.Bounds, Screen.FromHandle(foreground).Bounds)) return false;
        var className = new StringBuilder(40);
        GetClassName(foreground, className, className.Capacity);
        string name = className.ToString();
        return name != "Progman" && name != "WorkerW";
    }

    internal static bool IsNormalMaximized(int style, bool maximized)
    {
        // Windows can maximize a window with custom title-bar controls and no WS_CAPTION.
        return maximized && ((style & ResizeFrame) != 0 || (style & Caption) == Caption);
    }

    internal static bool CoversScreen(Rectangle frame, Rectangle screen)
    {
        const int tolerance = 2;
        return frame.Width > 0 && frame.Height > 0 && screen.Width > 0 && screen.Height > 0 &&
            frame.Left <= screen.Left + tolerance && frame.Top <= screen.Top + tolerance &&
            frame.Right >= screen.Right - tolerance && frame.Bottom >= screen.Bottom - tolerance;
    }
}
