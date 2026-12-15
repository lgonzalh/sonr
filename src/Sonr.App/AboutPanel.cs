namespace Sonr.App;

internal sealed class AboutPanel : Panel
{
    private readonly AboutInfo _info = AboutInfo.Create();
    private readonly Action<string> _open;
    public event EventHandler? BackRequested;

    public AboutPanel(Action<string> open)
    {
        _open = open;
        BackColor = SystemColors.Control;
        AutoScroll = false;
        var columns = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Padding = new Padding(34, 16, 34, 12), BackColor = SystemColors.Control
        };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        columns.Controls.Add(BuildText(), 0, 0);
        columns.Controls.Add(BuildSide(), 1, 0);
        Controls.Add(columns);
    }

    private Control BuildText()
    {
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = false, ColumnCount = 1, Margin = new Padding(0, 0, 28, 0) };
        var heading = new TableLayoutPanel { Height = 88, Dock = DockStyle.Top, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 0, 3) };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        var titleRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var icon = new PictureBox { Image = EmbeddedAssets.Image("favicon.png"), Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 4, 10, 0) };
        var title = Caption(_info.Title, 20, FontStyle.Bold);
        title.Margin = new Padding(0, 1, 0, 0);
        titleRow.Controls.AddRange([icon, title]);
        var version = Caption(_info.Version, 10, FontStyle.Regular, SystemColors.GrayText);
        version.Margin = new Padding(44, 0, 0, 0);
        heading.Controls.Add(titleRow, 0, 0);
        heading.Controls.Add(version, 0, 1);
        content.Controls.Add(heading);
        content.Controls.Add(Paragraph(_info.Description, 11.5F));
        content.Controls.Add(Paragraph(_info.Focus, 11.5F));
        content.Controls.Add(Section("Lo que hago"));
        content.Controls.Add(Paragraph(_info.WhatIDo, 11F));
        content.Controls.Add(Section("Pila tecnológica"));
        content.Controls.Add(Paragraph(_info.TechStack, 10.5F));
        content.Controls.Add(Paragraph(_info.Copyright, 9.5F, top: 14));
        return content;
    }

    private Control BuildSide()
    {
        var side = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = false, ColumnCount = 1, Margin = Padding.Empty };
        var portrait = new CircularPortrait { Portrait = EmbeddedAssets.Image("luis.jpg"), Size = new Size(104, 104), Margin = new Padding(0, 4, 0, 8) };
        side.Controls.Add(portrait);
        side.Controls.Add(Paragraph(_info.Author, 11F, FontStyle.Bold, top: 0, bottom: 4));
        side.Controls.Add(Paragraph("Contacto", 10F, FontStyle.Bold, top: 4, bottom: 4));
        AddSocial(side, "whatsapp.png", "WhatsApp", _info.WhatsApp);
        AddSocial(side, "outlook.png", "Correo", _info.Email);
        AddSocial(side, "github.png", "GitHub", _info.GitHub);
        AddSocial(side, "linkedin.png", "LinkedIn", _info.LinkedIn);
        var back = new Button
        {
            Text = "Volver", Size = new Size(112, 32), UseVisualStyleBackColor = true,
            Margin = new Padding(0, 16, 0, 0), AccessibleName = "Volver a los módulos de Sonr"
        };
        back.Click += (_, _) => BackRequested?.Invoke(this, EventArgs.Empty);
        side.Controls.Add(back);
        return side;
    }

    private void AddSocial(TableLayoutPanel parent, string imageName, string text, string url)
    {
        using var original = EmbeddedAssets.Image(imageName);
        var icon = new Bitmap(original, new Size(24, 24));
        var button = new Button
        {
            Text = text, Image = icon, ImageAlign = ContentAlignment.MiddleLeft,
            TextAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText,
            Size = new Size(178, 36), UseVisualStyleBackColor = true, AccessibleName = text,
            Margin = new Padding(0, 3, 0, 3), Padding = new Padding(4, 0, 0, 0)
        };
        button.Click += (_, _) => _open(url);
        parent.Controls.Add(button);
    }

    private static Label Section(string text)
    {
        var label = Caption(text, 13, FontStyle.Bold);
        label.AutoSize = true;
        label.Margin = new Padding(0, 13, 0, 2);
        return label;
    }

    private static Label Paragraph(string text, float size, FontStyle style = FontStyle.Regular, Color? color = null, int top = 0, int bottom = 6)
    {
        var label = Caption(text, size, style, color ?? SystemColors.ControlText);
        label.AutoSize = true;
        label.MaximumSize = new Size(760, 0);
        label.Margin = new Padding(0, top, 0, bottom);
        return label;
    }

    private static Label Caption(string text, float size, FontStyle style, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = new Font("Segoe UI", size, style),
        ForeColor = color ?? SystemColors.ControlText, BackColor = Color.Transparent
    };
}
