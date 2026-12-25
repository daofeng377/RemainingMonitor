using System;
using System.Drawing;
using System.Drawing.Drawing2D;

internal enum PeripheralGlyph { Unknown, Mouse, Headphones, Gamepad, Keyboard }

internal static class PeripheralGlyphs
{
    internal static PeripheralGlyph ForName(string name)
    {
        if (String.IsNullOrEmpty(name)) return PeripheralGlyph.Unknown;
        if (ContainsAny(name, "headphone", "headset", "earbud", "earphone", "airpods", "耳机", "耳麥", "耳麦","HECATE G5"))
            return PeripheralGlyph.Headphones;
        if (ContainsAny(name, "gamepad", "game controller", "wireless controller", "dualsense", "dualshock", "joy-con", "手柄", "手把"))
            return PeripheralGlyph.Gamepad;
        if (ContainsAny(name, "keyboard", "键盘", "鍵盤","keychron","MX Keys","K380","K780","K860")) return PeripheralGlyph.Keyboard;
        if (ContainsAny(name, "mouse", "鼠标", "滑鼠","MCHOSE A7","MX Master","MX Anywhere","DeathAdder","Basilisk")) return PeripheralGlyph.Mouse;
        if (ContainsAny(name,"Xbox Wireless Controller","8BitDo"))return PeripheralGlyph.Gamepad;
        if (ContainsAny(name,"WH-1000","WF-1000","FreeBuds","Galaxy Buds"))return PeripheralGlyph.Headphones;
        return PeripheralGlyph.Unknown;
    }

    private static bool ContainsAny(string name, params string[] parts)
    {
        foreach (string part in parts)
            if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    internal static string Caption(PeripheralGlyph kind)
    {
        switch(kind)
        {
            case PeripheralGlyph.Headphones:return "耳机";
            case PeripheralGlyph.Mouse:return "鼠标";
            case PeripheralGlyph.Keyboard:return "键盘";
            case PeripheralGlyph.Gamepad:return "手柄";
            default:return "设备";
        }
    }

    // Ink bounds include the outline stroke. Cards fit the visible shape to the digit height.
    private static RectangleF InkBounds(PeripheralGlyph glyph)
    {
        switch (glyph)
        {
            case PeripheralGlyph.Mouse: return new RectangleF(-1, -1, 28, 38);
            case PeripheralGlyph.Headphones: return RectangleF.FromLTRB(2.275f, 4.025f, 21.725f, 20.775f);
            case PeripheralGlyph.Gamepad: return RectangleF.FromLTRB(1.1f, 5.775f, 22.9f, 19.54f);
            case PeripheralGlyph.Keyboard: return RectangleF.FromLTRB(1.525f, 5.025f, 22.475f, 18.975f);
            default: return RectangleF.Empty;
        }
    }

    internal static float Width(PeripheralGlyph glyph, float height)
    {
        RectangleF bounds = InkBounds(glyph);
        return bounds.IsEmpty ? 0 : height * bounds.Width / bounds.Height;
    }

    internal static void Paint(Graphics g, PeripheralGlyph glyph, Color color, float x, float y, float height)
    {
        RectangleF bounds = InkBounds(glyph);
        if (bounds.IsEmpty) return;
        float scale = height / bounds.Height;
        x -= bounds.Left * scale;
        y -= bounds.Top * scale;
        if (glyph == PeripheralGlyph.Mouse)
        {
            Drawing.MouseGlyph(g, color, x, y, scale);
            return;
        }

        GraphicsState state = g.Save();
        try
        {
            g.TranslateTransform(x, y);
            g.ScaleTransform(scale, scale);
            using (var outline = new Pen(color, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(Color.FromArgb(24, color)))
            {
                switch (glyph)
                {
                    case PeripheralGlyph.Headphones: Headphones(g, outline, fill); break;
                    case PeripheralGlyph.Gamepad: Gamepad(g, outline, fill); break;
                    case PeripheralGlyph.Keyboard: Keyboard(g, outline, fill); break;
                }
            }
        }
        finally { g.Restore(state); }
    }

    private static void Headphones(Graphics g, Pen outline, Brush fill)
    {
        g.DrawBezier(outline, 4.4f, 12.4f, 4.4f, 2.2f, 19.6f, 2.2f, 19.6f, 12.4f);
        foreach (float x in new[] { 3f, 16.6f })
        using (var pad = Drawing.Rounded(new RectangleF(x, 12.15f, 4.4f, 7.9f), 1.7f))
        {
            g.FillPath(fill, pad);
            g.DrawPath(outline, pad);
        }
    }

    private static void Gamepad(Graphics g, Pen outline, Brush fill)
    {
        using (var body = new GraphicsPath())
        using (var button = new SolidBrush(outline.Color))
        {
            body.AddLine(8, 6.5f, 16, 6.5f);
            body.AddBezier(16, 6.5f, 19.85f, 6.5f, 20.85f, 8.25f, 21.55f, 11);
            body.AddBezier(21.55f, 11, 22.2f, 13.1f, 23.15f, 17.8f, 20.7f, 18.7f);
            body.AddBezier(20.7f, 18.7f, 19.05f, 19.3f, 17.6f, 17.4f, 16.2f, 16.15f);
            body.AddBezier(16.2f, 16.15f, 15.65f, 15.65f, 15.2f, 15.6f, 14.45f, 15.6f);
            body.AddLine(14.45f, 15.6f, 9.55f, 15.6f);
            body.AddBezier(9.55f, 15.6f, 8.8f, 15.6f, 8.35f, 15.65f, 7.8f, 16.15f);
            body.AddBezier(7.8f, 16.15f, 6.4f, 17.4f, 4.95f, 19.3f, 3.3f, 18.7f);
            body.AddBezier(3.3f, 18.7f, .85f, 17.8f, 1.8f, 13.1f, 2.45f, 11);
            body.AddBezier(2.45f, 11, 3.15f, 8.25f, 4.15f, 6.5f, 8, 6.5f);
            body.CloseFigure();
            g.FillPath(fill, body);
            g.DrawPath(outline, body);
            g.DrawLine(outline, 5.65f, 11.65f, 9.45f, 11.65f);
            g.DrawLine(outline, 7.55f, 9.75f, 7.55f, 13.55f);
            foreach (PointF point in new[] { new PointF(16.65f, 9.65f), new PointF(18.65f, 11.65f),
                new PointF(16.65f, 13.65f), new PointF(14.65f, 11.65f) })
                g.FillEllipse(button, point.X - .79f, point.Y - .79f, 1.58f, 1.58f);
        }
    }

    private static void Keyboard(Graphics g, Pen outline, Brush fill)
    {
        using (var body = Drawing.Rounded(new RectangleF(2.25f, 5.75f, 19.5f, 12.5f), 2.45f))
        {
            g.FillPath(fill, body);
            g.DrawPath(outline, body);
        }
        foreach (float x in new[] { 5.7f, 9.6f, 13.5f, 17.4f })
            g.DrawLine(outline, x, 10, x + .9f, 10);
        g.DrawLine(outline, 5.7f, 14.05f, 6.6f, 14.05f);
        g.DrawLine(outline, 9.05f, 14.05f, 14.95f, 14.05f);
        g.DrawLine(outline, 17.4f, 14.05f, 18.3f, 14.05f);
    }
}
