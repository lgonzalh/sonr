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

    public async Task ProcessAsync(JobRecord job, string outputRoot, string faviconDataUri, CancellationToken token)
    {
        job.Status = JobStatus.Procesando;
        job.Error = null;
        await _store.SaveJobAsync(job, CancellationToken.None);
        try
        {
            await _store.AppendLogAsync(job.Id, "Proceso iniciado", CancellationToken.None);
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
                EmitMicro(job, "whisper-load", "Cargando Whisper", null, true);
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
                    EmitMicro(job, "whisper-process", "Procesando transcripción", currentFraction <= 0 ? null : currentFraction * 100, currentFraction <= 0);
                    Report(job, currentFraction, token);
                }, token);
                await _store.SaveTranscriptAsync(job.Id, transcript, token);
                job.CompletedSegment = int.MaxValue;
            }
            EmitMicro(job, "whisper-ready", "Transcripción completada", 100, false);
            Report(job, 1, token);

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

            job.Stage = ProcessingStage.Documentos;
            EmitMicro(job, "documents-write", "Escribiendo TXT, DOCX y HTML", null, true);
            Report(job, 0, token);
            var root = string.IsNullOrWhiteSpace(job.OutputDirectory) ? outputRoot : job.OutputDirectory;
            var outputs = await MeetingOutputs.GenerateAsync(job, transcript, resumen, proceso, root, faviconDataUri, token);
            job.OutputDirectory = outputs.Directory;
            EmitMicro(job, "documents-verified", "Documentos verificados", 100, false);
            Report(job, 1, token);
            job.Status = JobStatus.Listo;
            await _store.SaveJobAsync(job, token);
            await _store.AppendLogAsync(job.Id, "Entregables generados", token);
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

    private void Report(JobRecord job, double fraction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        fraction = Math.Clamp(fraction, 0, 1);
        job.StageProgress = fraction;
        job.ProgressPercent = ProgressCalculator.VideoPercent(job.Stage, fraction, job.Options.GenerarDiagrama);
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

    private sealed class ActionProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
