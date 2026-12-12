using System.Runtime.InteropServices;
using PcInfo.Core.Overview;

namespace PcInfo.Platform;

/// <summary>
/// Сведения системы для подробностей «Обзора» (этап 12): GetPerformanceInfo (выделено, кэш, пулы ядра, процессы, потоки,
/// дескрипторы), установленная память, время работы, виртуализация, имена видеокарт по LUID (DXGI). Без прав администратора.
/// </summary>
public static class SystemInfo
{
    public sealed record Perf(long Committed, long CommitLimit, long Cached, long Paged, long NonPaged, int Handles, int Processes, int Threads);

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint cb;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation pi, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kb);

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessorFeaturePresent(int feature);

    private const int PF_VIRT_FIRMWARE_ENABLED = 21;

    public static Perf? Performance()
    {
        try
        {
            if (!GetPerformanceInfo(out var p, (uint)Marshal.SizeOf<PerformanceInformation>())) return null;
            var page = (long)p.PageSize.ToUInt64();
            long B(UIntPtr v) => (long)v.ToUInt64() * page;
            return new Perf(B(p.CommitTotal), B(p.CommitLimit), B(p.SystemCache), B(p.KernelPaged), B(p.KernelNonpaged), (int)p.HandleCount, (int)p.ProcessCount, (int)p.ThreadCount);
        }
        catch { return null; }
    }

    public static SystemCounts Counts(Perf? p = null)
    {
        p ??= Performance();
        bool? virt;
        try { virt = IsProcessorFeaturePresent(PF_VIRT_FIRMWARE_ENABLED); }
        catch { virt = null; }
        return new SystemCounts(p?.Processes, p?.Threads, p?.Handles, Environment.TickCount64 / 1000.0, virt);
    }

    public static long? InstalledBytes()
    {
        try { return GetPhysicallyInstalledSystemMemory(out var kb) ? (long)kb * 1024 : null; }
        catch { return null; }
    }

    /// <summary>Имена адаптеров по ключу счётчиков Windows «luid_0x..._0x..._phys_0».</summary>
    public static IReadOnlyDictionary<string, string> GpuNames()
    {
        var res = new Dictionary<string, string>();
        try
        {
            using var f = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            for (uint i = 0; f.EnumAdapters1(i, out var a).Success; i++)
            {
                using (a)
                {
                    var d = a.Description1;
                    res[$"luid_0x{(uint)d.Luid.HighPart:x8}_0x{d.Luid.LowPart:x8}_phys_0"] = d.Description;
                }
            }
        }
        catch { /* нет DXGI - без имён */ }
        return res;
    }
}
