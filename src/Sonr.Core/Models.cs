using System.Text.Json.Serialization;

namespace Sonr.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobStatus { EnCola, Procesando, Pausado, Cancelado, Transcrito, Listo, Error }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProcessingStage { Audio = 0, DeteccionVoz = 1, Transcripcion = 2, Resumen = 3, Diagrama = 4, Documentos = 5 }

public sealed record JobOptions
{
    public string Perfil { get; init; } = "Máxima fidelidad (modelo de transcripción local)";
    public string Idioma { get; init; } = "es";
    public string UsoCpu { get; init; } = "Normal";
    public bool MarcasTiempo { get; init; }
    public bool GenerarDiagrama { get; init; }
    public bool EvitarSuspension { get; init; } = true;
}

public sealed class JobRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string SourcePath { get; set; }
    public required string DisplayName { get; set; }
    public double DurationSeconds { get; set; }
    public JobStatus Status { get; set; } = JobStatus.EnCola;
    public ProcessingStage Stage { get; set; } = ProcessingStage.Audio;
    public double StageProgress { get; set; }
    public double ProgressPercent { get; set; }
    public int CompletedSegment { get; set; }
    public JobOptions Options { get; set; } = new();
    public string? OutputDirectory { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record TranscriptSegment(
    double StartSeconds,
    double EndSeconds,
    string Text,
    double Confidence = 1,
    bool LowConfidence = false);

public sealed class TranscriptDocument
{
    public string SourceName { get; set; } = "";
    public string Language { get; set; } = "es";
    public double DurationSeconds { get; set; }
    public List<TranscriptSegment> Segments { get; set; } = [];
    public string? Warning { get; set; }
}

public sealed record ProgressSnapshot(
    ProcessingStage Stage,
    double StagePercent,
    double VideoPercent,
    double GlobalPercent,
    TimeSpan Elapsed,
    TimeSpan Remaining,
    MicroTaskSnapshot? MicroTask = null);

public sealed record MicroTaskSnapshot(
    long Sequence,
    string Id,
    string Title,
    double? Percent,
    bool Indeterminate);

public sealed class NodoProcedimiento
{
    public string Id { get; set; } = "";
    public string Titulo { get; set; } = "";
    public string Resumen { get; set; } = "";
    public string Carril { get; set; } = "";
    public double Inicio { get; set; }
    public double Fin { get; set; }
    public List<string> Pasos { get; set; } = [];
}

public sealed class ProcedimientoDocumento
{
    public List<NodoProcedimiento> Nodos { get; set; } = [];
    public List<string> Decisiones { get; set; } = [];
    public List<string> Pendientes { get; set; } = [];
}

public static class TimeText
{
    public static string Clock(double seconds, bool includeHours = true)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return includeHours ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public static string Duration(TimeSpan value) =>
        value.TotalHours >= 1
            ? $"{(int)value.TotalHours} h {value.Minutes:00} min"
            : $"{value.Minutes} min {value.Seconds:00} s";
}
