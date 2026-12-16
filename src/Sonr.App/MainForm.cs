using System.Diagnostics;
using System.Runtime.InteropServices;
using Sonr.Core;

namespace Sonr.App;

public sealed class MainForm : Form
{
    internal const int BtnH = 28;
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

    private Panel _mainView = null!, _about = null!;
    private ListView _videoList = null!;
    private Button _add = null!, _remove = null!, _clear = null!, _start = null!, _pause = null!, _cancel = null!;
    private Button _openFolder = null!;
    private ComboBox _language = null!, _llmModels = null!;
    private Button _chooseLlmFolder = null!, _refreshLlm = null!;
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

    public MainForm()
    {
        Text = "Sonr";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1040, 740);
        Size = new Size(1100, 790);
        Font = new Font("Segoe UI", 9F);
        BackColor = SystemColors.Control;
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _paths.EnsureCreated();
        _store = new JobStore(_paths);
        _tools = new MediaTools(_paths);
        _extractor = new FfmpegExtractor(_tools);
        _llmAnalyzer = new LlamaLocalAnalyzer(_paths);
        _processor = new MeetingProcessor(_paths, _store, _extractor, new LocalWhisperEngine(_tools), _llmAnalyzer);
        _modelValidator = new ModelCompatibilityValidator(_paths);
        _certificateStore = new CertificateStore(_paths);
        _processor.ProgressChanged += (_, snapshot) => UpdateProgress(snapshot);

        BuildWindow();
        _metricsTimer.Tick += (_, _) => UpdateMetrics();
        _metricsTimer.Start();
        _microTimer.Tick += (_, _) => { _microBar?.AdvanceAnimation(); _validationBar?.AdvanceAnimation(); };
        _microTimer.Start();
        UpdateMetrics();
        RestoreModelSettings();
        FormClosing += MainForm_FormClosing;
        FormClosed += (_, _) => { _validationCts?.Cancel(); _validationCts?.Dispose(); _validationTooltip.Dispose(); _llmAnalyzer.Dispose(); _metricsTimer.Stop(); _metricsTimer.Dispose(); _microTimer.Stop(); _microTimer.Dispose(); _metrics.Dispose(); _paths.CleanupSession(); };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) => await AddFilesAsync((string[])e.Data!.GetData(DataFormats.FileDrop)!);
        UpdateControls();
    }

    private void BuildWindow()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));

        var content = new Panel { Dock = DockStyle.Fill };
        _mainView = new Panel { Dock = DockStyle.Fill, Padding = new Padding(7, 6, 7, 5) };
        _about = new AboutPanel(OpenExternal) { Dock = DockStyle.Fill, Visible = false };
        ((AboutPanel)_about).BackRequested += (_, _) => ShowAbout(false);
        content.Controls.Add(_mainView);
        content.Controls.Add(_about);
        root.Controls.Add(content, 0, 0);
        root.Controls.Add(BuildStatusBar(), 0, 1);
        Controls.Add(root);
        BuildMainView();
    }

    private Control BuildStatusBar()
    {
        var status = new StatusStrip { Dock = DockStyle.Fill, SizingGrip = false, BackColor = SystemColors.Control };
        _ramStatus = new ToolStripStatusLabel("RAM: calculando") { AutoSize = false, Width = 175 };
        _cpuStatus = new ToolStripStatusLabel("CPU: calculando") { AutoSize = false, Width = 125 };
        _messageStatus = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        _aboutStatus = new ToolStripStatusLabel("ⓘ Acerca de") { IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline, ToolTipText = "Acerca de Sonr", Alignment = ToolStripItemAlignment.Right };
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
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 205));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 198));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.Controls.Add(BuildVideos(), 0, 0);
        layout.Controls.Add(BuildOptions(), 0, 1);
        layout.Controls.Add(BuildProcess(), 0, 2);
        layout.Controls.Add(BuildResults(), 0, 3);
        _mainView.Controls.Add(layout);
    }

    private Control BuildVideos()
    {
        var box = new GroupBox { Text = "1. Videos", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false };
        _add = Button("Agregar videos…", (_, _) => ChooseVideos());
        _remove = Button("Quitar", async (_, _) => await RemoveSelectedAsync());
        _clear = Button("Limpiar lista", (_, _) => ClearList());
        _queueSummary = new Label { AutoSize = true, Margin = new Padding(20, 8, 0, 0), ForeColor = SystemColors.GrayText };
        top.Controls.AddRange([_add, _remove, _clear, _queueSummary]);
        _videoList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, AllowDrop = true, Font = new Font("Segoe UI", 8.25F), Scrollable = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        _videoList.Columns.Add("#", 36);
        _videoList.Columns.Add("Archivo", 390);
        _videoList.Columns.Add("Duración", 85);
        _videoList.Columns.Add("Estado", 135);
        _videoList.Columns.Add("Avance", 80);
        _videoList.Columns.Add("Restante", 105);
        _videoList.Resize += (_, _) => _videoList.Columns[1].Width = Math.Max(200, _videoList.ClientSize.Width - (36 + 85 + 135 + 80 + 105 + 24));
        _videoList.SelectedIndexChanged += (_, _) => UpdateControls();
        box.Controls.Add(_videoList);
        box.Controls.Add(top);
        return box;
    }

    private Control BuildOptions()
    {
        var box = new GroupBox { Text = "2. Opciones", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, AutoScroll = false };
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = false, Margin = Padding.Empty };
        _language = Combo(["Español", "Detección automática"], 155);
        _output = new TextBox { Width = 275, Text = _paths.DefaultOutputDirectory };
        var browse = Button("Examinar…", (_, _) => ChooseOutput());
        _llmModels = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
        _llmModels.SelectedIndexChanged += async (_, _) => await ModelSelectionChangedAsync();
        _chooseLlmFolder = Button("Elegir carpeta…", (_, _) => ChooseModelFolder());
        _refreshLlm = Button("Actualizar", (_, _) => RefreshModelCatalog());
        var modelPanel = new Panel { Width = 448, Height = 46, Margin = new Padding(4, 0, 8, 0) };
        modelPanel.Controls.Add(new Label { Text = "Archivo local (GGUF)", AutoSize = true, Location = new Point(0, 0) });
        _llmModels.Location = new Point(0, 20);
        _chooseLlmFolder.AutoSize = false; _chooseLlmFolder.Size = new Size(102, 26); _chooseLlmFolder.Location = new Point(246, 19);
        _refreshLlm.AutoSize = false; _refreshLlm.Size = new Size(82, 26); _refreshLlm.Location = new Point(354, 19);
        modelPanel.Controls.AddRange([_llmModels, _chooseLlmFolder, _refreshLlm]);
        _diagram = new CheckBox { Text = "Diagrama de proceso", AutoSize = true, Checked = false, Margin = new Padding(8, 6, 4, 0) };
        _timestamps = new CheckBox { Text = "Marcas de tiempo", AutoSize = true, Checked = false, Margin = new Padding(12, 6, 4, 0) };
        flow.Controls.Add(modelPanel);
        flow.Controls.Add(Field("Idioma", _language));
        flow.Controls.Add(Field("Carpeta de salida", _output, browse));
        host.Controls.Add(flow, 0, 0);
        var checks = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = false, Margin = Padding.Empty, Padding = new Padding(8, 0, 0, 0) };
        checks.Controls.AddRange([_diagram, _timestamps]);
        host.Controls.Add(checks, 0, 1);
        var validation = new GroupBox { Text = "Validación del modelo escogido", Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 4) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        _validationName = new Label { Text = "Sin modelo", AutoEllipsis = true, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        _validationCurrent = new Label { Text = "Seleccione un archivo GGUF para validarlo.", AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 8, 0) };
        _validationStatus = new Label { Text = "Sin modelo", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 2, 8, 0) };
        _validationPercent = new Label { Text = "0 %", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 2, 0, 0) };
        grid.Controls.Add(_validationName, 0, 0);
        grid.Controls.Add(_validationCurrent, 1, 0);
        grid.Controls.Add(_validationStatus, 2, 0);
        grid.Controls.Add(_validationPercent, 3, 0);
        _validationTooltip.SetToolTip(_validationCurrent, _validationCurrent.Text);
        _validationTooltip.SetToolTip(_validationName, _validationName.Text);
        _validationBar = new GreenProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2), Height = 10 };
        grid.Controls.Add(_validationBar, 0, 1);
        grid.SetColumnSpan(_validationBar, 4);
        validation.Controls.Add(grid);
        host.Controls.Add(validation, 0, 2);
        box.Controls.Add(host);
        return box;
    }

    private Control BuildProcess()
    {
        var box = new GroupBox { Text = "3. Proceso", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 5, 0, 0) };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0) };
        _start = ProcessButton("Iniciar", async (_, _) => await StartQueueAsync());
        _pause = ProcessButton("Pausar", async (_, _) => await PauseAsync());
        _cancel = ProcessButton("Cancelar", (_, _) => CancelWork());
        buttons.Controls.AddRange([_start, _pause, _cancel]);
        host.Controls.Add(buttons, 0, 0);
        var bars = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 7, ColumnCount = 3, Padding = new Padding(0, 0, 4, 0) };
        bars.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bars.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        bars.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 3));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        bars.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _microLabel = new Label { Text = "Subtarea actual: —", AutoSize = true, ForeColor = SystemColors.ControlText };
        _microBar = new GreenProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        _microPercent = new Label { Text = "—", AutoSize = true, Margin = new Padding(18, 5, 0, 0) };
        bars.Controls.Add(_microLabel, 0, 0);
        bars.SetColumnSpan(_microLabel, 2);
        bars.Controls.Add(_microBar, 0, 1);
        bars.Controls.Add(_microPercent, 1, 1);
        _activeTask = new Label { Text = "Tarea actual: —", AutoSize = true, ForeColor = SystemColors.ControlText };
        _stageBar = new GreenProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        _stagePercent = new Label { Text = "—", AutoSize = true, Margin = new Padding(18, 5, 0, 0) };
        bars.Controls.Add(_activeTask, 0, 2);
        bars.SetColumnSpan(_activeTask, 2);
        bars.Controls.Add(_stageBar, 0, 3);
        bars.Controls.Add(_stagePercent, 1, 3);
        _globalCaption = new Label { Text = "Progreso global: —", AutoSize = true };
        bars.Controls.Add(_globalCaption, 0, 4);
        bars.SetColumnSpan(_globalCaption, 2);
        _globalBar = new GreenProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        _globalPercent = new Label { Text = "—", AutoSize = true, Margin = new Padding(18, 5, 0, 0) };
        bars.Controls.Add(_globalBar, 0, 5);
        bars.Controls.Add(_globalPercent, 1, 5);
        _times = new Label { Text = "Transcurrido — · Restante ≈ — · Fin estimado — · Velocidad —", AutoSize = true, Margin = new Padding(0, 4, 0, 0), ForeColor = SystemColors.ControlText };
        bars.Controls.Add(_times, 0, 6);
        bars.SetColumnSpan(_times, 2);
        host.Controls.Add(bars, 1, 0);
        box.Controls.Add(host);
        return box;
    }

    private Control BuildResults()
    {
        var box = new GroupBox { Text = "4. Resultados del video seleccionado", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
        _openFolder = Button("Abrir carpeta", (_, _) => OpenOutput(""));
        _resultStatus = new Label { AutoSize = true, Margin = new Padding(20, 8, 0, 0), ForeColor = Color.FromArgb(86, 104, 122) };
        _openFolder.Size = new Size(137, 29);
        _openFolder.AutoSize = false;
        flow.Controls.AddRange([_openFolder, _resultStatus]);
        box.Controls.Add(flow);
        return box;
    }

    private static Button Button(string text, EventHandler click)
    {
        var control = new Button { Text = text, AutoSize = true, MinimumSize = new Size(78, 29), Margin = new Padding(3, 3, 6, 3), UseVisualStyleBackColor = true };
        control.Click += click;
        return control;
    }

    private static Button ProcessButton(string text, EventHandler click)
    {
        var button = new Button { Text = text, Size = new Size(105, 29), Margin = new Padding(0, 0, 0, 10), UseVisualStyleBackColor = true };
        button.Click += click;
        return button;
    }

    private static ComboBox Combo(string[] items, int width)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        combo.Items.AddRange(items);
        combo.SelectedIndex = 0;
        return combo;
    }

    private static Control Field(string caption, Control control, Control? trailing = null)
    {
        var panel = new Panel { AutoSize = true, Margin = new Padding(4, 0, 12, 6) };
        var label = new Label { Text = caption, AutoSize = true, Location = new Point(0, 0) };
        control.Location = new Point(0, 20);
        panel.Controls.Add(label);
        panel.Controls.Add(control);
        if (trailing is not null)
        {
            trailing.Location = new Point(control.Right + 5, 18);
            panel.Controls.Add(trailing);
        }
        panel.Size = new Size((trailing?.Right ?? control.Right) + 2, 48);
        return panel;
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
            if (!Supported(path)) { _messageStatus.Text = "Formato no admitido: " + Path.GetFileName(path); continue; }
            try
            {
                var info = await _extractor.ProbeAsync(path, CancellationToken.None);
                if (!info.HasAudio) throw new InvalidDataException("no tiene audio");
                var job = new JobRecord { SourcePath = Path.GetFullPath(path), DisplayName = Path.GetFileName(path), DurationSeconds = info.DurationSeconds };
                _jobs.Add(job);
                await _store.SaveJobAsync(job);
            }
            catch (Exception ex) { _messageStatus.Text = $"{Path.GetFileName(path)}: {ex.Message}"; }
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
                _validationName.Text = models.Count == 0 ? "Sin modelo" : "Seleccione un modelo";
                _validationStatus.Text = "Pendiente";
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
        _validationCts?.Dispose();
        _validationCts = null;
        _validationTask = null;
    }

    private async Task ValidateSelectedModelAsync(string path)
    {
        CancelValidation();
        var generation = _validationGeneration;
        var cts = new CancellationTokenSource();
        _validationCts = cts;
        _validationCertificate = null;
        _selectedLlmPath = path;
        _llmAnalyzer.SetModelPath(path);
        _validationName.Text = Path.GetFileName(path);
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
            if (generation == _validationGeneration) { _validationTask = null; UpdateControls(); }
        }
    }

    private void ApplyValidationProgress(ValidationProgress value)
    {
        _validationPercentValue = Math.Clamp(value.Percent, 0, 100);
        _validationName.Text = Path.GetFileName(value.ModelPath);
        _validationStatus.Text = value.Status;
        SetValidationMessage(value.Message);
        _validationPercent.Text = $"{_validationPercentValue:0} %";
        _validationBar.Value = (int)_validationPercentValue;
        _validationBar.Indeterminate = value.Indeterminate;
    }

    private void SetValidationMessage(string text, string? fullMessage = null)
    {
        _validationCurrent.Text = text;
        _validationTooltip.SetToolTip(_validationCurrent, fullMessage ?? text);
    }

    private static string ShortValidationMessage(string message)
    {
        var first = message.Split(['\r', '\n', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "No se pudo validar el archivo.";
        return first.Length <= 90 ? first : first[..87].TrimEnd() + "…";
    }

    private void ApplyVerified(string path, ModelValidationCertificate certificate)
    {
        _validationCertificate = certificate;
        _validationPercentValue = 100;
        _validationName.Text = Path.GetFileName(path);
        _validationStatus.Text = "Verificado";
        SetValidationMessage("Apto para resumen, diagrama y entregables");
        _validationPercent.Text = "100 %";
        _validationBar.Indeterminate = false;
        _validationBar.Value = 100;
        UpdateControls();
    }

    private void ResetValidationPanel()
    {
        _validationPercentValue = 0;
        _validationName.Text = _selectedLlmPath is null ? "Sin modelo" : Path.GetFileName(_selectedLlmPath);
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
        _selectedLlmPath is not null && _validationCertificate?.IsValidFor(
            _selectedLlmPath, _modelValidator.ToolFingerprint,
            ModelCompatibilityValidator.ValidatorVersion, ModelCompatibilityValidator.SchemaVersion) == true;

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
        var capacity = _videoList.ClientSize.Height > 24
            ? Math.Max(1, (_videoList.ClientSize.Height - 24) / Math.Max(16, _videoList.Font.Height + 5))
            : 3;
        _videoList.Scrollable = _jobs.Count > capacity;
        var showing = _jobs.Count > capacity ? $" (mostrando {capacity} de {_jobs.Count})" : "";
        _queueSummary.Text = $"{_jobs.Count} videos{showing} · {TimeText.Clock(total)} de audio en total";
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

    private async Task StartQueueAsync()
    {
        if (_runTask is not null) return;
        if (!HasValidModelCertificate())
        {
            _messageStatus.Text = "Seleccione y valide un modelo GGUF antes de iniciar.";
            return;
        }
        var next = SelectedJob is { Status: not JobStatus.Listo } selected
            ? selected
            : _jobs.FirstOrDefault(j => j.Status is not JobStatus.Listo);
        if (next is null) { _messageStatus.Text = "No hay trabajos pendientes"; return; }
        _pauseRequested = false;
        _cts = new CancellationTokenSource();
        _runTask = RunQueueAsync(next, _cts.Token);
        UpdateControls();
        try { await _runTask; } catch { }
        finally
        {
            _runTask = null;
            _cts?.Dispose();
            _cts = null;
            RestoreSleep();
            if (next.Status == JobStatus.Listo) ResetMicro("Sin subtarea activa");
            RefreshJobs(next.Id);
        }
    }

    private async Task RunQueueAsync(JobRecord first, CancellationToken token)
    {
        BlockSleep();
        var queue = new[] { first }.Concat(_jobs.Where(j => j != first && j.Status is not JobStatus.Listo)).ToList();
        foreach (var job in queue)
        {
            if (token.IsCancellationRequested) break;
            job.Options = new JobOptions
            {
                Perfil = "Máxima fidelidad (Whisper large-v3-turbo)",
                Idioma = _language.SelectedIndex == 0 ? "es" : "auto",
                UsoCpu = "Automático",
                MarcasTiempo = _timestamps.Checked,
                GenerarDiagrama = _diagram.Checked,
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
                await _processor.ProcessAsync(job, _output.Text, EmbeddedAssets.FaviconDataUri(), token);
                _messageStatus.Text = "Procesamiento terminado";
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
                _messageStatus.Text = "Error: " + ex.Message;
                break;
            }
            _started.Remove(job.Id);
            RefreshJobs();
        }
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
        _start.Enabled = !running && HasValidModelCertificate() && _jobs.Any(j => j.Status is not JobStatus.Listo);
        _pause.Enabled = running && _pauseRequested == false;
        _cancel.Enabled = running;
        _remove.Enabled = !running && selected is not null;
        _clear.Enabled = !running && _jobs.Count > 0;
        _add.Enabled = !running;
        var ready = selected is { Status: JobStatus.Listo };
        _openFolder.Enabled = ready;
        _resultStatus.Text = ResultLabel(selected);
    }

    private static string ResultLabel(JobRecord? selected) =>
        selected is null ? "Seleccione un video" :
        selected.Status == JobStatus.Error ? selected.Error ?? "Error" :
        selected.Status == JobStatus.Listo ? "Listo" : "";

    private void OpenOutput(string file)
    {
        var job = SelectedJob;
        if (job?.OutputDirectory is null || !Directory.Exists(job.OutputDirectory)) { _messageStatus.Text = "La carpeta de resultados no existe"; return; }
        var target = string.IsNullOrEmpty(file) ? job.OutputDirectory : Path.Combine(job.OutputDirectory, file);
        if (!File.Exists(target) && !Directory.Exists(target)) { _messageStatus.Text = "No se encontró " + file; return; }
        OpenExternal(target);
    }

    private void OpenExternal(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { _messageStatus.Text = "No se pudo abrir: " + ex.Message; }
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
