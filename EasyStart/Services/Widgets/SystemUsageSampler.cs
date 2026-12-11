using System.Runtime.InteropServices;
using EasyStart.Interop;

namespace EasyStart.Services;

public readonly record struct UsageSample(double? Cpu, double? Gpu, double? Disk);

/// <summary>
/// CPU (GetSystemTimes), GPU and disk use (performance counters, as Task Manager shows them). Each value
/// needs two readings, so the first <see cref="Read"/> returns nulls. Created when the menu opens and
/// disposed when it hides, which closes the counter query.
/// </summary>
public sealed class SystemUsageSampler : IDisposable
{
    private const string GpuPath = @"\GPU Engine(*)\Utilization Percentage";
    private const string DiskPath = @"\PhysicalDisk(_Total)\% Idle Time";

    private readonly object _gate = new();
    private long _idle, _kernel, _user;
    private bool _hasCpu, _primed, _pdhTried, _disposed;
    private IntPtr _query, _gpu, _disk;

    public UsageSample Read()
    {
        lock (_gate)
        {
            if (_disposed) return default;
            double? cpu = null, gpu = null, disk = null;

            if (NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user))
            {
                if (_hasCpu) cpu = CpuPercent(idle - _idle, kernel - _kernel, user - _user);
                (_idle, _kernel, _user, _hasCpu) = (idle, kernel, user, true);
            }

            if (!_pdhTried) OpenCounters();
            if (_query != IntPtr.Zero && NativeMethods.PdhCollectQueryData(_query) == 0)
            {
                if (_primed)
                {
                    if (_gpu != IntPtr.Zero) gpu = GpuPercent(ReadArray(_gpu));
                    if (_disk != IntPtr.Zero && NativeMethods.PdhGetFormattedCounterValue(_disk, NativeMethods.PDH_FMT_DOUBLE, out _, out var v) == 0)
                        disk = Math.Clamp(100 - v.Value, 0, 100);
                }
                _primed = true;
            }
            return new UsageSample(cpu, gpu, disk);
        }
    }

    private void OpenCounters()
    {
        _pdhTried = true;
        if (NativeMethods.PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        // Either counter may be missing (no GPU driver counters, disk counters disabled): show "–" for it.
        if (NativeMethods.PdhAddEnglishCounter(_query, GpuPath, IntPtr.Zero, out _gpu) != 0) _gpu = IntPtr.Zero;
        if (NativeMethods.PdhAddEnglishCounter(_query, DiskPath, IntPtr.Zero, out _disk) != 0) _disk = IntPtr.Zero;
    }

    private static List<(string Name, double Value)> ReadArray(IntPtr counter)
    {
        var result = new List<(string, double)>();
        uint size = 0;
        const uint format = NativeMethods.PDH_FMT_DOUBLE | NativeMethods.PDH_FMT_NOCAP100;
        if (NativeMethods.PdhGetFormattedCounterArray(counter, format, ref size, out _, IntPtr.Zero) != NativeMethods.PDH_MORE_DATA || size == 0)
            return result;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (NativeMethods.PdhGetFormattedCounterArray(counter, format, ref size, out uint count, buf) != 0) return result;
            int stride = Marshal.SizeOf<NativeMethods.PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<NativeMethods.PDH_FMT_COUNTERVALUE_ITEM>(buf + i * stride);
                if (item.FmtValue.CStatus == 0) result.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.FmtValue.Value));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }

    /// <summary>Busy share of the elapsed CPU time. Kernel time includes idle time.</summary>
    public static double CpuPercent(long idleDelta, long kernelDelta, long userDelta)
    {
        long total = kernelDelta + userDelta;
        if (total <= 0) return 0;
        return Math.Clamp(100.0 * (total - idleDelta) / total, 0, 100);
    }

    /// <summary>
    /// Task Manager's GPU figure: the busiest engine, where each engine's use is the sum over processes.
    /// Instances look like "pid_1234_luid_0x0_0xD1B2_phys_0_eng_0_engtype_3D"; the part from "luid_" names the engine.
    /// </summary>
    public static double GpuPercent(IEnumerable<(string Name, double Value)> instances)
    {
        var engines = new Dictionary<string, double>();
        foreach (var (name, value) in instances)
        {
            int i = name.IndexOf("luid_", StringComparison.Ordinal);
            string engine = i >= 0 ? name[i..] : name;
            engines[engine] = engines.GetValueOrDefault(engine) + value;
        }
        return engines.Count == 0 ? 0 : Math.Clamp(engines.Values.Max(), 0, 100);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_query != IntPtr.Zero) NativeMethods.PdhCloseQuery(_query);
            _query = _gpu = _disk = IntPtr.Zero;
        }
    }
}
