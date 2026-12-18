namespace Sonr.App;

internal sealed class AboutPanel : Panel
{
    private const int PagePadding = 24;
    private const int SideColumnWidth = 230;
    private const int SideGap = 24;
    private const float BodySize = 11F;
    private const float SectionSize = 11F;
    private const int PortraitSize = 104;
    private const int SocialWidth = 178;
    private const int SocialIconSize = 24;
    private readonly AboutInfo _info = AboutInfo.Create();
    private readonly Action<string> _open;
    private readonly float _scale;
    private readonly float _fontScale;
    private readonly TableLayoutPanel _columns;
    private readonly Panel _left;
    private readonly List<Label> _paragraphs = [];
    private readonly List<Label> _headingLabels = [];
    private int _titleIndent;
    private int _lastTextWidth = -1;
    public event EventHandler? BackRequested;

    internal AboutPanel(Action<string> open, float? dpiScale = null)
    {
        _open = open;
        var systemScale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        _scale = dpiScale is > 0 ? dpiScale.Value : systemScale;
        _fontScale = _scale / systemScale;
        AutoScroll = false;
        BackColor = SystemColors.Control;
        Font = new Font("Segoe UI", 9F * _fontScale);
        _columns = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Padding = new Padding(S(PagePadding)), BackColor = SystemColors.Control,
            AutoScroll = false, Margin = Padding.Empty
        };
        _columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(SideColumnWidth)));
        _left = new Panel
        {
            Dock = DockStyle.Fill, AutoScroll = false, Margin = new Padding(0, 0, S(SideGap), 0),
            Padding = Padding.Empty
        };
        _columns.Controls.Add(_left, 0, 0);
        _columns.Controls.Add(BuildSide(), 1, 0);
        BuildText();
        Controls.Add(_columns);
        _columns.Resize += (_, _) => UpdateParagraphWidths();
        _left.Resize += (_, _) => UpdateParagraphWidths();
        Resize += (_, _) => UpdateParagraphWidths();
        UpdateParagraphWidths();
    }

    private int S(int logical) => (int)Math.Round(logical * _scale, MidpointRounding.AwayFromZero);
    private Font FontOf(float size, FontStyle style) => new("Segoe UI", size * _fontScale, style);

    private void BuildText()
    {
        var content = new List<Control>();
        var heading = BuildHeading();
        content.Add(heading);
        content.Add(Paragraph(_info.Description));
        content.Add(Paragraph(_info.Focus));
        content.Add(Section("Lo que hace"));
        content.Add(Paragraph(_info.WhatIDo));
        content.Add(Section("Pila tecnológica"));
        content.Add(Paragraph(_info.TechStack));
        content.Add(Paragraph(_info.Copyright, SystemColors.GrayText));
        // En un Panel con Dock = Top los controles añadidos al final quedan arriba.
        for (var i = content.Count - 1; i >= 0; i--) _left.Controls.Add(content[i]);
    }

    private Control BuildHeading()
    {
        var iconSize = S(32);
        var titleFont = FontOf(20F, FontStyle.Bold);
        var versionFont = FontOf(10F, FontStyle.Regular);
        var titleHeight = Math.Max(iconSize, titleFont.Height);
        var headingHeight = titleHeight + versionFont.Height + S(8);
        _titleIndent = iconSize + S(10);
        var heading = new Panel
        {
            Dock = DockStyle.Top, Height = headingHeight, AutoScroll = false,
            Margin = Padding.Empty, Padding = Padding.Empty
        };
        var icon = new PictureBox
        {
            Image = EmbeddedAssets.Image("favicon.png"), Size = new Size(iconSize, iconSize),
            SizeMode = PictureBoxSizeMode.Zoom,
            Location = new Point(0, Math.Max(0, (titleHeight - iconSize) / 2))
        };
        var title = Caption(_info.Title, 20F, FontStyle.Bold);
        title.Location = new Point(_titleIndent, Math.Max(0, (titleHeight - title.Font.Height) / 2));
        var version = Caption(_info.Version, 10F, FontStyle.Regular, SystemColors.GrayText);
        version.Location = new Point(_titleIndent, titleHeight + S(2));
        _headingLabels.Add(title);
        _headingLabels.Add(version);
        heading.Controls.Add(icon);
        heading.Controls.Add(title);
        heading.Controls.Add(version);
        return heading;
    }

    private Label Section(string text)
    {
        var label = Caption(text, SectionSize, FontStyle.Bold);
        label.Dock = DockStyle.Top;
        label.Padding = new Padding(0, S(12), 0, S(2));
        _paragraphs.Add(label);
        return label;
    }

    private Label Paragraph(string text, Color? color = null)
    {
        var label = Caption(text, BodySize, FontStyle.Regular, color);
        label.Dock = DockStyle.Top;
        label.Padding = new Padding(0, S(2), 0, S(6));
        _paragraphs.Add(label);
        return label;
    }

    private void UpdateParagraphWidths()
    {
        var actual = _left.ClientSize.Width;
        if (actual <= 0)
            actual = Math.Max(S(160), ClientSize.Width - _columns.Padding.Horizontal - S(SideColumnWidth) - S(SideGap));
        var width = Math.Max(S(160), actual);
        if (width == _lastTextWidth) return;
        _lastTextWidth = width;
        foreach (var label in _paragraphs) label.MaximumSize = new Size(width, 0);
        var headingWidth = Math.Max(S(80), width - _titleIndent);
        foreach (var label in _headingLabels) label.MaximumSize = new Size(headingWidth, 0);
    }

    private Control BuildSide()
    {
        var side = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
        };
        side.Controls.Add(new CircularPortrait
        {
            Portrait = EmbeddedAssets.Image("luis.jpg"), Size = new Size(S(PortraitSize), S(PortraitSize)),
            Margin = new Padding(0, 0, 0, S(6))
        });
        side.Controls.Add(WithMargin(Caption(_info.Author, BodySize, FontStyle.Bold), new Padding(0, 0, 0, S(4))));
        side.Controls.Add(WithMargin(Caption("Contacto", SectionSize, FontStyle.Bold), new Padding(0, S(8), 0, S(2))));
        AddSocial(side, "whatsapp.png", "WhatsApp", _info.WhatsApp);
        AddSocial(side, "outlook.png", "Correo", _info.Email);
        AddSocial(side, "github.png", "GitHub", _info.GitHub);
        AddSocial(side, "linkedin.png", "LinkedIn", _info.LinkedIn);
        var back = new Button
        {
            Text = "Volver", AutoSize = false,
            Size = new Size(ButtonWidth("Volver"), S(MainForm.BtnH)),
            UseVisualStyleBackColor = true, Margin = new Padding(0, S(14), 0, 0),
            AccessibleName = "Volver a los módulos de Sonr"
        };
        back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        side.Controls.Add(back);
        return side;
    }

    private void AddSocial(Control parent, string imageName, string text, string url)
    {
        using var original = EmbeddedAssets.Image(imageName);
        var iconSize = S(SocialIconSize);
        var icon = new Bitmap(original, new Size(iconSize, iconSize));
        var button = new Button
        {
            Text = text, Image = icon, ImageAlign = ContentAlignment.MiddleLeft,
            TextAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText,
            AutoSize = false, Size = new Size(S(SocialWidth), S(MainForm.BtnH)),
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, BackColor = SystemColors.Control,
            Cursor = Cursors.Hand, TabStop = true, AccessibleRole = AccessibleRole.Link,
            AccessibleName = text, Margin = new Padding(0, S(3), 0, S(3)),
            Padding = new Padding(S(6), 0, S(6), 0)
        };
        button.FlatAppearance.BorderColor = SystemColors.ControlDark;
        button.FlatAppearance.MouseOverBackColor = SystemColors.Highlight;
        button.FlatAppearance.MouseDownBackColor = SystemColors.ControlDark;
        button.Click += (_, _) => _open(url);
        parent.Controls.Add(button);
    }

    private int ButtonWidth(string text) =>
        Math.Max(S(78), TextRenderer.MeasureText(text, Font).Width + S(24));

    private static Label WithMargin(Label label, Padding margin)
    {
        label.Margin = margin;
        return label;
    }

    private Label Caption(string text, float size, FontStyle style, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = FontOf(size, style),
        ForeColor = color ?? SystemColors.ControlText, BackColor = Color.Transparent,
        Margin = Padding.Empty, Padding = Padding.Empty
    };
}
