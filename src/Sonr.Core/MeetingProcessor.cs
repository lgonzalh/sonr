using System.IO;
using System.Text;
using System.Text.Json;

namespace Sonr.Core;

public sealed class MeetingProcessor
{
    private readonly AppPaths _paths;
    private readonly JobStore _store;
    private readonly IMediaExtractor _media;
    private readonly ITranscriptionEngine _engine;
    private readonly IAnalizadorLocal _analizador;
    private long _microSequence;
    public EventHandler<ProgressSnapshot>? ProgressChanged;

    public MeetingProcessor(AppPaths paths, JobStore store, IMediaExtractor media, ITranscriptionEngine engine, IAnalizadorLocal analizador)
    {
        _paths = paths; _store = store; _media = media; _engine = engine; _analizador = analizador;
    }

    public async Task TranscribeAsync(JobRecord job, string outputRoot, CancellationToken token)
    {
        job.Status = JobStatus.Procesando;
        job.Error = null;
        await _store.SaveJobAsync(job, CancellationToken.None);
        try
        {
            await _store.AppendLogAsync(job.Id, "Proceso de transcripción iniciado", CancellationToken.None);
            await _store.AppendLogAsync(job.Id,
                $"Política automática: {ProgressCalculator.AutomaticThreads(Environment.ProcessorCount)} hilos de inferencia; suspensión bloqueada solo durante el trabajo activo.",
                CancellationToken.None);
            EmitMicro(job, "audio-probe", "Comprobando archivo", null, true);
            var media = await _media.ProbeAsync(job.SourcePath, token);
            EmitMicro(job, "audio-probe", "Comprobando audio", 100, false);
            if (!media.HasAudio) throw new InvalidDataException("El archivo no contiene audio.");
            job.DurationSeconds = media.DurationSeconds;
            var jobDirectory = _paths.JobDirectory(job.Id);
            var wav = Path.Combine(jobDirectory, "audio.wav");
            job.Stage = ProcessingStage.Audio;
            Report(job, 0.15, token);
            if (!File.Exists(wav))
            {
                EmitMicro(job, "audio-extract", "Extrayendo PCM", null, true);
                await _media.ExtractAudioAsync(job.SourcePath, wav, media.DurationSeconds, new ActionProgress(x =>
                {
                    EmitMicro(job, "audio-extract", "Extrayendo PCM", x <= 0 ? null : x * 100, x <= 0);
                    Report(job, 0.15 + x * 0.85, token);
                }), token);
            }
            EmitMicro(job, "audio-ready", "Audio preparado", 100, false);
            Report(job, 1, token);
            job.Stage = ProcessingStage.DeteccionVoz;
            EmitMicro(job, "voice-prepare", "Preparando detección de voz", null, true);
            Report(job, 1, token);
            EmitMicro(job, "voice-ready", "Voz preparada", 100, false);

            var transcript = await _store.LoadTranscriptAsync(job.Id, token) ?? new TranscriptDocument
            {
                SourceName = job.DisplayName,
                Language = job.Options.Idioma,
                DurationSeconds = media.DurationSeconds
            };
            transcript.DurationSeconds = media.DurationSeconds;
            job.Stage = ProcessingStage.Transcripcion;
            Report(job, ServedFraction(transcript.Segments, media.DurationSeconds), token);
            if (job.CompletedSegment != int.MaxValue)
            {
                EmitMicro(job, "asr-load", "Cargando modelo de transcripción", null, true);
                await _engine.TranscribeAsync(wav, media.DurationSeconds, job.CompletedSegment, job.Options, update =>
                {
                    if (update.Segment is { } segment)
                    {
                        if (!transcript.Segments.Any(s => Math.Abs(s.StartSeconds - segment.StartSeconds) < 0.05 && s.Text == segment.Text))
                            transcript.Segments.Add(segment);
                        transcript.Segments.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));
                        _store.SaveTranscriptCheckpoint(job.Id, transcript);
                    }
                    if (update.NextChunk is { } nextChunk) job.CompletedSegment = Math.Max(job.CompletedSegment, nextChunk);
                    var currentFraction = Math.Max(ServedFraction(transcript.Segments, media.DurationSeconds), media.DurationSeconds <= 0 ? 0 : update.AudioSecondsProcessed / media.DurationSeconds);
                    EmitMicro(job, "asr-process", "Procesando transcripción", currentFraction <= 0 ? null : currentFraction * 100, currentFraction <= 0);
                    Report(job, currentFraction, token);
                }, token);
            await _store.SaveTranscriptAsync(job.Id, transcript, token);
            await SaveSegmentosJsonlAsync(job.Id, transcript, token);
            job.CompletedSegment = int.MaxValue;
            }
            EmitMicro(job, "asr-ready", "Transcripción completada", 100, false);
            Report(job, 1, token);

            job.Stage = ProcessingStage.Documentos;
            EmitMicro(job, "documents-write", "Escribiendo transcripción", null, true);
            Report(job, 0, token);
            var txtPath = await MeetingOutputs.GenerateTxtAsync(job, transcript, outputRoot, token);
            job.OutputDirectory = Path.GetDirectoryName(txtPath)!;
            EmitMicro(job, "documents-verified", "Transcripción verificada", 100, false);
            Report(job, 1, token);
            job.Status = JobStatus.Transcrito;
            await _store.SaveJobAsync(job, token);
            await _store.AppendLogAsync(job.Id, "Transcripción generada", token);
        }
        catch (OperationCanceledException)
        {
            EmitMicro(job, "cancelled", "Cancelado", null, false);
            job.Status = JobStatus.Cancelado;
            await _store.SaveJobAsync(job, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            EmitMicro(job, "error", "Error en la subtarea: " + Short(ex.Message), null, false);
            job.Status = JobStatus.Error;
            job.Error = ex.Message;
            await _store.SaveJobAsync(job, CancellationToken.None);
            await _store.AppendLogAsync(job.Id, "Error: " + ex.Message, CancellationToken.None);
            throw;
        }
    }

    public async Task AnalyzeAsync(JobRecord job, CancellationToken token)
    {
        if (job.Status != JobStatus.Transcrito && job.Status != JobStatus.Listo)
            throw new InvalidOperationException("El video debe estar transcrito antes de generar resumen y diagrama.");

        job.Status = JobStatus.Procesando;
        job.Error = null;
        await _store.SaveJobAsync(job, CancellationToken.None);
        try
        {
            await _store.AppendLogAsync(job.Id, "Generación de resumen y diagrama iniciada", CancellationToken.None);
            var transcript = await LoadTranscriptOrSegmentosAsync(job, token) ?? throw new InvalidDataException("No hay transcripción disponible.");
            
            job.Stage = ProcessingStage.Resumen;
            EmitMicro(job, "summary-generate", "Generando resumen", null, true);
            Report(job, 0, token);
            var resumen = await _analizador.ResumirAsync(transcript, job.Options, new ActionProgress(x =>
            {
                if (x >= 1) EmitMicro(job, "summary-validated", "Validando resumen", 100, false);
                else EmitMicro(job, "summary-generate", "Generando resumen", x <= 0 ? null : x * 100, x <= 0);
                Report(job, x, token);
            }), token);
            Report(job, 1, token);

            ProcesoDocumento? proceso = null;
            ProcedimientoDocumento procedimiento = new();
            if (job.Options.GenerarDiagrama)
            {
                job.Stage = ProcessingStage.Diagrama;
                EmitMicro(job, "diagram-generate", "Generando diagrama", null, true);
                Report(job, 0, token);
                proceso = await _analizador.ExtraerProcesoAsync(transcript, resumen, job.Options, new ActionProgress(x =>
                {
                    if (x >= 1) EmitMicro(job, "diagram-validate", "Validando áreas y pasos", 100, false);
                    else EmitMicro(job, "diagram-generate", "Generando diagrama", x <= 0 ? null : x * 100, x <= 0);
                    Report(job, x, token);
                }), token);
                Report(job, 1, token);
            }

            // El modelo único se construye SIEMPRE en el flujo B; el checkbox solo decide si se renderiza el HTML.
            procedimiento = await _analizador.ExtraerProcedimientoAsync(transcript, resumen, proceso ?? new ProcesoDocumento(), job.Options, new ActionProgress(x => Report(job, x, token)), token);

            // Guardar procedimiento.json en la carpeta interna del trabajo (nunca en la carpeta de resultados).
            var jobDir = _paths.JobDirectory(job.Id);
            Directory.CreateDirectory(jobDir);
            await File.WriteAllTextAsync(Path.Combine(jobDir, "procedimiento.json"),
                System.Text.Json.JsonSerializer.Serialize(procedimiento, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), token);

            // El párrafo del resumen se genera SOLO desde los nodos del procedimiento (máximo 120 palabras, sin hechos inventados).
            var resumenDesdeNodos = await _analizador.GenerarResumenDesdeNodosAsync(procedimiento.Nodos, job.Options, new ActionProgress(x => Report(job, x, token)), token);
            if (!string.IsNullOrWhiteSpace(resumenDesdeNodos)) resumen.Resumen = resumenDesdeNodos;

            job.Stage = ProcessingStage.Documentos;
            EmitMicro(job, "documents-write", "Escribiendo resumen y diagrama", null, true);
            Report(job, 0, token);
            var existingDir = !string.IsNullOrWhiteSpace(job.OutputDirectory) && Directory.Exists(job.OutputDirectory);
            var outputRoot = existingDir ? job.OutputDirectory! : _paths.DefaultOutputDirectory;
            var outputs = await MeetingOutputs.GenerateAsync(job, transcript, resumen, procedimiento, outputRoot,
                "data:image/png;base64,AAAA", token, useExistingFolder: existingDir);
            job.OutputDirectory = outputs.Directory;
            EmitMicro(job, "documents-verified", "Documentos verificados", 100, false);
            Report(job, 1, token);
            job.Status = JobStatus.Listo;
            await _store.SaveJobAsync(job, token);
            await _store.AppendLogAsync(job.Id, "Resumen y diagrama generados", token);
        }
        catch (OperationCanceledException)
        {
            EmitMicro(job, "cancelled", "Cancelado", null, false);
            job.Status = JobStatus.Cancelado;
            await _store.SaveJobAsync(job, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            EmitMicro(job, "error", "Error en la subtarea: " + Short(ex.Message), null, false);
            job.Status = JobStatus.Error;
            job.Error = ex.Message;
            await _store.SaveJobAsync(job, CancellationToken.None);
            await _store.AppendLogAsync(job.Id, "Error: " + ex.Message, CancellationToken.None);
            throw;
        }
    }

    public async Task ProcessAsync(JobRecord job, string outputRoot, string faviconDataUri, CancellationToken token)
    {
        await TranscribeAsync(job, outputRoot, token);
        if (job.Status == JobStatus.Transcrito)
        {
            await AnalyzeAsync(job, token);
        }
    }

    private void Report(JobRecord job, double fraction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        fraction = Math.Clamp(fraction, 0, 1);
        job.StageProgress = fraction;
        var isFlowA = job.Stage <= ProcessingStage.Transcripcion;
        job.ProgressPercent = ProgressCalculator.VideoPercent(job.Stage, fraction, job.Options.GenerarDiagrama, isFlowA);
        ProgressChanged?.Invoke(this, new ProgressSnapshot(job.Stage, fraction * 100, job.ProgressPercent, job.ProgressPercent, TimeSpan.Zero, TimeSpan.Zero));
    }
    private void EmitMicro(JobRecord job, string id, string title, double? percent, bool indeterminate)
    {
        var micro = new MicroTaskSnapshot(Interlocked.Increment(ref _microSequence), id, title,
            percent is { } value ? Math.Clamp(value, 0, 100) : null, indeterminate);
        ProgressChanged?.Invoke(this, new ProgressSnapshot(job.Stage, job.StageProgress * 100, job.ProgressPercent, job.ProgressPercent,
            TimeSpan.Zero, TimeSpan.Zero, micro));
    }
    private static string Short(string text) => text.Length <= 70 ? text : text[..67] + "…";
    private static double ServedFraction(IEnumerable<TranscriptSegment> segments, double duration) =>
        duration <= 0 ? 0 : Math.Clamp(segments.Select(s => s.EndSeconds).DefaultIfEmpty(0).Max() / duration, 0, 1);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private async Task SaveSegmentosJsonlAsync(Guid jobId, TranscriptDocument transcript, CancellationToken token)
    {
        var jobDir = _paths.JobDirectory(jobId);
        Directory.CreateDirectory(jobDir);
        var path = Path.Combine(jobDir, "segmentos.jsonl");
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        foreach (var segment in transcript.Segments.OrderBy(s => s.StartSeconds))
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(JsonSerializer.Serialize(segment, JsonOptions));
        }
    }

    private async Task<TranscriptDocument?> LoadTranscriptOrSegmentosAsync(JobRecord job, CancellationToken token)
    {
        var segmentosPath = Path.Combine(_paths.JobDirectory(job.Id), "segmentos.jsonl");
        if (File.Exists(segmentosPath))
        {
            var segments = new List<TranscriptSegment>();
            foreach (var line in await File.ReadAllLinesAsync(segmentosPath, token))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var segment = JsonSerializer.Deserialize<TranscriptSegment>(line, JsonOptions);
                    if (segment is not null) segments.Add(segment);
                }
                catch (JsonException) { }
            }
            if (segments.Count > 0)
            {
                return new TranscriptDocument
                {
                    SourceName = job.DisplayName,
                    Language = job.Options.Idioma,
                    DurationSeconds = Math.Max(job.DurationSeconds, segments.Max(s => s.EndSeconds)),
                    Segments = segments
                };
            }
        }

        return await _store.LoadTranscriptAsync(job.Id, token);
    }

    private sealed class ActionProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}