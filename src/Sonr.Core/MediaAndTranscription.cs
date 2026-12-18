using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Sonr.Core;

public sealed record MediaInfo(double DurationSeconds, bool HasAudio);

public sealed record EngineProgress(double AudioSecondsProcessed, TranscriptSegment? Segment = null, int? NextChunk = null);

public interface IMediaExtractor
{
    Task<MediaInfo> ProbeAsync(string sourcePath, CancellationToken token);
    Task ExtractAudioAsync(string sourcePath, string destinationWav, double durationSeconds, IProgress<double> progress, CancellationToken token);
}

public interface ITranscriptionEngine
{
    string DisplayName { get; }
    Task TranscribeAsync(
        string audioPath,
        double durationSeconds,
        int startChunk,
        JobOptions options,
        Action<EngineProgress> progress,
        CancellationToken token);
}

public sealed class MediaTools
{
    private readonly AppPaths _paths;

    public MediaTools(AppPaths paths) => _paths = paths;

    public string Tool(string name)
    {
        var portable = Path.Combine(_paths.ToolsDirectory, name + ".exe");
        return File.Exists(portable) ? portable : name;
    }

    public string Python()
    {
        var embedded = EmbeddedAssets.EnsureExtracted();
        if (embedded is not null)
        {
            var embeddedPython = Path.Combine(embedded, "runtime", "python", "python.exe");
            if (File.Exists(embeddedPython)) return embeddedPython;
        }
        var portable = Path.Combine(_paths.RuntimeDirectory, "python", "python.exe");
        return File.Exists(portable) ? portable : "python";
    }

    public string WorkerScript(string name = "transcribir.py")
    {
        var embedded = EmbeddedAssets.EnsureExtracted();
        if (embedded is not null)
        {
            var embeddedScript = Path.Combine(embedded, "worker", name);
            if (File.Exists(embeddedScript)) return embeddedScript;
        }
        var portable = Path.Combine(_paths.BaseDirectory, "worker", name);
        if (File.Exists(portable)) return portable;
        var development = Path.GetFullPath(Path.Combine(_paths.BaseDirectory, "..", "..", "..", "worker", name));
        return File.Exists(development) ? development : portable;
    }

    public string? ModelDirectory()
    {
        var embedded = EmbeddedAssets.EnsureExtracted();
        if (embedded is not null)
        {
            var embeddedModel = Path.Combine(embedded, "modelos", "whisper");
            if (File.Exists(Path.Combine(embeddedModel, "model.bin"))) return embeddedModel;
        }
        var portable = Path.Combine(_paths.ModelsDirectory, "whisper");
        if (File.Exists(Path.Combine(portable, "model.bin"))) return portable;
        var standard = Path.Combine(_paths.ModelsDirectory, "estandar");
        return File.Exists(Path.Combine(standard, "model.bin")) ? standard : null;
    }

}

public sealed class FfmpegExtractor : IMediaExtractor
{
    private readonly MediaTools _tools;
    public FfmpegExtractor(MediaTools tools) => _tools = tools;

    public async Task<MediaInfo> ProbeAsync(string sourcePath, CancellationToken token)
    {
        var result = await RunAsync(_tools.Tool("ffprobe"),
            ["-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", sourcePath], token);
        if (result.ExitCode != 0 || !double.TryParse(result.Output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || duration <= 0)
            throw new InvalidDataException("El archivo no contiene una pista de audio válida o está dañado.");

        var audio = await RunAsync(_tools.Tool("ffprobe"),
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_type", "-of", "csv=p=0", sourcePath], token);
        return new MediaInfo(duration, audio.ExitCode == 0 && audio.Output.Contains("audio", StringComparison.OrdinalIgnoreCase));
    }

    public async Task ExtractAudioAsync(string sourcePath, string destinationWav, double durationSeconds, IProgress<double> progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationWav)!);
        progress.Report(0);
        var result = await RunAsync(_tools.Tool("ffmpeg"),
            ["-hide_banner", "-loglevel", "error", "-y", "-i", sourcePath, "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", destinationWav], token);
        if (result.ExitCode != 0 || !File.Exists(destinationWav))
            throw new InvalidDataException("FFmpeg no pudo extraer el audio: " + result.Error.Trim());
        progress.Report(1);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"No se pudo iniciar {executable}.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            throw;
        }
        return (process.ExitCode, await output, await error);
    }
}

public sealed class LocalWhisperEngine : ITranscriptionEngine
{
    private readonly MediaTools _tools;
    public string DisplayName => "Motor de transcripción local";

    public LocalWhisperEngine(MediaTools tools) => _tools = tools;

    public async Task TranscribeAsync(
        string audioPath,
        double durationSeconds,
        int startChunk,
        JobOptions options,
        Action<EngineProgress> progress,
        CancellationToken token)
    {
        var script = _tools.WorkerScript();
        var model = _tools.ModelDirectory();
        if (!File.Exists(script)) throw new FileNotFoundException("No se encontró el componente local de transcripción.", script);
        if (model is null) throw new FileNotFoundException("No hay un modelo de voz local en la carpeta modelos. Sonr no descarga modelos.");

        var threads = ProgressCalculator.AutomaticThreads(Environment.ProcessorCount);
        var start = new ProcessStartInfo(_tools.Python())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-I", script, "--audio", audioPath, "--model", model, "--language", options.Idioma, "--threads", threads.ToString(), "--start-chunk", startChunk.ToString() })
            start.ArgumentList.Add(arg);
        start.Environment["HF_HUB_OFFLINE"] = "1";
        start.Environment["TRANSFORMERS_OFFLINE"] = "1";
        start.Environment["PYTHONNOUSERSITE"] = "1";
        start.Environment["PYTHONUTF8"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el motor de voz.");
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;
                var type = root.GetProperty("type").GetString();
                if (type == "segment")
                {
                    var text = root.GetProperty("text").GetString() ?? "";
                    var segment = new TranscriptSegment(
                        root.GetProperty("start").GetDouble(),
                        root.GetProperty("end").GetDouble(),
                        text,
                        root.TryGetProperty("probability", out var p) ? p.GetDouble() : 1,
                        root.TryGetProperty("probability", out var low) && low.GetDouble() < 0.35);
                    progress(new EngineProgress(segment.EndSeconds, segment));
                }
                else if (type == "progress")
                    progress(new EngineProgress(root.GetProperty("audio_seconds").GetDouble()));
                else if (type == "chunk_done")
                    progress(new EngineProgress(0, NextChunk: root.GetProperty("next_chunk").GetInt32()));
            }
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("El motor de voz terminó con error: " + (await stderr).Trim());
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            throw;
        }
    }
}

