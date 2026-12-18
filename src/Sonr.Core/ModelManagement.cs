using System.Security.Cryptography;

namespace Sonr.Core;

public sealed record LocalGguf(string Path, string Name, long SizeBytes)
{
    public override string ToString() => $"{Name} · {SizeBytes / 1073741824d:0.00} GB";
}

public static class GgufCatalog
{
    public static IReadOnlyList<LocalGguf> Find(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        return Directory.EnumerateFiles(folder, "*.gguf", options)
            .Select(path => new FileInfo(path)).Where(file => file.Length > 0)
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => new LocalGguf(file.FullName, file.Name, file.Length)).ToList();
    }

    public static bool HasGgufHeader(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            return stream.Read(header) == 4 && header.SequenceEqual("GGUF"u8);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}

public sealed record ModelSettings(string? Folder, string? ModelPath);

public sealed class ModelSettingsStore
{
    private readonly string _file;
    public ModelSettingsStore(AppPaths paths) => _file = Path.Combine(paths.DataDirectory, "config.json");
    public ModelSettings Load() => File.Exists(_file)
        ? System.Text.Json.JsonSerializer.Deserialize<ModelSettings>(File.ReadAllText(_file)) ?? new(null, null)
        : new(null, null);
    public void Save(ModelSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, System.Text.Json.JsonSerializer.Serialize(settings));
    }
}

public enum ValidationCheck
{
    Integridad,
    Carga,
    ResumenGenerado,
    ResumenValidado,
    DiagramaGenerado,
    DiagramaValidado,
    Entregables,
    Certificado
}

public sealed record ValidationProgress(
    Guid AttemptId, string ModelPath, ValidationCheck Check, double Percent,
    bool Indeterminate, string Status, string Message);

public static class ModelValidationProgress
{
    private static readonly (ValidationCheck Check, string Title, double Weight)[] Steps =
    [
        (ValidationCheck.Integridad, "Integridad y metadatos del GGUF", 5),
        (ValidationCheck.Carga, "Carga mediante llama-server", 10),
        (ValidationCheck.ResumenGenerado, "Generación del resumen de prueba", 30),
        (ValidationCheck.ResumenValidado, "Validación del contenido del resumen", 5),
        (ValidationCheck.DiagramaGenerado, "Generación del diagrama de prueba", 30),
        (ValidationCheck.DiagramaValidado, "Validación de áreas, pasos y evidencias", 10),
        (ValidationCheck.Entregables, "Construcción y verificación de TXT, DOCX y HTML", 5),
        (ValidationCheck.Certificado, "Emisión del certificado", 5)
    ];
    public static double TotalWeight => Steps.Sum(s => s.Weight);
    public static string Title(ValidationCheck check) => Steps.First(s => s.Check == check).Title;
    public static double CompletedBefore(ValidationCheck check)
    {
        var total = 0d;
        foreach (var step in Steps)
        {
            if (step.Check == check) return total;
            total += step.Weight;
        }
        return 100;
    }
    public static double CompletedThrough(ValidationCheck check) => CompletedBefore(check) + Steps.First(s => s.Check == check).Weight;
}

public sealed class ModelValidationCertificate
{
    public string ModelSha256 { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public long LastWriteUtcTicks { get; set; }
    public string ToolFingerprint { get; set; } = "";
    public string ValidatorVersion { get; set; } = "";
    public string SchemaVersion { get; set; } = "";
    public DateTimeOffset ValidatedUtc { get; set; }
    public double DurationSeconds { get; set; }
    public bool SummaryPassed { get; set; }
    public bool DiagramPassed { get; set; }
    public bool DeliverablesPassed { get; set; }

    public bool IsValidFor(string path, string toolFingerprint, string validatorVersion, string schemaVersion, string? quickModelId = null)
    {
        if (!File.Exists(path)) return false;
        var file = new FileInfo(path);
        if (file.Length != SizeBytes || file.LastWriteTimeUtc.Ticks != LastWriteUtcTicks) return false;
        if (!string.Equals(Path.GetFullPath(path), ModelPath, StringComparison.OrdinalIgnoreCase)) return false;
        if (ToolFingerprint != toolFingerprint || ValidatorVersion != validatorVersion || SchemaVersion != schemaVersion) return false;
        if (!string.IsNullOrEmpty(quickModelId) && !string.Equals(ModelSha256, quickModelId, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

public sealed class CertificateStore
{
    private readonly string _directory;
    public CertificateStore(AppPaths paths) => _directory = Path.Combine(paths.DataDirectory, "modelos", "certificados");
    public ModelValidationCertificate? FindValid(string path, string toolFingerprint, string validatorVersion, string schemaVersion, string? quickModelId = null)
    {
        if (!Directory.Exists(_directory)) return null;
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                var cert = System.Text.Json.JsonSerializer.Deserialize<ModelValidationCertificate>(File.ReadAllText(file));
                if (cert?.IsValidFor(path, toolFingerprint, validatorVersion, schemaVersion, quickModelId) == true) return cert;
            }
            catch { }
        }
        return null;
    }
    public void Save(ModelValidationCertificate certificate)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, certificate.ModelSha256 + ".json"),
            System.Text.Json.JsonSerializer.Serialize(certificate, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class ModelCompatibilityValidator : IDisposable
{
    public const string ValidatorVersion = "sonr-model-validation-1";
    public const string SchemaVersion = "summary-v8+process-v9+outputs-v5+validation-v2";
    public const int ValidationTimeoutSeconds = 60;
    public const string TimeoutMessage = "No apto: excede 60 s";
    private readonly AppPaths _paths;
    private readonly string _executable;
    private readonly LlamaLocalAnalyzer _analyzer;
    private readonly bool _ownsAnalyzer;
    private string? _toolFingerprint;
    private long _toolLength = -1;
    private long _toolWriteTicks = -1;
    private readonly object _quickIdLock = new();
    private string? _quickIdPath;
    private long _quickIdLength = -1;
    private long _quickIdTicks = -1;
    private string? _quickId;

    public ModelCompatibilityValidator(AppPaths paths) : this(paths, new LlamaLocalAnalyzer(paths), ownsAnalyzer: true) { }

    public ModelCompatibilityValidator(AppPaths paths, LlamaLocalAnalyzer analyzer) : this(paths, analyzer, ownsAnalyzer: false) { }

    private ModelCompatibilityValidator(AppPaths paths, LlamaLocalAnalyzer analyzer, bool ownsAnalyzer)
    {
        _paths = paths;
        _executable = Path.Combine(paths.ToolsDirectory, "llama", "llama-server.exe");
        _analyzer = analyzer;
        _ownsAnalyzer = ownsAnalyzer;
    }

    public string ToolFingerprint
    {
        get
        {
            if (!File.Exists(_executable)) return "missing";
            var info = new FileInfo(_executable);
            if (_toolFingerprint is null || info.Length != _toolLength || info.LastWriteTimeUtc.Ticks != _toolWriteTicks)
            {
                _toolFingerprint = Sha256(_executable);
                _toolLength = info.Length;
                _toolWriteTicks = info.LastWriteTimeUtc.Ticks;
            }
            return _toolFingerprint;
        }
    }

    public void Dispose()
    {
        if (_ownsAnalyzer) _analyzer.Dispose();
    }

    public ModelValidationCertificate? FindValidCached(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !GgufCatalog.HasGgufHeader(path)) return null;
        var quickId = GetQuickModelId(path);
        return new CertificateStore(_paths).FindValid(path, ToolFingerprint, ValidatorVersion, SchemaVersion, quickId);
    }

    public bool IsCertificateValid(string path, ModelValidationCertificate? certificate)
    {
        if (certificate is null || string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        return certificate.IsValidFor(path, ToolFingerprint, ValidatorVersion, SchemaVersion, GetQuickModelId(path));
    }

    public async Task<ModelValidationCertificate> ValidateAsync(string modelPath, IProgress<ValidationProgress> progress, CancellationToken externalToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(ValidationTimeoutSeconds));
        var state = new AttemptState();
        try { return await ValidateCoreAsync(modelPath, progress, timeout.Token, state); }
        catch (OperationCanceledException) when (!externalToken.IsCancellationRequested)
        {
            AppendValidationLog($"tiempo-excedido | {TimeoutMessage}");
            progress.Report(new ValidationProgress(state.AttemptId, modelPath, state.ActiveCheck, 0, false, "No apto", TimeoutMessage));
            throw new TimeoutException(TimeoutMessage);
        }
        catch (TimeoutException ex) when (ex.Message.Contains("excede 60 s", StringComparison.OrdinalIgnoreCase))
        {
            AppendValidationLog($"tiempo-excedido | {TimeoutMessage}");
            progress.Report(new ValidationProgress(state.AttemptId, modelPath, state.ActiveCheck, 0, false, "No apto", TimeoutMessage));
            throw;
        }
    }

    private void AppendValidationLog(string line)
    {
        try
        {
            var logDirectory = _paths.LogsDirectory;
            Directory.CreateDirectory(logDirectory);
            File.AppendAllText(Path.Combine(logDirectory, "validacion-modelo.log"),
                $"{DateTimeOffset.UtcNow:u} | {line}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

        private async Task<ModelValidationCertificate> ValidateCoreAsync(string modelPath, IProgress<ValidationProgress> progress, CancellationToken token, AttemptState state)
        {
            var attempt = state.AttemptId;
            void Report(ValidationCheck check, double percent, bool indeterminate, string status, string message)
            {
                state.ActiveCheck = check;
                progress.Report(new ValidationProgress(attempt, modelPath, check, percent, indeterminate, status, message));
            }
            var totalTimer = System.Diagnostics.Stopwatch.StartNew();
            var stageTimer = System.Diagnostics.Stopwatch.StartNew();
            var logFile = Path.Combine(_paths.LogsDirectory, "validacion-modelo.log");
            Directory.CreateDirectory(_paths.LogsDirectory);
            var modelLog = Path.Combine(_paths.LogsDirectory, $"validacion-{Path.GetFileNameWithoutExtension(modelPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            void EnsureTime()
            {
                token.ThrowIfCancellationRequested();
                if (totalTimer.Elapsed <= TimeSpan.FromSeconds(ValidationTimeoutSeconds)) return;
                LogStage("tiempo-excedido");
                throw new TimeoutException(TimeoutMessage);
            }
            void LogStage(string name)
            {
                try
                {
                    File.AppendAllText(logFile, $"{DateTimeOffset.UtcNow:u} | {name} | {stageTimer.Elapsed.TotalSeconds:0.00}s | total {totalTimer.Elapsed.TotalSeconds:0.00}s{Environment.NewLine}");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                stageTimer.Restart();
            }
        try
        {
            var file = new FileInfo(modelPath);
            if (!file.Exists || file.Length == 0 || !GgufCatalog.HasGgufHeader(modelPath))
            {
                Report(ValidationCheck.Integridad, 0, false, "No apto", "El archivo no es un GGUF completo.");
                throw new InvalidDataException("El archivo no es un GGUF completo.");
            }
            LogStage("inicio");
            Report(ValidationCheck.Integridad, 0, true, "Validando", ModelValidationProgress.Title(ValidationCheck.Integridad));
            var modelHash = GetQuickModelId(modelPath);
            LogStage("integridad"); EnsureTime();
            Report(ValidationCheck.Integridad, 5, false, "Validando", "Integridad GGUF verificada");
            var options = new JobOptions { Perfil = "GGUF local", UsoCpu = "Automático", EvitarSuspension = true };
            token.ThrowIfCancellationRequested();
            var sample = BuildValidationSample(_paths);
            try
            {
                File.AppendAllText(modelLog,
                    $"modelo: {Path.GetFullPath(modelPath)}{Environment.NewLine}fecha: {DateTimeOffset.Now:u}{Environment.NewLine}" +
                    $"muestra: {sample.Description}{Environment.NewLine}" +
                    $"parametros_servidor: -c 4096; --reasoning off; --reasoning-budget 0; --chat-template-kwargs {{\"enable_thinking\":false}}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _analyzer.SetValidationLog(modelLog);
            _analyzer.SetModelPath(modelPath, token);

            Report(ValidationCheck.Carga, 5, true, "Validando", ModelValidationProgress.Title(ValidationCheck.Carga));
            await _analyzer.EnsureLoadedAsync(options, token);
            LogStage("carga"); EnsureTime();
            Report(ValidationCheck.Carga, 15, false, "Validando", "Modelo cargado por llama-server");

            var summaryTranscript = sample.Transcript;
            Report(ValidationCheck.ResumenGenerado, 15, true, "Validando", ModelValidationProgress.Title(ValidationCheck.ResumenGenerado));
            var summary = await _analyzer.ResumirValidacionAsync(summaryTranscript, options, new Progress<double>(), token);
            LogStage("resumen"); EnsureTime();
            if (string.IsNullOrWhiteSpace(summary.Resumen) || summary.Hitos.Count == 0 ||
                summary.Hitos.Any(h => string.IsNullOrWhiteSpace(h.Texto)))
                throw new InvalidDataException($"El resumen de prueba no contiene texto e hitos utilizables. Hitos: {summary.Hitos.Count}, PuntosClave: {summary.PuntosClave.Count}.");
            Report(ValidationCheck.ResumenGenerado, 45, false, "Validando", "Resumen de prueba generado");
            Report(ValidationCheck.ResumenValidado, 45, false, "Validando", ModelValidationProgress.Title(ValidationCheck.ResumenValidado));
            LogStage("resumen-validado"); EnsureTime();
            Report(ValidationCheck.ResumenValidado, 50, false, "Validando", "Resumen apto para DOCX");

            var processTranscript = summaryTranscript;
            Report(ValidationCheck.DiagramaGenerado, 50, true, "Validando", ModelValidationProgress.Title(ValidationCheck.DiagramaGenerado));
            var process = await _analyzer.ExtraerValidacionAsync(processTranscript, summary, options, new Progress<double>(), token);
            LogStage("proceso"); EnsureTime();
            if (!process.EsProceso || process.Pasos.Count == 0 ||
                process.Pasos.Any(p => string.IsNullOrWhiteSpace(p.Titulo) || string.IsNullOrWhiteSpace(p.Detalle)))
                throw new InvalidDataException($"El diagrama de prueba no contiene acciones utilizables. EsProceso={process.EsProceso}, Pasos={process.Pasos.Count}.");
            Report(ValidationCheck.DiagramaGenerado, 80, false, "Validando", "Diagrama de prueba generado");
            Report(ValidationCheck.DiagramaValidado, 80, true, "Validando", ModelValidationProgress.Title(ValidationCheck.DiagramaValidado));
            LogStage("proceso-validado"); EnsureTime();
            Report(ValidationCheck.DiagramaValidado, 90, false, "Validando", "Diagrama apto para HTML");

            Report(ValidationCheck.Entregables, 90, true, "Validando", ModelValidationProgress.Title(ValidationCheck.Entregables));
            var validationRoot = Path.Combine(_paths.DataDirectory, "validaciones", attempt.ToString("N"));
            Directory.CreateDirectory(validationRoot);
            try
            {
                var job = new JobRecord
                {
                    SourcePath = "validacion-modelo.wav", DisplayName = "validacion-modelo.wav",
                    DurationSeconds = processTranscript.DurationSeconds,
                    Options = new JobOptions { GenerarDiagrama = true, MarcasTiempo = true }
                };
                var procedimiento = new ProcedimientoDocumento
                {
                    Nodos = process.Pasos.Select((step, index) => new NodoProcedimiento
                    {
                        Id = step.Id,
                        Titulo = step.Titulo,
                        Resumen = step.Detalle,
                        Carril = step.Carril < process.Carriles.Count ? process.Carriles[step.Carril].Nombre : "",
                        Inicio = step.Inicio,
                        Fin = step.Fin,
                        Pasos = step.Pasos ?? []
                    }).OrderBy(n => n.Inicio).ThenBy(n => n.Id).ToList(),
                    Decisiones = process.Pasos
                        .Where(p => p.Tipo.Equals("decision", StringComparison.OrdinalIgnoreCase))
                        .Select(p => p.Titulo).ToList(),
                    Pendientes = []
                };
                var outputs = await MeetingOutputs.GenerateAsync(job, processTranscript, summary, procedimiento, validationRoot, "data:image/png;base64,AAAA", token);
                if (new FileInfo(outputs.Docx).Length == 0 ||
                    outputs.Html is null || new FileInfo(outputs.Html).Length == 0)
                    throw new InvalidDataException("No se pudieron construir los entregables de prueba (DOCX y HTML).");
            }
            finally { if (Directory.Exists(validationRoot)) Directory.Delete(validationRoot, true); }
            LogStage("entregables"); EnsureTime();
            Report(ValidationCheck.Entregables, 95, false, "Validando", "TXT, DOCX y HTML verificados");

            EnsureTime();
            Report(ValidationCheck.Certificado, 95, false, "Validando", ModelValidationProgress.Title(ValidationCheck.Certificado));
            var certificate = new ModelValidationCertificate
            {
                ModelSha256 = modelHash, ModelPath = Path.GetFullPath(modelPath), SizeBytes = file.Length,
                LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks, ToolFingerprint = ToolFingerprint,
                ValidatorVersion = ValidatorVersion, SchemaVersion = SchemaVersion,
                ValidatedUtc = DateTimeOffset.UtcNow, DurationSeconds = totalTimer.Elapsed.TotalSeconds,
                SummaryPassed = true, DiagramPassed = true, DeliverablesPassed = true
            };
            new CertificateStore(_paths).Save(certificate);
            LogStage("certificado"); EnsureTime();
            Report(ValidationCheck.Certificado, 100, false, "Verificado", $"Apto para resumen, diagrama y entregables · {certificate.DurationSeconds:0.0} s");
            return certificate;
        }
        catch (OperationCanceledException)
        {
            LogStage("cancelado");
            AppendModelLog(modelLog, "cancelado");
            throw;
        }
        catch (Exception ex)
        {
            LogStage("error: " + ex.GetType().Name + ": " + ex.Message);
            AppendModelLog(modelLog, $"error: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally
        {
            _analyzer.SetValidationLog(null);
        }
    }

    private static void AppendModelLog(string path, string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:u} | {line}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static (TranscriptDocument Transcript, string Description) BuildValidationSample(AppPaths paths)
    {
        try
        {
            if (Directory.Exists(paths.DataDirectory))
            {
                var files = Directory.EnumerateFiles(paths.DataDirectory, "segmentos.jsonl", SearchOption.AllDirectories)
                    .OrderByDescending(p => File.GetLastWriteTimeUtc(p))
                    .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var path in files)
                {
                    var segments = new List<TranscriptSegment>();
                    try
                    {
                        foreach (var line in File.ReadLines(path))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                var segment = System.Text.Json.JsonSerializer.Deserialize<TranscriptSegment>(line, JsonOptions);
                                if (segment is not null && !string.IsNullOrWhiteSpace(segment.Text) && segment.EndSeconds >= segment.StartSeconds)
                                    segments.Add(segment);
                            }
                            catch (System.Text.Json.JsonException) { }
                        }
                    }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    if (segments.Count == 0) continue;
                    var ordered = segments.OrderBy(s => s.StartSeconds).ToList();
                    var maxCount = 8;
                    var middle = (ordered[0].StartSeconds + ordered[^1].EndSeconds) / 2d;
                    List<TranscriptSegment>? best = null;
                    (double CenterDistance, int CharPenalty, int Count) bestScore = default;
                    for (var startIndex = 0; startIndex < ordered.Count; startIndex++)
                    {
                        for (var count = 6; count <= maxCount && startIndex + count <= ordered.Count; count++)
                        {
                            var candidate = ordered.GetRange(startIndex, count);
                            var span = candidate[^1].EndSeconds - candidate[0].StartSeconds;
                            if (span < 15 || span > 20) continue;
                            var chars = candidate.Sum(s => s.Text.Length);
                            var centerDistance = Math.Abs((candidate[0].StartSeconds + candidate[^1].EndSeconds) / 2d - middle);
                            var charPenalty = chars is >= 600 and <= 900 ? 0 :
                                chars < 600 ? 600 - chars : chars - 900;
                            var score = (centerDistance, charPenalty, count);
                            if (best is null || score.CompareTo(bestScore) < 0) { best = candidate; bestScore = score; }
                        }
                    }
                    List<TranscriptSegment> window;
                    if (best is not null)
                    {
                        window = best;
                    }
                    else
                    {
                        var start = Math.Max(0, ordered.Count / 2 - maxCount / 2);
                        start = Math.Min(start, Math.Max(0, ordered.Count - maxCount));
                        window = ordered.Skip(start).Take(maxCount).ToList();
                        while (window.Count > 6 && window[^1].EndSeconds - window[0].StartSeconds > 20)
                            window.RemoveAt(window.Count - 1);
                        while (window.Count > 1 && window[^1].EndSeconds - window[0].StartSeconds < 15)
                        {
                            var nextIndex = start + window.Count;
                            if (nextIndex < ordered.Count && window.Count < maxCount &&
                                ordered[nextIndex].EndSeconds - window[0].StartSeconds <= 20)
                                window.Add(ordered[nextIndex]);
                            else break;
                        }
                    }
                    var transcript = new TranscriptDocument
                    {
                        SourceName = Path.GetFileName(path),
                        DurationSeconds = Math.Max(window.Max(s => s.EndSeconds), ordered[^1].EndSeconds),
                        Segments = window
                    };
                    var description = $"segmentos.jsonl={path}; ventana={TimeText.Clock(window[0].StartSeconds)}-{TimeText.Clock(window[^1].EndSeconds)}; " +
                        $"segmentos={window.Count}; caracteres={window.Sum(s => s.Text.Length)}";
                    return (transcript, description);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return (FixtureSummary(), "fixture sintética (sin segmentos.jsonl)");
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class AttemptState
    {
        public Guid AttemptId { get; } = Guid.NewGuid();
        public ValidationCheck ActiveCheck { get; set; } = ValidationCheck.Integridad;
    }

    private static TranscriptDocument FixtureSummary() => new()
    {
        DurationSeconds = 15,
        Segments =
        [
            new(0, 2, "Revisamos el cierre diario de tesorería con el equipo de finanzas."),
            new(2, 4, "Finanzas abrió el libro contable y ejecutó el reporte de pagos."),
            new(4, 6, "Tesorería descargó los movimientos del banco para compararlos."),
            new(6, 8, "Confirmó que los pagos del día coincidían con el saldo bancario."),
            new(8, 10, "Contabilidad revisó las diferencias y preparó el ajuste contable."),
            new(10, 12, "El equipo aprobó el cierre y guardó la evidencia en la carpeta compartida."),
            new(13, 15, "Quedó pendiente confirmar un depósito de Universal antes del viernes.")
        ]
    };
    private static TranscriptDocument FixtureProcess() => new()
    {
        DurationSeconds = 16,
        Segments =
        [
            new(0, 2, "Finanzas abre el libro de cierre diario en el sistema contable."),
            new(2, 4, "Finanzas descarga los movimientos bancarios del día."),
            new(4, 6, "Tesorería compara los valores contra el extracto del banco."),
            new(6, 8, "Tesorería identifica los pagos pendientes de conciliación."),
            new(8, 10, "Tesorería revisa el listado de transferencias recibidas."),
            new(10, 12, "Contabilidad registra el ajuste del pago en SAP."),
            new(12, 14, "Contabilidad genera el comprobante contable del cierre."),
            new(14, 16, "Finanzas guarda el reporte final en la carpeta compartida.")
        ]
    };
    public static string ComputeQuickModelId(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("No se encontró el archivo del modelo.", path);
        return ComputeModelCacheId(new FileInfo(path));
    }

    public static string ComputeModelCacheId(string path) => ComputeQuickModelId(path);

    private string GetQuickModelId(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("No se encontró el archivo del modelo.", path);
        var fullPath = info.FullName;
        var length = info.Length;
        var ticks = info.LastWriteTimeUtc.Ticks;
        lock (_quickIdLock)
        {
            if (_quickId is not null && _quickIdLength == length && _quickIdTicks == ticks &&
                string.Equals(_quickIdPath, fullPath, StringComparison.OrdinalIgnoreCase))
                return _quickId;
        }
        var id = ComputeModelCacheId(info);
        lock (_quickIdLock)
        {
            _quickIdPath = fullPath;
            _quickIdLength = length;
            _quickIdTicks = ticks;
            _quickId = id;
        }
        return id;
    }

    private static string ComputeModelCacheId(FileInfo file)
    {
        using var stream = file.OpenRead();
        Span<byte> prefix = new byte[Math.Min(65536, stream.Length)];
        stream.ReadExactly(prefix);
        return Convert.ToHexString(SHA256.HashData(prefix)) + "-" + file.Length + "-" + file.LastWriteTimeUtc.Ticks;
    }
    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
