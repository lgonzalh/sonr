using System.Text.Json;

namespace Sonr.Core;

public sealed class AppPaths
{
    public string BaseDirectory { get; }
    public string DataDirectory => Path.Combine(BaseDirectory, "datos");
    public string SessionsDirectory => Path.Combine(DataDirectory, "sesiones");
    public string SessionDirectory { get; }
    public string JobsDirectory => Path.Combine(SessionDirectory, "trabajos");
    public string TempDirectory => Path.Combine(SessionDirectory, "temporal");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public string DefaultOutputDirectory => Path.Combine(BaseDirectory, "resultados");
    public string ModelsDirectory => Path.Combine(BaseDirectory, "modelos");
    public string ToolsDirectory => Path.Combine(BaseDirectory, "herramientas");
    public string RuntimeDirectory => Path.Combine(BaseDirectory, "runtime");

    public AppPaths(string? baseDirectory = null)
    {
        var runtimeDirectory = baseDirectory
            ?? Path.GetDirectoryName(Environment.ProcessPath)
            ?? AppContext.BaseDirectory;
        var executableDirectory = Path.GetFullPath(runtimeDirectory);
        // La entrega del repositorio deja un único archivo en aplicacion_exe.
        // Los recursos compartidos viven en carpetas hermanas bajo la raíz de Sonr.
        BaseDirectory = string.Equals(Path.GetFileName(executableDirectory.TrimEnd(Path.DirectorySeparatorChar)),
            "aplicacion_exe", StringComparison.OrdinalIgnoreCase)
            ? Directory.GetParent(executableDirectory)?.FullName ?? executableDirectory
            : executableDirectory;
        SessionDirectory = Path.Combine(SessionsDirectory, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        // Las colas son de sesión: al arrancar se descartan restos de ejecuciones anteriores.
        if (Directory.Exists(SessionsDirectory)) Directory.Delete(SessionsDirectory, true);
        foreach (var path in new[] { JobsDirectory, TempDirectory, LogsDirectory, DefaultOutputDirectory })
            Directory.CreateDirectory(path);
    }

    public string JobDirectory(Guid id) => Path.Combine(JobsDirectory, id.ToString("N"));
    public void CleanupSession()
    {
        if (Directory.Exists(SessionDirectory)) Directory.Delete(SessionDirectory, true);
    }
}

public sealed class JobStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JobStore(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureCreated();
    }

    public async Task SaveJobAsync(JobRecord job, CancellationToken token = default)
    {
        job.UpdatedUtc = DateTimeOffset.UtcNow;
        await WriteAtomicAsync(JobFile(job.Id), job, token);
    }

    public async Task<JobRecord?> LoadJobAsync(Guid id, CancellationToken token = default)
    {
        var file = JobFile(id);
        if (!File.Exists(file)) return null;
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        return await JsonSerializer.DeserializeAsync<JobRecord>(stream, JsonOptions, token);
    }

    public async Task<IReadOnlyList<JobRecord>> LoadAllAsync(CancellationToken token = default)
    {
        var jobs = new List<JobRecord>();
        foreach (var file in Directory.EnumerateFiles(_paths.JobsDirectory, "trabajo.json", SearchOption.AllDirectories))
        {
            try
            {
                await using var stream = File.OpenRead(file);
                var job = await JsonSerializer.DeserializeAsync<JobRecord>(stream, JsonOptions, token);
                if (job is not null) jobs.Add(job);
            }
            catch (JsonException) { }
        }
        return jobs.OrderBy(j => j.CreatedUtc).ToArray();
    }

    public async Task SaveTranscriptAsync(Guid id, TranscriptDocument transcript, CancellationToken token = default)
        => await WriteAtomicAsync(TranscriptFile(id), transcript, token);

    public void SaveTranscriptCheckpoint(Guid id, TranscriptDocument transcript)
    {
        var file = TranscriptFile(id);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, transcript, JsonOptions);
            stream.Flush(true);
        }
        File.Move(temp, file, true);
    }

    public async Task<TranscriptDocument?> LoadTranscriptAsync(Guid id, CancellationToken token = default)
    {
        var file = TranscriptFile(id);
        if (!File.Exists(file)) return null;
        await using var stream = File.OpenRead(file);
        return await JsonSerializer.DeserializeAsync<TranscriptDocument>(stream, JsonOptions, token);
    }

    public async Task AppendLogAsync(Guid id, string message, CancellationToken token = default)
    {
        Directory.CreateDirectory(_paths.JobDirectory(id));
        var line = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, message });
        await File.AppendAllTextAsync(Path.Combine(_paths.JobDirectory(id), "proceso.jsonl"), line + Environment.NewLine, token);
    }

    private string JobFile(Guid id) => Path.Combine(_paths.JobDirectory(id), "trabajo.json");
    private string TranscriptFile(Guid id) => Path.Combine(_paths.JobDirectory(id), "transcripcion.json");

    private async Task WriteAtomicAsync<T>(string file, T value, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, token);
                await stream.FlushAsync(token);
            }
            File.Move(temp, file, true);
        }
        finally { _gate.Release(); }
    }
}
