using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Sonr.Core;

namespace Sonr.App;

/// <summary>Lee los recursos anexados después del host .NET en un único sonr.exe.</summary>
internal static class PortableResources
{
    private const int FooterSize = 32 + 8 + 16;
    private const string MagicText = "SONR_PORTABLE_01";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes(MagicText);

    public static bool NeedsExtraction(AppPaths paths) =>
        ReadBundleInfo() is not null && !ExternalResourcesAvailable(paths) && !ExtractionIsCurrent(paths);

    public static void Extract(AppPaths paths, IProgress<int> progress)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No se pudo localizar sonr.exe.");
        using var file = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        var info = ReadInfo(file) ?? throw new InvalidOperationException("Este ejecutable no contiene el paquete portable completo.");
        using (var payload = new BoundedReadStream(file, info.Offset, info.Length, true))
        {
            var actualHash = SHA256.HashData(payload);
            if (!CryptographicOperations.FixedTimeEquals(actualHash, info.Hash))
                throw new InvalidDataException("El paquete portable está alterado: la huella SHA-256 no coincide.");
        }

        using var bounded = new BoundedReadStream(file, info.Offset, info.Length, true);
        using var archive = new ZipArchive(bounded, ZipArchiveMode.Read, leaveOpen: false);
        var root = Path.GetFullPath(paths.BaseDirectory);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToArray();
        long total = entries.Sum(e => e.Length);
        long written = 0;
        var lastPercent = -1;
        foreach (var entry in entries)
        {
            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El paquete portable contiene una ruta no permitida.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (!File.Exists(destination) || new FileInfo(destination).Length != entry.Length)
            {
                var temporary = destination + ".extrayendo";
                entry.ExtractToFile(temporary, true);
                File.Move(temporary, destination, true);
            }
            written += entry.Length;
            var percent = total == 0 ? 100 : (int)(written * 100 / total);
            if (percent != lastPercent)
            {
                progress.Report(percent);
                lastPercent = percent;
            }
        }
        Directory.CreateDirectory(paths.DataDirectory);
        RemoveObsoleteResources(paths);
        File.WriteAllText(Path.Combine(paths.DataDirectory, "recursos_portables.ok"), info.Stamp());
        progress.Report(100);
    }

    private static void RemoveObsoleteResources(AppPaths paths)
    {
        var obsoleteDirectory = Path.Combine(paths.ModelsDirectory, "parakeet");
        if (Directory.Exists(obsoleteDirectory)) Directory.Delete(obsoleteDirectory, true);
        var obsoleteWorker = Path.Combine(paths.BaseDirectory, "worker", "transcribir_parakeet.py");
        if (File.Exists(obsoleteWorker)) File.Delete(obsoleteWorker);
        var packages = Path.Combine(paths.RuntimeDirectory, "python", "Lib", "site-packages");
        if (Directory.Exists(packages))
            foreach (var directory in Directory.EnumerateDirectories(packages, "sherpa_onnx*"))
                Directory.Delete(directory, true);
    }

    private static bool ExternalResourcesAvailable(AppPaths paths) =>
        File.Exists(Path.Combine(paths.ModelsDirectory, "whisper", "model.bin")) &&
        File.Exists(Path.Combine(paths.ModelsDirectory, "llm", "Qwen2.5-3B-Instruct-Q4_K_M.gguf")) &&
        File.Exists(Path.Combine(paths.ToolsDirectory, "llama", "llama-cli.exe")) &&
        File.Exists(Path.Combine(paths.RuntimeDirectory, "python", "python.exe")) &&
        File.Exists(Path.Combine(paths.ToolsDirectory, "ffmpeg.exe")) &&
        File.Exists(Path.Combine(paths.BaseDirectory, "worker", "transcribir.py"));

    private static bool ExtractionIsCurrent(AppPaths paths)
    {
        var marker = Path.Combine(paths.DataDirectory, "recursos_portables.ok");
        var info = ReadBundleInfo();
        return info is not null && File.Exists(marker) && File.ReadAllText(marker) == info.Stamp() &&
            File.Exists(Path.Combine(paths.ModelsDirectory, "whisper", "model.bin")) &&
            File.Exists(Path.Combine(paths.ModelsDirectory, "llm", "Qwen2.5-3B-Instruct-Q4_K_M.gguf")) &&
            File.Exists(Path.Combine(paths.RuntimeDirectory, "python", "python.exe"));
    }

    private static BundleInfo? ReadBundleInfo()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) || !File.Exists(executable)) return null;
        try
        {
            using var file = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadInfo(file);
        }
        catch (IOException) { return null; }
    }

    private static BundleInfo? ReadInfo(FileStream file)
    {
        if (file.Length < FooterSize) return null;
        file.Position = file.Length - FooterSize;
        var hash = new byte[32];
        var lengthBytes = new byte[8];
        var magic = new byte[16];
        file.ReadExactly(hash);
        file.ReadExactly(lengthBytes);
        file.ReadExactly(magic);
        if (!magic.AsSpan().SequenceEqual(Magic)) return null;
        var length = BitConverter.ToInt64(lengthBytes);
        var offset = file.Length - FooterSize - length;
        if (length <= 0 || offset < 0) return null;
        return new BundleInfo(offset, length, hash);
    }

    private sealed record BundleInfo(long Offset, long Length, byte[] Hash)
    {
        public string Stamp()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0";
            return $"{version}|{Length}|{Convert.ToHexString(Hash)}";
        }
    }

    private sealed class BoundedReadStream(FileStream source, long start, long length, bool leaveOpen) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => _position = Math.Clamp(value, 0, length); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = length - _position;
            if (available <= 0) return 0;
            var wanted = (int)Math.Min(count, available);
            source.Position = start + _position;
            var read = source.Read(buffer, offset, wanted);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            _position = Math.Clamp(target, 0, length);
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && !leaveOpen) source.Dispose();
            base.Dispose(disposing);
        }
    }
}
