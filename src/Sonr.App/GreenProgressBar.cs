namespace Sonr.App;

internal sealed class GreenProgressBar : Control
{
    private int _value;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 100); Invalidate(); }
    }

    public GreenProgressBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Height = 22;
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        e.Graphics.FillRectangle(SystemBrushes.ControlLight, outer);
        var fillWidth = (int)Math.Round((Width - 2) * (_value / 100d));
        if (fillWidth > 0)
            using (var brush = new SolidBrush(Color.FromArgb(0, 168, 38)))
                e.Graphics.FillRectangle(brush, 1, 1, fillWidth, Height - 2);
        e.Graphics.DrawRectangle(SystemPens.ControlDark, outer);
    }
}
