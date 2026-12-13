using System.Runtime.InteropServices;

namespace PcInfo.Platform;

/// <summary>
/// Средняя частота процессора так, как её считает Диспетчер задач: базовая частота («Processor Frequency»)
/// × «% Processor Performance» / 100 (счётчики PDH «Processor Information(_Total)»). Работает без прав
/// администратора. Счётчик производительности - разностный: первое чтение пустое (null), дальше раз в опрос.
/// </summary>
public sealed class WindowsCpuClock : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private IntPtr _query;
    private IntPtr _perf;
    private IntPtr _freq;
    private bool _ok;

    public WindowsCpuClock()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
            if (PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _perf) != 0) return;
            if (PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out _freq) != 0) return;
            _ok = PdhCollectQueryData(_query) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _ok = false;
        }
    }

    /// <summary>МГц или null (счётчиков нет, первое чтение, ошибка).</summary>
    public double? ReadMhz()
    {
        if (!_ok) return null;
        try
        {
            if (PdhCollectQueryData(_query) != 0) return null;
            var perf = Value(_perf);
            var freq = Value(_freq);
            if (perf is not { } p || freq is not { } f || p <= 0 || f <= 0) return null;
            var mhz = f * p / 100.0;
            return double.IsFinite(mhz) && mhz < 20000 ? mhz : null;
        }
        catch
        {
            return null;
        }
    }

    private static double? Value(IntPtr counter)
    {
        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out var v) != 0) return null;
        return v.CStatus is 0 or 1 ? v.DoubleValue : null; // PDH_CSTATUS_VALID_DATA / NEW_DATA
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { /* закрытие не должно ронять выход */ }
            _query = IntPtr.Zero;
        }
        _ok = false;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
