using System.Drawing.Drawing2D;

namespace Sonr.App;

internal sealed class CircularPortrait : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Image? Portrait { get; set; }
    public CircularPortrait()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Portrait is null) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        path.AddEllipse(1, 1, Width - 3, Height - 3);
        var old = e.Graphics.Clip;
        e.Graphics.SetClip(path);
        e.Graphics.DrawImage(Portrait, new Rectangle(0, 0, Width, Height));
        e.Graphics.Clip = old;
        using var pen = new Pen(SystemColors.ControlDark, 1);
        e.Graphics.DrawEllipse(pen, 1, 1, Width - 3, Height - 3);
    }
}
