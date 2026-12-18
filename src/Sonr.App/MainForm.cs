using System.Diagnostics;
using System.Runtime.InteropServices;
using Sonr.Core;

namespace Sonr.App;

public sealed class MainForm : Form
{
    internal const int BtnH = 28;
    private const int BarH = 14;
    private const int BarValueColumnWidth = 56;
    private const int VisibleVideoRows = 3;
    private const int WindowLogicalWidth = 1084;
    private const int GroupPadXLogical = 10;
    private const int GroupPadYLogical = 4;
    private readonly AppPaths _paths = new();
    private readonly JobStore _store;
    private readonly FfmpegExtractor _extractor;
    private readonly MediaTools _tools;
    private readonly MeetingProcessor _processor;
    private readonly LlamaLocalAnalyzer _llmAnalyzer;
    private readonly ModelCompatibilityValidator _modelValidator;
    private readonly CertificateStore _certificateStore;
    private readonly IProcessMetricsProvider _metrics = new ProcessTreeMetricsProvider();
    private readonly System.Windows.Forms.Timer _metricsTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _microTimer = new() { Interval = 100 };
    private readonly List<JobRecord> _jobs = [];
    private readonly Dictionary<Guid, DateTimeOffset> _started = [];
    private readonly ImageList _videoRowImages = new() { ColorDepth = ColorDepth.Depth32Bit };
    private Bitmap? _videoRowSpacer;

    private Panel _mainView = null!, _about = null!;
    private ListView _videoList = null!;
    private Button _add = null!, _remove = null!, _clear = null!, _start = null!, _pause = null!, _cancel = null!;
    private Button _generateSummary = null!;
    private Button _openFolder = null!;
    private ComboBox _language = null!, _llmModels = null!;
    private Button _chooseLlmFolder = null!, _browseOutput = null!;
    private CheckBox _diagram = null!, _timestamps = null!;
    private TextBox _output = null!;
    private Label _queueSummary = null!, _activeTask = null!, _times = null!, _resultStatus = null!, _stagePercent = null!, _globalCaption = null!, _globalPercent = null!, _microLabel = null!, _microPercent = null!;
    private ToolStripStatusLabel _messageStatus = null!, _aboutStatus = null!, _ramStatus = null!, _cpuStatus = null!;
    private readonly ToolTip _validationTooltip = new();
    private GreenProgressBar _stageBar = null!, _globalBar = null!, _microBar = null!;
    private GreenProgressBar _validationBar = null!;
    private Label _validationName = null!, _validationStatus = null!, _validationCurrent = null!, _validationPercent = null!;
    private string? _llmFolder, _selectedLlmPath;
    private ModelValidationCertificate? _validationCertificate;
    private CancellationTokenSource? _validationCts;
    private Task? _validationTask;
    private bool _loadingModels;
    private int _validationGeneration;
    private double _validationPercentValue;
    private MicroTaskSnapshot? _microSnapshot;
    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private bool _pauseRequested;
    private bool _allowClose;
    private bool _sleepBlocked;
    private float _dpiScale = 1f;
    private float _fontScale = 1f;
    private int _statusHeight;
    private int _barValueWidth;
    private int _barHeight;
    private int _barRowHeight;
    private int _titleRowHeight;
    private int _barGap;
    private int _boxGap;
    private int _groupPadX;
    private int _groupPadY;
    private int _buttonHeight;
    private int _videoRowHeight;
    private int _videoHeaderHeight;
    private int _videoListHeight;
    private int _videoFixedColumns;
    private int _processLeftWidth;
    private int _videosBoxHeight, _optionsBoxHeight, _processBoxHeight, _resultsBoxHeight;
    private TableLayoutPanel _mainLayout = null!, _rootLayout = null!;

    public MainForm() : this(null) { }

    internal MainForm(float? dpiScaleOverride)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        var systemScale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        _dpiScale = dpiScaleOverride is > 0 ? dpiScaleOverride.Value : systemScale;
        _fontScale = _dpiScale / systemScale;
        Text = "Sonr";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9F * _fontScale);
        BackColor = SystemColors.Control;
        AllowDrop = true;
        _statusHeight = S(26);
        _buttonHeight = S(BtnH);
        _barValueWidth = S(BarValueColumnWidth);
        _barHeight = S(BarH);
        _titleRowHeight = Font.Height;
        _barRowHeight = Math.Max(_barHeight, Font.Height);
        _barGap = S(4);
        _boxGap = S(4);
        _groupPadX = S(GroupPadXLogical);
        _groupPadY = S(GroupPadYLogical);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _paths.EnsureCreated();
        _store = new JobStore(_paths);
        _tools = new MediaTools(_paths);
        _extractor = new FfmpegExtractor(_tools);
        _llmAnalyzer = new LlamaLocalAnalyzer(_paths);
        _processor = new MeetingProcessor(_paths, _store, _extractor, new LocalWhisperEngine(_tools), _llmAnalyzer);
        _modelValidator = new ModelCompatibilityValidator(_paths, _llmAnalyzer);
        _certificateStore = new CertificateStore(_paths);
        _processor.ProgressChanged += (_, snapshot) => UpdateProgress(snapshot);

        BuildWindow();
        _metricsTimer.Tick += (_, _) => UpdateMetrics();
        _metricsTimer.Start();
        _microTimer.Tick += (_, _) => { _microBar?.AdvanceAnimation(); _validationBar?.AdvanceAnimation(); };
        _microTimer.Start();
        UpdateMetrics();
        RestoreModelSettings();
        RefreshJobs();
        FormClosing += MainForm_FormClosing;
        FormClosed += (_, _) => { CancelValidation(); _validationTooltip.Dispose(); _modelValidator.Dispose(); _llmAnalyzer.Dispose(); _metricsTimer.Stop(); _metricsTimer.Dispose(); _microTimer.Stop(); _microTimer.Dispose(); _metrics.Dispose(); _videoRowImages.Dispose(); _videoRowSpacer?.Dispose(); _paths.CleanupSession(); };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) => await AddFilesAsync((string[])e.Data!.GetData(DataFormats.FileDrop)!);
        UpdateControls();
    }

    private int S(int logical) => (int)Math.Round(logical * _dpiScale, MidpointRounding.AwayFromZero);
    private int ButtonHeight => _buttonHeight;
    private int GroupOverhead(GroupBox box) => box.Padding.Top + box.Font.Height + box.Padding.Bottom;
    private int ButtonWidth(string text) => Math.Max(S(72), TextRenderer.MeasureText(text, Font).Width + S(24));
    private Button Button(string text, EventHandler click) => MakeButton(text, ButtonWidth(text), click);
    private Button ProcessButton(string text, int width, EventHandler click) => MakeButton(text, width, click);
    private Button MakeButton(string text, int width, EventHandler click)
    {
        var button = new Button
        {
            Text = text, AutoSize = false, Size = new Size(width, _buttonHeight), Font = Font,
            UseVisualStyleBackColor = true, Margin = Padding.Empty, Padding = Padding.Empty
        };
        button.Click += click;
        return button;
    }

    private void BuildWindow()
    {
        _rootLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty, Padding = Padding.Empty, AutoScroll = false };
        _rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _statusHeight));

        var content = new Panel { Dock = DockStyle.Fill, AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty };
        _mainView = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(7), S(6), S(7), S(5)), AutoScroll = false, Margin = Padding.Empty };
        _about = new AboutPanel(OpenExternal, _dpiScale) { Dock = DockStyle.Fill, Visible = false };
        ((AboutPanel)_about).BackRequested += (_, _) => ShowAbout(false);
        content.Controls.Add(_mainView);
        content.Controls.Add(_about);
        _rootLayout.Controls.Add(content, 0, 0);
        _rootLayout.Controls.Add(BuildStatusBar(), 0, 1);
        Controls.Add(_rootLayout);
        BuildMainView();
    }

    private Control BuildStatusBar()
    {
        var status = new StatusStrip { Dock = DockStyle.Fill, AutoSize = false, Height = _statusHeight, SizingGrip = false, BackColor = SystemColors.Control, Font = Font, Margin = Padding.Empty };
        _ramStatus = new ToolStripStatusLabel("RAM: calculando") { AutoSize = false, Width = TextRenderer.MeasureText("RAM: 88.8 GB · hijos 88.8 GB", Font).Width + S(16) };
        _cpuStatus = new ToolStripStatusLabel("CPU: calculando") { AutoSize = false, Width = TextRenderer.MeasureText("CPU: 100 %", Font).Width + S(16) };
        _messageStatus = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        _aboutStatus = new ToolStripStatusLabel("ⓘ Acerca de") { AutoSize = true, IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline, ToolTipText = "Acerca de Sonr", Alignment = ToolStripItemAlignment.Right, Margin = new Padding(0, 0, 8, 0) };
        _aboutStatus.Click += (_, _) => ShowAbout(!_about.Visible);
        status.Items.Add(_ramStatus);
        status.Items.Add(new ToolStripSeparator());
        status.Items.Add(_cpuStatus);
        status.Items.Add(new ToolStripSeparator());
        status.Items.Add(_messageStatus);
        status.Items.Add(_aboutStatus);
        return status;
    }

    private void BuildMainView()
    {
        _mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        _mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var videos = BuildVideos();
        var process = BuildProcess();
        var options = BuildOptions();
        var results = BuildResults();
        videos.Margin = new Padding(0, 0, 0, _boxGap);
        options.Margin = new Padding(0, 0, 0, _boxGap);
        process.Margin = new Padding(0, 0, 0, _boxGap);
        results.Margin = Padding.Empty;
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _videosBoxHeight + _boxGap));
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _optionsBoxHeight + _boxGap));
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _processBoxHeight + _boxGap));
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, _resultsBoxHeight));
        _mainLayout.Controls.Add(videos, 0, 0);
        _mainLayout.Controls.Add(options, 0, 1);
        _mainLayout.Controls.Add(process, 0, 2);
        _mainLayout.Controls.Add(results, 0, 3);
        _mainView.Controls.Add(_mainLayout);
        var rowsHeight = _videosBoxHeight + _optionsBoxHeight + _processBoxHeight + _resultsBoxHeight + _boxGap * 3;
        var clientHeight = _statusHeight + _mainView.Padding.Vertical + rowsHeight;
        ClientSize = new Size(S(WindowLogicalWidth), clientHeight);
        MinimumSize = Size;
        MaximumSize = Size;
        _rootLayout.RowStyles[0].Height = Math.Max(0, ClientSize.Height - _statusHeight);
        _rootLayout.PerformLayout();
        _mainLayout.PerformLayout();
    }

    private Control BuildVideos()
    {
        _videoList = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            AllowDrop = true, Font = new Font("Segoe UI", 8.25F * _fontScale), Scrollable = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = Padding.Empty
        };
        _videoRowHeight = _videoList.Font.Height + 6;
        var imageHeight = Math.Max(1, _videoRowHeight - 1);
        _videoRowImages.ImageSize = new Size(1, imageHeight);
        _videoRowSpacer = new Bitmap(1, imageHeight);
        _videoRowImages.Images.Add(_videoRowSpacer);
        _videoList.SmallImageList = _videoRowImages;
        var metrics = MeasureListView(_videoList.Font, _videoRowImages.ImageSize);
        _videoHeaderHeight = metrics.HeaderHeight;
        _videoListHeight = metrics.ChromeHeight + _videoHeaderHeight + VisibleVideoRows * _videoRowHeight;
        int colNum = S(36), colDuration = S(85), colStatus = S(150), colProgress = S(80), colRemaining = S(105);
        _videoFixedColumns = colNum + colDuration + colStatus + colProgress + colRemaining;
        _videoList.Columns.Add("#", colNum);
        _videoList.Columns.Add("Archivo", S(300));
        _videoList.Columns.Add("Duración", colDuration);
        _videoList.Columns.Add("Estado", colStatus);
        _videoList.Columns.Add("Avance", colProgress);
        _videoList.Columns.Add("Restante", colRemaining);
        _videoList.Resize += (_, _) => AdjustVideoColumns();
        _videoList.SelectedIndexChanged += (_, _) => UpdateControls();

        _add = Button("Agregar videos…", (_, _) => ChooseVideos());
        _remove = Button("Quitar", async (_, _) => await RemoveSelectedAsync());
        _clear = Button("Limpiar lista", (_, _) => ClearList());
        _add.Margin = new Padding(0, 0, S(6), 0);
        _remove.Margin = new Padding(0, 0, S(6), 0);
        _clear.Margin = new Padding(0, 0, S(6), 0);
        _queueSummary = new Label
        {
            AutoSize = true, Font = Font, ForeColor = SystemColors.GrayText, Text = "0 videos · 00:00:00 de audio en total",
            Margin = new Padding(S(16), Math.Max(0, (_buttonHeight - Font.Height) / 2), 0, 0)
        };
        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
        };
        top.Controls.AddRange([_add, _remove, _clear, _queueSummary]);

        var box = new GroupBox
        {
            Text = "1. Videos", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, _buttonHeight));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, _videoListHeight));
        host.Controls.Add(top, 0, 0);
        host.Controls.Add(_videoList, 0, 1);
        box.Controls.Add(host);
        _videosBoxHeight = GroupOverhead(box) + _buttonHeight + _videoListHeight;
        AdjustVideoColumns();
        return box;
    }

    private static (int HeaderHeight, int ChromeHeight) MeasureListView(Font font, Size imageSize)
    {
        var probe = new ListView
        {
            View = View.Details, Font = font, Scrollable = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Size = new Size(400, 120)
        };
        var images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = imageSize };
        var bitmap = new Bitmap(imageSize.Width, imageSize.Height);
        try
        {
            images.Images.Add(bitmap);
            probe.SmallImageList = images;
            probe.Columns.Add("A", 100);
            probe.Items.Add("x");
            probe.CreateControl();
            return (probe.Items[0].Bounds.Y, probe.Height - probe.ClientSize.Height);
        }
        finally
        {
            probe.Dispose();
            images.Dispose();
            bitmap.Dispose();
        }
    }

    private void AdjustVideoColumns()
    {
        if (_videoList is null || _videoList.Columns.Count < 2) return;
        var clientWidth = _videoList.ClientSize.Width;
        if (clientWidth <= 0)
            clientWidth = Math.Max(S(320), S(WindowLogicalWidth) - _mainView.Padding.Horizontal - _groupPadX * 2 - 4);
        _videoList.Columns[1].Width = Math.Max(S(160), clientWidth - _videoFixedColumns - 1);
    }

    private Control BuildOptions()
    {
        var box = new GroupBox
        {
            Text = "2. Opciones", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _llmModels = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Font };
        _llmModels.SelectedIndexChanged += async (_, _) => await ModelSelectionChangedAsync();
        _chooseLlmFolder = Button("Elegir carpeta…", (_, _) => ChooseModelFolder());
        var llmField = BuildField("LLM Local", _llmModels, _chooseLlmFolder, S(16));

        _language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Font };
        _language.Items.AddRange(["Detección automática", "Español"]);
        _language.SelectedIndex = 0;
        var languageField = BuildField("Idioma", _language, null, S(16));

        _output = new TextBox { Text = _paths.DefaultOutputDirectory, Font = Font };
        _browseOutput = Button("Examinar…", (_, _) => ChooseOutput());
        var outputField = BuildField("Carpeta de salida", _output, _browseOutput, 0);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(380) + S(16)));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(190) + S(16)));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight + _buttonHeight));
        fields.Controls.Add(llmField, 0, 0);
        fields.Controls.Add(languageField, 1, 0);
        fields.Controls.Add(outputField, 2, 0);

        var validation = new GroupBox
        {
            Text = "Validación del modelo escogido", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var validationHost = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        var spacer = Math.Max(0, _processLeftWidth - _groupPadX);
        validationHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, spacer));
        validationHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        validationHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(200)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, _barRowHeight));
        _validationName = new Label
        {
            Text = "Sin modelo", AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill,
            Font = new Font(Font, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty
        };
        _validationCurrent = new Label
        {
            Text = "Seleccione un archivo GGUF para validarlo.", AutoSize = false, AutoEllipsis = true,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(S(8), 0, S(8), 0)
        };
        _validationStatus = new Label
        {
            Text = "Sin modelo", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(S(8), 0, 0, 0)
        };
        grid.Controls.Add(_validationName, 0, 0);
        grid.Controls.Add(_validationCurrent, 1, 0);
        grid.Controls.Add(_validationStatus, 2, 0);
        _validationTooltip.SetToolTip(_validationCurrent, _validationCurrent.Text);
        _validationTooltip.SetToolTip(_validationName, _validationName.Text);
        _validationBar = new GreenProgressBar();
        _validationPercent = PercentLabel("0 %");
        var barLine = BuildBarLine(_validationBar, _validationPercent);
        grid.Controls.Add(barLine, 0, 1);
        grid.SetColumnSpan(barLine, 3);
        validationHost.Controls.Add(grid, 1, 0);
        validation.Controls.Add(validationHost);
        var validationHeight = GroupOverhead(validation) + _titleRowHeight + _barRowHeight;

        var optionsLineHeight = _titleRowHeight + _buttonHeight;
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, optionsLineHeight));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, _boxGap));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, validationHeight));
        host.Controls.Add(fields, 0, 0);
        host.Controls.Add(validation, 0, 2);
        box.Controls.Add(host);
        _optionsBoxHeight = GroupOverhead(box) + optionsLineHeight + _boxGap + validationHeight;
        return box;
    }

    private Control BuildField(string caption, Control main, Control? trailing, int rightGap)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = Padding.Empty,
            Margin = new Padding(0, 0, rightGap, 0), AutoScroll = false
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, _buttonHeight));
        var label = new Label { Text = caption, AutoSize = true, Font = Font, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
        panel.Controls.Add(label, 0, 0);
        if (trailing is null)
        {
            main.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            main.Margin = Padding.Empty;
            panel.Controls.Add(main, 0, 1);
        }
        else
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, trailing.Width));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, _buttonHeight));
            main.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            main.Margin = new Padding(0, 0, S(6), 0);
            trailing.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            trailing.Margin = Padding.Empty;
            row.Controls.Add(main, 0, 0);
            row.Controls.Add(trailing, 1, 0);
            panel.Controls.Add(row, 0, 1);
        }
        return panel;
    }

    private Control BuildProcess()
    {
        var box = new GroupBox
        {
            Text = "3. Proceso", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };

        var flowAWidth = new[] { "Iniciar", "Pausar", "Cancelar" }.Max(ButtonWidth);
        _start = ProcessButton("Iniciar", flowAWidth, async (_, _) => await StartTranscriptionAsync());
        _pause = ProcessButton("Pausar", flowAWidth, async (_, _) => await PauseAsync());
        _cancel = ProcessButton("Cancelar", flowAWidth, (_, _) => CancelWork());
        _timestamps = new CheckBox
        {
            Text = "Marcas de tiempo", AutoSize = true, Font = Font, Checked = false,
            Margin = Padding.Empty
        };
        var flowAButtonsWidth = flowAWidth * 3 + S(6) * 2 + S(12) + _timestamps.Width;

        _generateSummary = ProcessButton("Generar resumen", TextRenderer.MeasureText("Generar resumen", Font).Width + S(28), async (_, _) => await GenerateSummaryAndDiagramAsync());
        _diagram = new CheckBox
        {
            Text = "Diagrama de proceso", AutoSize = true, Font = Font, Checked = false,
            Margin = Padding.Empty
        };
        var flowBButtonsWidth = _generateSummary.Width + S(12) + _diagram.Width;

        var flowButtonsWidth = Math.Max(flowAButtonsWidth, flowBButtonsWidth);
        // La columna izquierda debe ser lo bastante ancha para que boton y casilla quepan en la misma linea,
        // incluyendo el relleno del GroupBox. Si alguna vez no cabe, el FlowLayoutPanel deja la casilla debajo.
        var leftWidth = flowButtonsWidth + 2 * _groupPadX + S(10);
        _processLeftWidth = leftWidth;

        _microLabel = TitleLabel("Subtarea actual: —");
        _microBar = new GreenProgressBar();
        _microPercent = PercentLabel("—");
        _activeTask = TitleLabel("Tarea actual: —");
        _stageBar = new GreenProgressBar();
        _stagePercent = PercentLabel("—");
        _globalCaption = TitleLabel("Progreso global: —");
        _globalBar = new GreenProgressBar();
        _globalPercent = PercentLabel("—");
        _times = TitleLabel("Transcurrido — · Restante ≈ — · Fin estimado — · Velocidad —");

        var bars = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 10, Padding = new Padding(0, 0, _groupPadX, 0),
            Margin = Padding.Empty, AutoScroll = false
        };
        bars.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barGap));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barGap));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barRowHeight));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _barGap));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, _titleRowHeight));
        bars.Controls.Add(_microLabel, 0, 0);
        bars.Controls.Add(BuildBarLine(_microBar, _microPercent), 0, 1);
        bars.Controls.Add(_activeTask, 0, 3);
        bars.Controls.Add(BuildBarLine(_stageBar, _stagePercent), 0, 4);
        bars.Controls.Add(_globalCaption, 0, 6);
        bars.Controls.Add(BuildBarLine(_globalBar, _globalPercent), 0, 7);
        bars.Controls.Add(_times, 0, 9);
        var barsHeight = _titleRowHeight * 4 + _barRowHeight * 3 + _barGap * 3;

        var flowAButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
        };
        _start.Margin = new Padding(0, 0, S(6), 0);
        _pause.Margin = new Padding(0, 0, S(6), 0);
        _cancel.Margin = new Padding(0, 0, S(12), 0);
        flowAButtons.Controls.AddRange([_start, _pause, _cancel, _timestamps]);

        var flowA = new GroupBox
        {
            Text = "A. Transcripción", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var flowAHost = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        flowAHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        flowAHost.RowStyles.Add(new RowStyle(SizeType.Absolute, _buttonHeight));
        flowAHost.Controls.Add(flowAButtons, 0, 0);
        flowA.Controls.Add(flowAHost);

        var flowBButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
        };
        _generateSummary.Margin = new Padding(0, 0, S(12), 0);
        flowBButtons.Controls.AddRange([_generateSummary, _diagram]);

        var flowB = new GroupBox
        {
            Text = "B. Resumen y diagrama", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var flowBHost = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, AutoScroll = false };
        flowBHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        flowBHost.RowStyles.Add(new RowStyle(SizeType.Absolute, _buttonHeight));
        flowBHost.Controls.Add(flowBButtons, 0, 0);
        flowB.Controls.Add(flowBHost);

        var flowAHeight = GroupOverhead(flowA) + _buttonHeight;
        var flowBHeight = GroupOverhead(flowB) + _buttonHeight;

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = Padding.Empty,
            Margin = Padding.Empty, AutoScroll = false
        };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, flowAHeight));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, flowBHeight));
        left.Controls.Add(flowA, 0, 0);
        left.Controls.Add(flowB, 0, 1);

        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = Padding.Empty,
            Margin = Padding.Empty, AutoScroll = false
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, leftWidth));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, Math.Max(barsHeight, flowAHeight + flowBHeight)));
        host.Controls.Add(left, 0, 0);
        host.Controls.Add(bars, 1, 0);
        box.Controls.Add(host);
        _processBoxHeight = GroupOverhead(box) + Math.Max(barsHeight, flowAHeight + flowBHeight);
        return box;
    }

    private TableLayoutPanel BuildBarLine(GreenProgressBar bar, Label percent)
    {
        var line = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = Padding.Empty,
            Margin = Padding.Empty, AutoScroll = false
        };
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _barValueWidth));
        line.RowStyles.Add(new RowStyle(SizeType.Absolute, _barRowHeight));
        bar.Height = _barHeight;
        bar.Width = S(400);
        bar.Dock = DockStyle.None;
        bar.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        bar.Margin = new Padding(0, Math.Max(0, (_barRowHeight - _barHeight) / 2), 0, 0);
        percent.AutoSize = true;
        percent.Font = Font;
        percent.Dock = DockStyle.None;
        percent.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        percent.TextAlign = ContentAlignment.MiddleRight;
        percent.Margin = Padding.Empty;
        line.Controls.Add(bar, 0, 0);
        line.Controls.Add(percent, 1, 0);
        return line;
    }

    private Label TitleLabel(string text) => new()
    {
        Text = text, AutoSize = true, Font = Font, ForeColor = SystemColors.ControlText,
        Margin = Padding.Empty, Anchor = AnchorStyles.Left
    };

    private Label PercentLabel(string text) => new()
    {
        Text = text, AutoSize = true, Font = Font, ForeColor = SystemColors.ControlText,
        TextAlign = ContentAlignment.MiddleRight
    };

    private Control BuildResults()
    {
        var box = new GroupBox
        {
            Text = "4. Resultados del video seleccionado", Dock = DockStyle.Fill, Font = Font,
            Padding = new Padding(_groupPadX, _groupPadY, _groupPadX, _groupPadY), Margin = Padding.Empty
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
        };
        _openFolder = Button("Abrir carpeta", (_, _) => OpenOutput(""));
        _openFolder.Margin = new Padding(0, 0, S(12), 0);
        _resultStatus = new Label
        {
            AutoSize = true, Font = Font, ForeColor = Color.FromArgb(86, 104, 122),
            Margin = new Padding(0, Math.Max(0, (_buttonHeight - Font.Height) / 2), 0, 0)
        };
        flow.Controls.AddRange([_openFolder, _resultStatus]);
        box.Controls.Add(flow);
        _resultsBoxHeight = GroupOverhead(box) + _buttonHeight;
        return box;
    }

    private void ShowAbout(bool show)
    {
        _about.Visible = show;
        _mainView.Visible = !show;
        _messageStatus.Text = show ? "Acerca de Sonr" : "Listo";
    }

    private void ChooseVideos()
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Agregar videos o audios",
            Filter = "Videos y audios|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wav;*.mp3;*.m4a;*.ogg;*.flac|Todos los archivos|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) _ = AddFilesAsync(dialog.FileNames);
    }

    private async Task AddFilesAsync(IEnumerable<string> paths)
    {
        _messageStatus.Text = "Leyendo archivos…";
        foreach (var path in paths.Where(File.Exists))
        {
            if (!Supported(path)) { ShowError("Formato no admitido: " + Path.GetFileName(path)); continue; }
            try
            {
                var info = await _extractor.ProbeAsync(path, CancellationToken.None);
                if (!info.HasAudio) throw new InvalidDataException("no tiene audio");
                var job = new JobRecord { SourcePath = Path.GetFullPath(path), DisplayName = Path.GetFileName(path), DurationSeconds = info.DurationSeconds };
                _jobs.Add(job);
                await _store.SaveJobAsync(job);
            }
            catch (Exception ex)
            {
                var full = $"{Path.GetFileName(path)}: {ex.Message}";
                await _store.AppendLogAsync(Guid.Empty, full, CancellationToken.None);
                ShowError(full);
            }
        }
        RefreshJobs();
        _messageStatus.Text = "Archivos agregados";
    }

    private static bool Supported(string path) => new[] { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wav", ".mp3", ".m4a", ".ogg", ".flac" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private async Task RemoveSelectedAsync()
    {
        if (SelectedJob is not { Status: not JobStatus.Procesando } job) return;
        _jobs.Remove(job);
        RefreshJobs();
        await Task.CompletedTask;
    }

    private void ClearList()
    {
        if (_runTask is not null) return;
        _jobs.Clear();
        RefreshJobs();
        _stageBar.Value = 0;
        _globalBar.Value = 0;
        _stagePercent.Text = "0 %";
        _globalPercent.Text = "0 %";
        _activeTask.Text = "Tarea actual: —";
        _globalCaption.Text = "Progreso global: —";
        _times.Text = "Transcurrido — · Restante ≈ — · Fin estimado — · Velocidad —";
        _resultStatus.Text = "Seleccione un video";
        _messageStatus.Text = "Lista limpia; los resultados guardados no se borraron";
        ResetMicro("Sin subtarea activa");
        UpdateMetrics();
    }

    private void ChooseOutput()
    {
        using var dialog = new FolderBrowserDialog { SelectedPath = Directory.Exists(_output.Text) ? _output.Text : _paths.DefaultOutputDirectory, Description = "Carpeta donde se guardarán los resultados" };
        if (dialog.ShowDialog(this) == DialogResult.OK) _output.Text = dialog.SelectedPath;
    }

    private void RestoreModelSettings()
    {
        var settings = new ModelSettingsStore(_paths).Load();
        _llmFolder = settings.Folder;
        RefreshModelCatalog(settings.ModelPath, startSelection: true);
    }

    private void ChooseModelFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Carpeta que contiene los modelos GGUF descargados",
            SelectedPath = Directory.Exists(_llmFolder) ? _llmFolder : _paths.BaseDirectory
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _llmFolder = dialog.SelectedPath;
        new ModelSettingsStore(_paths).Save(new ModelSettings(_llmFolder, null));
        RefreshModelCatalog(null, startSelection: false);
    }

    private void RefreshModelCatalog(string? preferredPath = null, bool startSelection = false)
    {
        preferredPath ??= _selectedLlmPath;
        CancelValidation();
        _loadingModels = true;
        try
        {
            _llmModels.Items.Clear();
            var models = GgufCatalog.Find(_llmFolder);
            foreach (var model in models) _llmModels.Items.Add(model);
            var selected = models.FirstOrDefault(m => string.Equals(m.Path, preferredPath, StringComparison.OrdinalIgnoreCase))
                ?? (startSelection ? models.FirstOrDefault() : null);
            if (selected is not null)
            {
                _llmModels.SelectedItem = selected;
                _selectedLlmPath = selected.Path;
            }
            else
            {
                _selectedLlmPath = null;
                _validationCertificate = null;
                _llmAnalyzer.SetModelPath("");
                _validationName.Text = models.Count == 0 ? "Sin modelo" : "Seleccione un modelo";
                _validationTooltip.SetToolTip(_validationName, _validationName.Text);
                _validationStatus.Text = models.Count == 0 ? "Sin modelo" : "Pendiente";
                SetValidationMessage(models.Count == 0
                    ? "Descargue externamente un archivo GGUF y pulse Elegir carpeta…."
                    : "Seleccione uno de los archivos encontrados.");
                _validationBar.Indeterminate = false; _validationBar.Value = 0;
                _validationPercent.Text = "0 %";
            }
        }
        finally { _loadingModels = false; }
        if (_selectedLlmPath is not null)
        {
            _llmAnalyzer.SetModelPath(_selectedLlmPath);
            var cached = _modelValidator.FindValidCached(_selectedLlmPath);
            if (cached is not null) ApplyVerified(_selectedLlmPath, cached);
            else _ = ValidateSelectedModelAsync(_selectedLlmPath);
        }
        UpdateControls();
    }

    private async Task ModelSelectionChangedAsync()
    {
        if (_loadingModels) return;
        CancelValidation();
        _validationCertificate = null;
        _selectedLlmPath = (_llmModels.SelectedItem as LocalGguf)?.Path;
        _llmAnalyzer.SetModelPath(_selectedLlmPath ?? "");
        new ModelSettingsStore(_paths).Save(new ModelSettings(_llmFolder, _selectedLlmPath));
        ResetValidationPanel();
        UpdateControls();
        if (_selectedLlmPath is not null) await ValidateSelectedModelAsync(_selectedLlmPath);
    }

    private void CancelValidation()
    {
        _validationGeneration++;
        _validationCts?.Cancel();
        _validationCts = null;
        _validationTask = null;
    }

    private async Task ValidateSelectedModelAsync(string path)
    {
        CancelValidation();
        var generation = _validationGeneration;
        using var cts = new CancellationTokenSource();
        _validationCts = cts;
        _validationCertificate = null;
        _selectedLlmPath = path;
        _llmAnalyzer.SetModelPath(path);
        SetValidationName(path);
        _validationStatus.Text = "Validando";
        SetValidationMessage("Preparando validación del archivo…");
        _validationPercentValue = 0;
        _validationPercent.Text = "0 %";
        _validationBar.Value = 0;
        _validationBar.Indeterminate = true;
        UpdateControls();
        var progress = new Progress<ValidationProgress>(value =>
        {
            if (generation == _validationGeneration && string.Equals(value.ModelPath, _selectedLlmPath, StringComparison.OrdinalIgnoreCase))
                ApplyValidationProgress(value);
        });
        try
        {
            var task = Task.Run(() => _modelValidator.ValidateAsync(path, progress, cts.Token), cts.Token);
            _validationTask = task;
            var certificate = await task;
            if (generation != _validationGeneration) return;
            _certificateStore.Save(certificate);
            ApplyVerified(path, certificate);
        }
        catch (OperationCanceledException) { if (generation == _validationGeneration) MarkValidationCancelled(); }
        catch (Exception ex)
        {
            if (generation != _validationGeneration) return;
            await _store.AppendLogAsync(Guid.Empty, $"Validación de modelo falló para {path}: {ex.Message}", CancellationToken.None);
            _validationStatus.Text = "No apto";
            SetValidationMessage(ShortValidationMessage(ex.Message), ex.Message);
            _validationBar.Indeterminate = false;
            _validationBar.Value = (int)Math.Clamp(_validationPercentValue, 0, 100);
        }
        finally
        {
            if (ReferenceEquals(_validationCts, cts)) _validationCts = null;
            if (generation == _validationGeneration) { _validationTask = null; UpdateControls(); }
        }
    }

    private void ApplyValidationProgress(ValidationProgress value)
    {
        _validationPercentValue = Math.Clamp(value.Percent, 0, 100);
        SetValidationName(value.ModelPath);
        _validationStatus.Text = value.Status;
        SetValidationMessage(value.Message);
        _validationPercent.Text = $"{_validationPercentValue:0} %";
        _validationBar.Value = (int)_validationPercentValue;
        _validationBar.Indeterminate = value.Indeterminate;
    }

    private void SetValidationName(string? path)
    {
        var name = string.IsNullOrWhiteSpace(path) ? "Sin modelo" : Path.GetFileName(path);
        _validationName.Text = name;
        _validationTooltip.SetToolTip(_validationName, string.IsNullOrWhiteSpace(path) ? name : path);
    }

    private void SetValidationMessage(string text, string? fullMessage = null)
    {
        _validationCurrent.Text = text;
        _validationTooltip.SetToolTip(_validationCurrent, fullMessage ?? text);
    }

    private static string ShortValidationMessage(string? message)
    {
        var clean = string.Join(" ", (message ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (clean.Contains("truncad", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("incompleta", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("finish_reason", StringComparison.OrdinalIgnoreCase))
            return "No apto: respuesta incompleta (ver registro)";
        if (clean.Contains("resumen", StringComparison.OrdinalIgnoreCase))
            return "No apto: resumen de prueba incompleto (ver registro)";
        if (clean.Contains("proceso", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("diagrama", StringComparison.OrdinalIgnoreCase))
            return "No apto: diagrama de prueba incompleto (ver registro)";
        if (clean.Contains("excede 60", StringComparison.OrdinalIgnoreCase))
            return "No apto: excede 60 s";
        var label = ShortMessage(clean, "No apto: no se pudo validar (ver registro)");
        return label.Contains("finish_reason", StringComparison.OrdinalIgnoreCase)
            ? "No apto: respuesta incompleta (ver registro)"
            : label;
    }

    private static string ShortMessage(string? message, string fallback = "Error desconocido.")
    {
        var clean = string.Join(" ", (message ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        clean = clean.Replace("objeto JSON válido", "respuesta utilizable", StringComparison.OrdinalIgnoreCase)
            .Replace("JSON válido", "respuesta utilizable", StringComparison.OrdinalIgnoreCase);
        var rawStart = clean.IndexOf("Inicio:", StringComparison.Ordinal);
        if (rawStart > 0) clean = clean[..rawStart].TrimEnd(' ', '.', ':', '·');
        if (string.IsNullOrWhiteSpace(clean)) return fallback;
        if (clean.Length <= 90) return clean;
        var first = clean.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? clean;
        return first.Length <= 87 ? first + "…" : first[..87].TrimEnd() + "…";
    }

    private void ShowError(string message, string? fullMessage = null)
    {
        var full = string.IsNullOrWhiteSpace(message) ? "Error desconocido." : message.Trim();
        _messageStatus.Text = ShortMessage(full);
        _messageStatus.ToolTipText = string.IsNullOrWhiteSpace(fullMessage) ? full : fullMessage;
    }

    private void ApplyVerified(string path, ModelValidationCertificate certificate)
    {
        _validationCertificate = certificate;
        _validationPercentValue = 100;
        SetValidationName(path);
        _validationStatus.Text = "Verificado";
        SetValidationMessage($"Apto para resumen, diagrama y entregables · {certificate.DurationSeconds:0.0} s");
        _validationPercent.Text = "100 %";
        _validationBar.Indeterminate = false;
        _validationBar.Value = 100;
        UpdateControls();
    }

    private void ResetValidationPanel()
    {
        _validationPercentValue = 0;
        SetValidationName(_selectedLlmPath);
        _validationStatus.Text = _selectedLlmPath is null ? "Sin modelo" : "Pendiente";
        SetValidationMessage(_selectedLlmPath is null ? "Seleccione un archivo GGUF." : "Se validará la compatibilidad antes de procesar.");
        _validationPercent.Text = "0 %";
        _validationBar.Indeterminate = false;
        _validationBar.Value = 0;
    }

    private void MarkValidationCancelled()
    {
        _validationStatus.Text = "Cancelada";
        SetValidationMessage("La validación se canceló y no emitió certificado.");
        _validationBar.Indeterminate = false;
        _validationBar.Value = (int)_validationPercentValue;
    }

    private bool HasValidModelCertificate() =>
        _selectedLlmPath is not null && _modelValidator.IsCertificateValid(_selectedLlmPath, _validationCertificate);

    private JobRecord? SelectedJob => _videoList.SelectedItems.Count == 0 ? null : _videoList.SelectedItems[0].Tag as JobRecord;

    private void RefreshJobs(Guid? selectedId = null)
    {
        selectedId ??= SelectedJob?.Id;
        _videoList.BeginUpdate();
        _videoList.Items.Clear();
        for (var i = 0; i < _jobs.Count; i++)
        {
            var job = _jobs[i];
            var item = new ListViewItem((i + 1).ToString()) { Tag = job };
            item.SubItems.Add(job.DisplayName);
            item.SubItems.Add(TimeText.Clock(job.DurationSeconds));
            item.SubItems.Add(StatusText(job));
            item.SubItems.Add($"{job.ProgressPercent:0} %");
            item.SubItems.Add(job.Status is JobStatus.Procesando or JobStatus.Pausado ? EstimateRemaining(job) : "—");
            _videoList.Items.Add(item);
            if (job.Id == selectedId) item.Selected = true;
        }
        if (_videoList.SelectedItems.Count == 0 && _jobs.Count > 0) _videoList.Items[0].Selected = true;
        _videoList.EndUpdate();
        var total = _jobs.Sum(j => j.DurationSeconds);
        const int capacity = VisibleVideoRows;
        _videoList.Scrollable = false;
        var showing = _jobs.Count > capacity ? $" (mostrando {capacity} de {_jobs.Count})" : "";
        var videoWord = _jobs.Count == 1 ? "video" : "videos";
        _queueSummary.Text = $"{_jobs.Count} {videoWord}{showing} · {TimeText.Clock(total)} de audio en total";
        UpdateControls();
    }

    private static string StatusText(JobRecord job) => job.Status switch
    {
        JobStatus.EnCola => "En cola",
        JobStatus.Procesando => job.Stage switch
        {
            ProcessingStage.Audio => "Extrayendo audio",
            ProcessingStage.DeteccionVoz => "Detectando voz",
            ProcessingStage.Transcripcion => "Transcribiendo",
            ProcessingStage.Resumen => "Redactando resumen",
            ProcessingStage.Diagrama => "Extrayendo diagrama",
            _ => "Generando documentos"
        },
        JobStatus.Pausado => "Pausado",
        JobStatus.Cancelado => "Cancelado · reanudable",
        JobStatus.Transcrito => "Transcrito",
        JobStatus.Listo => "Listo",
        _ => "Error"
    };

    private string EstimateRemaining(JobRecord job)
    {
        if (!_started.TryGetValue(job.Id, out var started)) return "≈ calculando";
        var elapsed = Math.Max(1, (DateTimeOffset.UtcNow - started).TotalSeconds);
        var speed = Math.Max(0.1, job.DurationSeconds * job.ProgressPercent / 100 / elapsed);
        return "≈ " + TimeText.Duration(ProgressCalculator.EstimateRemaining(job.DurationSeconds, job.ProgressPercent, speed));
    }

    private async Task StartTranscriptionAsync()
    {
        if (_runTask is not null) return;
        var next = SelectedJob is { Status: JobStatus.EnCola or JobStatus.Pausado or JobStatus.Cancelado or JobStatus.Error } selected
            ? selected
            : _jobs.FirstOrDefault(j => j.Status is JobStatus.EnCola or JobStatus.Pausado or JobStatus.Cancelado or JobStatus.Error);
        if (next is null) { _messageStatus.Text = "No hay trabajos pendientes de transcripción"; return; }
        _pauseRequested = false;
        ResetFlowProgress("Preparando transcripción");
        _cts = new CancellationTokenSource();
        _runTask = RunTranscriptionQueueAsync(next, _cts.Token);
        UpdateControls();
        try { await _runTask; } catch { }
        finally
        {
            _runTask = null;
            _cts?.Dispose();
            _cts = null;
            RestoreSleep();
            RefreshJobs(next.Id);
        }
    }

    private async Task GenerateSummaryAndDiagramAsync()
    {
        if (_runTask is not null) return;
        var selected = SelectedJob;
        if (selected is null || (selected.Status != JobStatus.Transcrito && selected.Status != JobStatus.Listo))
        {
            _messageStatus.Text = "Seleccione un video transcrito para generar resumen y diagrama";
            return;
        }
        if (!HasValidModelCertificate())
        {
            _messageStatus.Text = "Seleccione y valide un modelo GGUF antes de generar resumen y diagrama.";
            return;
        }
        _pauseRequested = false;
        ResetFlowProgress("Preparando resumen y diagrama");
        _cts = new CancellationTokenSource();
        _runTask = RunSummaryAndDiagramAsync(selected, _cts.Token);
        UpdateControls();
        try { await _runTask; } catch { }
        finally
        {
            _runTask = null;
            _cts?.Dispose();
            _cts = null;
            RestoreSleep();
            RefreshJobs(selected.Id);
        }
    }

    private async Task RunTranscriptionQueueAsync(JobRecord first, CancellationToken token)
    {
        BlockSleep();
        var queue = new[] { first }.Concat(_jobs.Where(j => j != first && j.Status is JobStatus.EnCola or JobStatus.Pausado or JobStatus.Cancelado or JobStatus.Error)).ToList();
        foreach (var job in queue)
        {
            if (token.IsCancellationRequested) break;
            job.Options = new JobOptions
            {
                Perfil = "Máxima fidelidad (modelo de transcripción local)",
                Idioma = _language.SelectedIndex == 0 ? "auto" : (_language.SelectedIndex == 1 ? "es" : "pt"),
                UsoCpu = "Automático",
                MarcasTiempo = _timestamps.Checked,
                GenerarDiagrama = false,
                EvitarSuspension = true
            };
            job.OutputDirectory = null;
            job.ProgressPercent = 0;
            job.Stage = ProcessingStage.Audio;
            job.Error = null;
            _started[job.Id] = DateTimeOffset.UtcNow;
            RefreshJobs(job.Id);
            try
            {
                await _processor.TranscribeAsync(job, _output.Text, token);
                _messageStatus.Text = "Transcripción terminada";
            }
            catch (OperationCanceledException)
            {
                job.Status = _pauseRequested ? JobStatus.Pausado : JobStatus.Cancelado;
                await _store.SaveJobAsync(job);
                _microLabel.Text = _pauseRequested ? "Subtarea actual: En pausa" : "Subtarea actual: Cancelado";
                _microBar.Indeterminate = false;
                if (!_pauseRequested) _microBar.Value = 0;
                _messageStatus.Text = _pauseRequested ? "Pausado; punto de control guardado" : "Cancelado; puede reanudarse";
                break;
            }
            catch (Exception ex)
            {
                ShowError("Error: " + ex.Message);
                break;
            }
            _started.Remove(job.Id);
            RefreshJobs();
        }
    }

    private async Task RunSummaryAndDiagramAsync(JobRecord job, CancellationToken token)
    {
        BlockSleep();
        if (string.IsNullOrWhiteSpace(job.OutputDirectory)) job.OutputDirectory = _output.Text;
        job.ProgressPercent = 0;
        job.Error = null;
        _started[job.Id] = DateTimeOffset.UtcNow;
        RefreshJobs(job.Id);
        try
        {
            job.Options = new JobOptions
            {
                Perfil = "Máxima fidelidad (modelo de transcripción local)",
                Idioma = _language.SelectedIndex == 0 ? "auto" : (_language.SelectedIndex == 1 ? "es" : "pt"),
                UsoCpu = "Automático",
                MarcasTiempo = _timestamps.Checked,
                GenerarDiagrama = _diagram.Checked,
                EvitarSuspension = true
            };
            await _processor.AnalyzeAsync(job, token);
            _messageStatus.Text = "Resumen y diagrama generados";
        }
        catch (OperationCanceledException)
        {
            job.Status = _pauseRequested ? JobStatus.Pausado : JobStatus.Cancelado;
            await _store.SaveJobAsync(job);
            _microLabel.Text = _pauseRequested ? "Subtarea actual: En pausa" : "Subtarea actual: Cancelado";
            _microBar.Indeterminate = false;
            if (!_pauseRequested) _microBar.Value = 0;
            _messageStatus.Text = _pauseRequested ? "Pausado; punto de control guardado" : "Cancelado; puede reanudarse";
        }
        catch (Exception ex)
        {
            ShowError("Error: " + ex.Message);
        }
        _started.Remove(job.Id);
        RefreshJobs();
    }

    private async Task PauseAsync()
    {
        if (_runTask is null) return;
        _pauseRequested = true;
        _cts?.Cancel();
        _microLabel.Text = "Subtarea actual: En pausa";
        _microBar.Indeterminate = false;
        if (_runTask is not null) { try { await _runTask; } catch { } }
    }

    private void CancelWork()
    {
        if (_runTask is null) return;
        _pauseRequested = false;
        _cts?.Cancel();
        _microLabel.Text = "Subtarea actual: Cancelado";
        _microBar.Indeterminate = false;
        _microBar.Value = 0;
        _microPercent.Text = "—";
        _messageStatus.Text = "Cancelación solicitada; se conservará lo transcrito";
    }

    private void UpdateProgress(ProgressSnapshot snapshot)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateProgress(snapshot)); return; }
        if (snapshot.MicroTask is not null) ApplyMicro(snapshot.MicroTask);
        var stageName = snapshot.Stage switch
        {
            ProcessingStage.Audio => "Audio",
            ProcessingStage.DeteccionVoz => "Voz",
            ProcessingStage.Transcripcion => "Transcripción",
            ProcessingStage.Resumen => "Resumen",
            ProcessingStage.Diagrama => "Diagrama",
            _ => "Documentos"
        };
        var index = Math.Max(0, _jobs.FindIndex(j => j.Status == JobStatus.Procesando));
        _activeTask.Text = $"Tarea actual: {stageName} · {snapshot.StagePercent:0} %";
        _stageBar.Value = (int)Math.Clamp(snapshot.StagePercent, 0, 100);
        _stagePercent.Text = $"{snapshot.StagePercent:0} %";
        _globalCaption.Text = $"Progreso global: video {index + 1} de {Math.Max(1, _jobs.Count)}";
        var active = _jobs.Where(j => j.DurationSeconds > 0).Select(j => (j.ProgressPercent, j.DurationSeconds));
        _globalBar.Value = (int)Math.Clamp(ProgressCalculator.QueuePercent(active), 0, 100);
        _globalPercent.Text = $"{ProgressCalculator.QueuePercent(active):0} %";
        var job = _jobs.FirstOrDefault(j => j.Status == JobStatus.Procesando);
        if (job is not null && _started.TryGetValue(job.Id, out var started))
        {
            var elapsed = DateTimeOffset.UtcNow - started;
            var speed = Math.Max(0.1, job.DurationSeconds * job.ProgressPercent / 100 / Math.Max(1, elapsed.TotalSeconds));
            var remaining = EstimateRemainingTotal(active, speed);
            var end = DateTime.Now.Add(remaining).ToString("HH:mm");
            _times.Text = $"Transcurrido {TimeText.Clock(elapsed.TotalSeconds)} · Restante ≈ {TimeText.Duration(remaining)} · Fin estimado {end} · Velocidad {speed:0.0}× tiempo real";
        }
        RefreshJobs(job?.Id);
    }

    private void ApplyMicro(MicroTaskSnapshot micro)
    {
        if (_microSnapshot is not null && micro.Sequence < _microSnapshot.Sequence) return;
        var changed = _microSnapshot?.Id != micro.Id;
        _microSnapshot = micro;
        _microLabel.Text = "Subtarea actual: " + micro.Title;
        _microBar.Indeterminate = micro.Indeterminate;
        if (micro.Indeterminate)
        {
            _microBar.Value = 0;
            _microPercent.Text = "…";
        }
        else
        {
            var value = micro.Percent is { } percent ? (int)Math.Clamp(percent, 0, 100) : changed ? 0 : _microBar.Value;
            _microBar.Value = value;
            _microPercent.Text = micro.Percent is null && (micro.Id is "cancelled" or "error") ? "—" : $"{value} %";
        }
    }

    private void ResetMicro(string title)
    {
        _microSnapshot = null;
        _microBar.Indeterminate = false;
        _microBar.Value = 0;
        _microLabel.Text = "Subtarea actual: " + title;
        _microPercent.Text = "0 %";
    }

    private void ResetFlowProgress(string microTitle)
    {
        ResetMicro(microTitle);
        _stageBar.Value = 0;
        _stagePercent.Text = "0 %";
        _globalBar.Value = 0;
        _globalPercent.Text = "0 %";
        _activeTask.Text = "Tarea actual: -";
        _globalCaption.Text = "Progreso global: -";
        _times.Text = "Transcurrido - · Restante ~ - · Fin estimado - · Velocidad -";
    }

    private static TimeSpan EstimateRemainingTotal(IEnumerable<(double Percent, double DurationSeconds)> queue, double speed)
    {
        var media = queue.Sum(j => j.DurationSeconds * (1 - j.Percent / 100));
        return TimeSpan.FromSeconds(media / Math.Max(.1, speed));
    }

    private void UpdateControls()
    {
        if (_start is null) return;
        var selected = SelectedJob;
        var running = _runTask is not null;
        var canStartTranscription = !running && _jobs.Any(j => j.Status is JobStatus.EnCola or JobStatus.Pausado or JobStatus.Cancelado or JobStatus.Error);
        var canGenerateSummary = !running && selected is { Status: JobStatus.Transcrito or JobStatus.Listo } && HasValidModelCertificate();
        _start.Enabled = !running && canStartTranscription;
        _generateSummary.Enabled = !running && canGenerateSummary;
        _pause.Enabled = running && _pauseRequested == false;
        _cancel.Enabled = running;
        _remove.Enabled = !running && selected is not null;
        _clear.Enabled = !running && _jobs.Count > 0;
        _add.Enabled = !running;
        _llmModels.Enabled = !running;
        _chooseLlmFolder.Enabled = !running;
        _language.Enabled = !running;
        _output.Enabled = !running;
        _browseOutput.Enabled = !running;
        _diagram.Enabled = !running;
        _timestamps.Enabled = !running;
        _videoList.Enabled = !running;
        _videoList.ForeColor = running ? SystemColors.GrayText : SystemColors.WindowText;
        var ready = selected is { Status: JobStatus.Listo or JobStatus.Transcrito };
        _openFolder.Enabled = !running && ready && !string.IsNullOrWhiteSpace(selected?.OutputDirectory);
        _resultStatus.Text = ResultLabel(selected);
        _resultStatus.Tag = selected is { Status: JobStatus.Error } ? selected.Error : null;
        _validationTooltip.SetToolTip(_resultStatus, selected is { Status: JobStatus.Error } && !string.IsNullOrWhiteSpace(selected.Error) ? selected.Error : _resultStatus.Text);
    }

    private static string ResultLabel(JobRecord? selected) =>
        selected is null ? "Seleccione un video" :
        selected.Status == JobStatus.Error ? ShortMessage(selected.Error, "Error") :
        selected.Status == JobStatus.Transcrito ? "Transcrito" :
        selected.Status == JobStatus.Listo ? "Listo" : "";

    private void OpenOutput(string file)
    {
        var job = SelectedJob;
        if (job?.OutputDirectory is null || !Directory.Exists(job.OutputDirectory)) { ShowError("La carpeta de resultados no existe"); return; }
        var target = string.IsNullOrEmpty(file) ? job.OutputDirectory : Path.Combine(job.OutputDirectory, file);
        if (!File.Exists(target) && !Directory.Exists(target)) { ShowError("No se encontró " + file); return; }
        OpenExternal(target);
    }

    private void OpenExternal(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return;
        }
        catch (Exception ex)
        {
            try
            {
                Process.Start(new ProcessStartInfo("rundll32.exe", $"url.dll,FileProtocolHandler \"{target}\"")
                {
                    UseShellExecute = false, CreateNoWindow = true
                });
                return;
            }
            catch
            {
                ShowError("No se pudo abrir el vínculo: " + ex.Message);
            }
        }
    }

    private void UpdateMetrics()
    {
        try
        {
            var sample = _metrics.Sample();
            _ramStatus.Text = $"RAM: {sample.WorkingSetGb:0.0} GB · hijos {sample.ChildrenGb:0.0} GB";
            _cpuStatus.Text = $"CPU: {sample.CpuPercent:0} %";
        }
        catch
        {
            _ramStatus.Text = "RAM: no disponible";
            _cpuStatus.Text = "CPU: no disponible";
        }
    }

    private void BlockSleep()
    {
        SetThreadExecutionState(ExecutionState.Continuous | ExecutionState.SystemRequired);
        _sleepBlocked = true;
    }

    private void RestoreSleep()
    {
        if (_sleepBlocked) SetThreadExecutionState(ExecutionState.Continuous);
        _sleepBlocked = false;
    }

    private async void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose || _runTask is null) return;
        if (MessageBox.Show(this,
            "Hay un procesamiento activo. Si sale ahora se cancelará y se descartarán sus puntos de control temporales. Los resultados ya terminados no se borrarán.\n\n¿Desea salir?",
            "Cerrar Sonr", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        e.Cancel = true;
        _pauseRequested = false;
        _cts?.Cancel();
        await _runTask;
        _allowClose = true;
        Close();
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(ExecutionState flags);

    [Flags]
    private enum ExecutionState : uint { Continuous = 0x80000000, SystemRequired = 0x00000001 }
}
