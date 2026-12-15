namespace Sonr.Core;

public sealed class MeetingProcessor
{
    private readonly AppPaths _paths;
    private readonly JobStore _store;
    private readonly IMediaExtractor _media;
    private readonly ITranscriptionEngine _engine;
    private readonly IAnalizadorLocal _analizador;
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
            var media = await _media.ProbeAsync(job.SourcePath, token);
            if (!media.HasAudio) throw new InvalidDataException("El archivo no contiene audio.");
            job.DurationSeconds = media.DurationSeconds;
            var jobDirectory = _paths.JobDirectory(job.Id);
            var wav = Path.Combine(jobDirectory, "audio.wav");
            job.Stage = ProcessingStage.Audio;
            Report(job, 0.15, token);
            if (!File.Exists(wav))
                await _media.ExtractAudioAsync(job.SourcePath, wav, media.DurationSeconds, new ActionProgress(x => Report(job, 0.15 + x * 0.85, token)), token);
            Report(job, 1, token);
            job.Stage = ProcessingStage.DeteccionVoz;
            Report(job, 1, token);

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
                    Report(job, currentFraction, token);
                }, token);
                await _store.SaveTranscriptAsync(job.Id, transcript, token);
                job.CompletedSegment = int.MaxValue;
            }
            Report(job, 1, token);

            job.Stage = ProcessingStage.Resumen;
            Report(job, 0, token);
            var resumen = await _analizador.ResumirAsync(transcript, job.Options, new ActionProgress(x => Report(job, x, token)), token);
            Report(job, 1, token);

            ProcesoDocumento? proceso = null;
            if (job.Options.GenerarDiagrama)
            {
                job.Stage = ProcessingStage.Diagrama;
                Report(job, 0, token);
                proceso = await _analizador.ExtraerProcesoAsync(transcript, resumen, job.Options, new ActionProgress(x => Report(job, x, token)), token);
                Report(job, 1, token);
            }

            job.Stage = ProcessingStage.Documentos;
            Report(job, 0, token);
            var root = string.IsNullOrWhiteSpace(job.OutputDirectory) ? outputRoot : job.OutputDirectory;
            var outputs = await MeetingOutputs.GenerateAsync(job, transcript, resumen, proceso, root, faviconDataUri, token);
            job.OutputDirectory = outputs.Directory;
            Report(job, 1, token);
            job.Status = JobStatus.Listo;
            await _store.SaveJobAsync(job, token);
            await _store.AppendLogAsync(job.Id, "Entregables generados", token);
        }
        catch (OperationCanceledException)
        {
            job.Status = JobStatus.Cancelado;
            await _store.SaveJobAsync(job, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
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
    private static double ServedFraction(IEnumerable<TranscriptSegment> segments, double duration) =>
        duration <= 0 ? 0 : Math.Clamp(segments.Select(s => s.EndSeconds).DefaultIfEmpty(0).Max() / duration, 0, 1);

    private sealed class ActionProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
