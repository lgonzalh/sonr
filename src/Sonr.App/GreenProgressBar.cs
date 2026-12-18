namespace Sonr.App;

internal sealed class GreenProgressBar : Control
{
    private int _value;
    private bool _indeterminate;
    private int _phase;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 100); Invalidate(); }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Indeterminate
    {
        get => _indeterminate;
        set { _indeterminate = value; _phase = 0; Invalidate(); }
    }

    public void AdvanceAnimation()
    {
        if (!_indeterminate) return;
        _phase = (_phase + 7) % 100;
        Invalidate();
    }

    public GreenProgressBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Height = 14;
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        e.Graphics.FillRectangle(SystemBrushes.ControlLight, outer);
        var fillWidth = _indeterminate ? Math.Max(24, (Width - 2) / 4) : (int)Math.Round((Width - 2) * (_value / 100d));
        var fillLeft = _indeterminate ? (int)((Width - 2 - fillWidth) * (_phase / 100d)) : 1;
        if (fillWidth > 0)
            using (var brush = new SolidBrush(Color.FromArgb(0, 168, 38)))
                e.Graphics.FillRectangle(brush, fillLeft, 1, fillWidth, Height - 2);
        e.Graphics.DrawRectangle(SystemPens.ControlDark, outer);
    }
}
