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
        (ValidationCheck.Carga, "Carga mediante llama-cli", 10),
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

    public bool IsValidFor(string path, string toolFingerprint, string validatorVersion, string schemaVersion)
    {
        if (!File.Exists(path)) return false;
        var file = new FileInfo(path);
        return file.Length == SizeBytes && file.LastWriteTimeUtc.Ticks == LastWriteUtcTicks &&
            string.Equals(Path.GetFullPath(path), ModelPath, StringComparison.OrdinalIgnoreCase) &&
            ToolFingerprint == toolFingerprint && ValidatorVersion == validatorVersion && SchemaVersion == schemaVersion;
    }
}

public sealed class CertificateStore
{
    private readonly string _directory;
    public CertificateStore(AppPaths paths) => _directory = Path.Combine(paths.DataDirectory, "modelos", "certificados");
    public ModelValidationCertificate? FindValid(string path, string toolFingerprint, string validatorVersion, string schemaVersion)
    {
        if (!Directory.Exists(_directory)) return null;
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            try
            {
                var cert = System.Text.Json.JsonSerializer.Deserialize<ModelValidationCertificate>(File.ReadAllText(file));
                if (cert?.IsValidFor(path, toolFingerprint, validatorVersion, schemaVersion) == true) return cert;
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

public sealed class ModelCompatibilityValidator
{
    public const string ValidatorVersion = "sonr-model-validation-1";
    public const string SchemaVersion = "summary-v3+process-v4+outputs-v2";
    private readonly AppPaths _paths;
    private readonly string _executable;

    public ModelCompatibilityValidator(AppPaths paths)
    {
        _paths = paths;
        _executable = Path.Combine(paths.ToolsDirectory, "llama", "llama-cli.exe");
    }

    public string ToolFingerprint => File.Exists(_executable) ? Sha256(_executable) : "missing";
    public ModelValidationCertificate? FindValidCached(string path) =>
        new CertificateStore(_paths).FindValid(path, ToolFingerprint, ValidatorVersion, SchemaVersion);

    public async Task<ModelValidationCertificate> ValidateAsync(string modelPath, IProgress<ValidationProgress> progress, CancellationToken token)
    {
        var attempt = Guid.NewGuid();
        void Report(ValidationCheck check, double percent, bool indeterminate, string status, string message) =>
            progress.Report(new ValidationProgress(attempt, modelPath, check, percent, indeterminate, status, message));
        var started = DateTimeOffset.UtcNow;
        var file = new FileInfo(modelPath);
        if (!file.Exists || file.Length == 0 || !GgufCatalog.HasGgufHeader(modelPath))
        {
            Report(ValidationCheck.Integridad, 0, false, "No apto", "El archivo no es un GGUF completo.");
            throw new InvalidDataException("El archivo no es un GGUF completo.");
        }
        Report(ValidationCheck.Integridad, 0, true, "Validando", ModelValidationProgress.Title(ValidationCheck.Integridad));
        var modelHash = await Task.Run(() => Sha256(modelPath), token);
        Report(ValidationCheck.Integridad, 5, false, "Validando", "Integridad GGUF verificada");
        var options = new JobOptions { Perfil = "GGUF local", UsoCpu = "Automático", EvitarSuspension = true };
        var analyzer = new LlamaLocalAnalyzer(_paths, _executable, modelPath);

        Report(ValidationCheck.Carga, 5, true, "Validando", ModelValidationProgress.Title(ValidationCheck.Carga));
        await analyzer.ProbeCompatibilityAsync(options, token);
        Report(ValidationCheck.Carga, 15, false, "Validando", "Modelo cargado por llama.cpp");

        var summaryTranscript = FixtureSummary();
        Report(ValidationCheck.ResumenGenerado, 15, true, "Validando", ModelValidationProgress.Title(ValidationCheck.ResumenGenerado));
        var summary = await analyzer.ResumirAsync(summaryTranscript, options, new Progress<double>(), token);
        if (summary.Resumen.Length < 25 || summary.Hitos.Count == 0 || summary.PuntosClave.Count == 0)
            throw new InvalidDataException("El resumen de prueba está incompleto.");
        Report(ValidationCheck.ResumenGenerado, 45, false, "Validando", "Resumen de prueba generado");
        Report(ValidationCheck.ResumenValidado, 45, false, "Validando", ModelValidationProgress.Title(ValidationCheck.ResumenValidado));
        if (summary.Hitos.Any(h => string.IsNullOrWhiteSpace(h.Texto)))
            throw new InvalidDataException("Los hitos de prueba no contienen evidencia válida.");
        Report(ValidationCheck.ResumenValidado, 50, false, "Validando", "Resumen apto para DOCX");

        var processTranscript = FixtureProcess();
        Report(ValidationCheck.DiagramaGenerado, 50, true, "Validando", ModelValidationProgress.Title(ValidationCheck.DiagramaGenerado));
        var process = await analyzer.ExtraerProcesoAsync(processTranscript, summary, options, new Progress<double>(), token);
        if (!process.EsProceso || process.Carriles.Count < 3 || process.Pasos.Count < 6 || process.Flechas.Count == 0)
            throw new InvalidDataException("El modelo no generó el proceso de prueba completo.");
        Report(ValidationCheck.DiagramaGenerado, 80, false, "Validando", "Diagrama de prueba generado");
        Report(ValidationCheck.DiagramaValidado, 80, true, "Validando", ModelValidationProgress.Title(ValidationCheck.DiagramaValidado));
        if (Enumerable.Range(0, 3).Any(lane => process.Pasos.All(p => p.Carril != lane)) ||
            process.Pasos.Select(p => p.Titulo.Trim().ToLowerInvariant()).Distinct().Count() < 6)
            throw new InvalidDataException("El diagrama no contiene tres áreas y seis pasos distintos.");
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
            var outputs = await MeetingOutputs.GenerateAsync(job, processTranscript, summary, process, validationRoot, "data:image/png;base64,AAAA", token);
            if (new FileInfo(outputs.Txt).Length == 0 || new FileInfo(outputs.Docx).Length == 0 ||
                outputs.Html is null || new FileInfo(outputs.Html).Length == 0)
                throw new InvalidDataException("No se pudieron construir los tres entregables de prueba.");
        }
        finally { if (Directory.Exists(validationRoot)) Directory.Delete(validationRoot, true); }
        Report(ValidationCheck.Entregables, 95, false, "Validando", "TXT, DOCX y HTML verificados");

        Report(ValidationCheck.Certificado, 95, false, "Validando", ModelValidationProgress.Title(ValidationCheck.Certificado));
        var certificate = new ModelValidationCertificate
        {
            ModelSha256 = modelHash, ModelPath = Path.GetFullPath(modelPath), SizeBytes = file.Length,
            LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks, ToolFingerprint = ToolFingerprint,
            ValidatorVersion = ValidatorVersion, SchemaVersion = SchemaVersion,
            ValidatedUtc = DateTimeOffset.UtcNow, DurationSeconds = (DateTimeOffset.UtcNow - started).TotalSeconds,
            SummaryPassed = true, DiagramPassed = true, DeliverablesPassed = true
        };
        new CertificateStore(_paths).Save(certificate);
        Report(ValidationCheck.Certificado, 100, false, "Verificado", "Apto para resumen, diagrama y entregables");
        return certificate;
    }

    private static TranscriptDocument FixtureSummary() => new()
    {
        DurationSeconds = 45,
        Segments =
        [
            new(0, 5, "Revisamos el cierre diario de tesorería."),
            new(6, 11, "La jefa de finanzas abrió el libro y ejecutó el reporte."),
            new(12, 18, "Confirmó que los pagos del día coincidían con el banco."),
            new(19, 25, "Se decidió revisar cada código de autorización duplicado."),
            new(26, 32, "Quedó pendiente confirmar un depósito de Universal."),
            new(33, 40, "Guardarán el libro y enviarán el resumen al equipo.")
        ]
    };
    private static TranscriptDocument FixtureProcess() => new()
    {
        DurationSeconds = 70,
        Segments =
        [
            new(2, 8, "Primero, Finanzas abre el libro de cierre diario."),
            new(10, 16, "Después, Finanzas descarga los movimientos bancarios del día."),
            new(18, 24, "A continuación, Tesorería compara valores y códigos contra el banco."),
            new(26, 33, "Si existe un duplicado, Tesorería revisa fecha, monto y medio de pago."),
            new(35, 42, "Cuando coincide, Contabilidad registra el pago en SAP."),
            new(44, 52, "Finalmente, Contabilidad guarda el documento y archiva la evidencia."),
            new(54, 61, "Tesorería confirma que todas las partidas quedaron explicadas.")
        ]
    };
    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
