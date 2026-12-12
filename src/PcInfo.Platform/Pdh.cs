using System.Runtime.InteropServices;

namespace PcInfo.Platform;

/// <summary>Счётчики Windows (PDH): запрос, английские имена счётчиков, значения по экземплярам. Без прав администратора.</summary>
internal sealed class Pdh : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200, PdhFmtLarge = 0x00000400, PdhMoreData = 0x800007D2;
    private IntPtr _query;
    private readonly Dictionary<string, IntPtr> _counters = new(StringComparer.Ordinal);

    public Pdh(params string[] paths)
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
            foreach (var p in paths)
                if (PdhAddEnglishCounterW(_query, p, IntPtr.Zero, out var c) == 0) _counters[p] = c;
            PdhCollectQueryData(_query);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _query = IntPtr.Zero;
        }
    }

    public bool Ok => _query != IntPtr.Zero && _counters.Count > 0;

    public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

    /// <summary>Значения счётчика по экземплярам (имя экземпляра -> число); нет счётчика - пусто.</summary>
    public Dictionary<string, double> Values(string path)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!_counters.TryGetValue(path, out var counter)) return result;
        uint size = 0, count = 0;
        var r = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref count, IntPtr.Zero);
        if (r != PdhMoreData || size == 0) return result;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref count, buf) != 0) return result;
            var itemSize = IntPtr.Size + 16; // szName + PDH_FMT_COUNTERVALUE (CStatus, выравнивание, double)
            for (var i = 0; i < count; i++)
            {
                var item = buf + i * itemSize;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                var status = (uint)Marshal.ReadInt32(item + IntPtr.Size);
                var value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + IntPtr.Size + 8));
                if (status is 0 or 1 && double.IsFinite(value))
                    result[name] = result.TryGetValue(name, out var old) ? old + value : value; // одноимённые экземпляры - сумма
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }

    /// <summary>Счётчик без экземпляров (\Memory\...): одно число или null.</summary>
    public double? Single(string path)
    {
        if (!_counters.TryGetValue(path, out var counter)) return null;
        if (PdhGetFormattedCounterValue(counter, PdhFmtLarge, out _, out var v) != 0) return null;
        return v.CStatus is 0 or 1 ? v.Large : null;
    }

    public void Dispose()
    {
        if (_query == IntPtr.Zero) return;
        try { PdhCloseQuery(_query); } catch { /* закрытие не должно ронять выход */ }
        _query = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FmtLarge
    {
        public uint CStatus;
        public long Large;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtLarge value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
