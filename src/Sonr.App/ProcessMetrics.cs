using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sonr.App;

public sealed record ProcessMetrics(double CpuPercent, double WorkingSetGb, double ChildrenGb);

public interface IProcessMetricsProvider : IDisposable
{
    ProcessMetrics Sample();
}

/// <summary>Muestrea Sonr y todos los procesos descendientes reales de la sesión.</summary>
public sealed class ProcessTreeMetricsProvider : IProcessMetricsProvider
{
    private readonly int _rootPid = Environment.ProcessId;
    private readonly int _cores = Environment.ProcessorCount;
    private Dictionary<int, double>? _previousCpu;
    private long _previousTicks;

    public ProcessMetrics Sample()
    {
        var tree = Descendants().Append(_rootPid).Distinct().ToArray();
        var cpu = new Dictionary<int, double>();
        double rootMemory = 0, childMemory = 0;
        foreach (var pid in tree)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                cpu[pid] = process.TotalProcessorTime.TotalSeconds;
                var gb = process.WorkingSet64 / 1073741824d;
                if (pid == _rootPid) rootMemory += gb; else childMemory += gb;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        var now = Stopwatch.GetTimestamp();
        var elapsed = _previousTicks == 0 ? 0 : (now - _previousTicks) / (double)Stopwatch.Frequency;
        var cpuPercent = 0d;
        if (_previousCpu is not null && elapsed > 0.05)
        {
            var used = cpu.Sum(item => Math.Max(0, item.Value - (_previousCpu.TryGetValue(item.Key, out var old) ? old : item.Value)));
            cpuPercent = Math.Clamp(used / elapsed / _cores * 100d, 0, 100);
        }
        _previousCpu = cpu; _previousTicks = now;
        return new ProcessMetrics(cpuPercent, rootMemory + childMemory, childMemory);
    }

    private IEnumerable<int> Descendants()
    {
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) yield break;
        var parents = new Dictionary<int, int>();
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32First(snapshot, ref entry))
                do { parents[(int)entry.ProcessId] = (int)entry.ParentProcessId; } while (Process32Next(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        var result = new HashSet<int>();
        var frontier = new Queue<int>(); frontier.Enqueue(_rootPid);
        while (frontier.Count > 0)
        {
            var parent = frontier.Dequeue();
            foreach (var child in parents.Where(item => item.Value == parent && !result.Contains(item.Key)))
                if (result.Add(child.Key)) frontier.Enqueue(child.Key);
        }
        foreach (var pid in result) yield return pid;
    }

    public void Dispose() { }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
}
