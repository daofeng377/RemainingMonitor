using System.Drawing;
using System.Windows.Forms;

internal sealed class CornerSnapGuide : Form
{
    internal CornerSnapGuide()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            const int layered = 0x00080000, transparent = 0x00000020, noActivate = 0x08000000, toolWindow = 0x00000080;
            parameters.ExStyle |= layered | transparent | noActivate | toolWindow;
            return parameters;
        }
    }

    internal void Present(Form owner, Rectangle bounds, Bitmap image)
    {
        Bounds = bounds;
        Native.PresentLayered(Handle, image, bounds.Location);
        if (!Visible) Show(owner);
    }

    protected override void WndProc(ref Message message)
    {
        // Present has already set the size of the bitmap for the target monitor.
        if (message.Msg != 0x02E0) base.WndProc(ref message);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }
}
