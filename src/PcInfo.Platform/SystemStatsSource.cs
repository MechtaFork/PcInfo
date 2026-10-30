using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PcInfo.Core.Overview;

namespace PcInfo.Platform;

/// <summary>
/// Счётчики Windows для «Обзора» - без прав администратора: память (GlobalMemoryStatusEx), диски (PDH PhysicalDisk:
/// % простоя, чтение и запись байт/с; место - по буквам томов этого диска), сеть (байты адаптеров между опросами).
/// Ничего личного: MAC не читается, имя адаптера - как в Windows («Ethernet»).
/// </summary>
public sealed class SystemStatsSource : ISystemStatsSource
{
    private const uint PdhFmtDouble = 0x00000200, PdhMoreData = 0x800007D2;
    private IntPtr _query;
    private IntPtr _idle, _read, _write;
    private bool _ok;
    private readonly Dictionary<string, (long Rx, long Tx)> _net = new();
    private readonly Stopwatch _netClock = new();

    public SystemStatsSource()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
            _ok = PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out _idle) == 0
                & PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\Disk Read Bytes/sec", IntPtr.Zero, out _read) == 0
                & PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\Disk Write Bytes/sec", IntPtr.Zero, out _write) == 0;
            if (_ok) PdhCollectQueryData(_query);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _ok = false;
        }
    }

    public SystemStats Read()
    {
        var mem = MemoryStatus.Read();
        return new SystemStats(mem?.Total, mem?.Free, Disks(), Nets());
    }

    private List<DiskStat> Disks()
    {
        var list = new List<DiskStat>();
        if (!_ok) return list;
        try
        {
            if (PdhCollectQueryData(_query) != 0) return list;
            var idle = Array(_idle);
            var read = Array(_read);
            var write = Array(_write);
            foreach (var (name, idleValue) in idle)
            {
                if (name == "_Total") continue;
                var m = Regex.Match(name, @"^(\d+)\s*(.*)$");
                if (!m.Success) continue;
                var letters = Regex.Matches(m.Groups[2].Value, @"([A-Za-z]):").Select(x => x.Groups[1].Value.ToUpperInvariant()).ToList();
                long? used = null, total = null;
                foreach (var l in letters)
                {
                    try
                    {
                        var d = new DriveInfo(l);
                        if (!d.IsReady) continue;
                        total = (total ?? 0) + d.TotalSize;
                        used = (used ?? 0) + d.TotalSize - d.TotalFreeSpace;
                    }
                    catch { /* том недоступен - без места */ }
                }
                var label = m.Groups[1].Value + (letters.Count > 0 ? " (" + string.Join(" ", letters.Select(x => x + ":")) + ")" : "");
                list.Add(new DiskStat(m.Groups[1].Value, label, idleValue is { } i ? Math.Clamp(100 - i, 0, 100) : null, used, total,
                    read.GetValueOrDefault(name), write.GetValueOrDefault(name)));
            }
        }
        catch { /* счётчики дисков недоступны - «Обзор» без дисков */ }
        return list.OrderBy(d => d.Id.Length).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
    }

    private List<NetStat> Nets()
    {
        var list = new List<NetStat>();
        try
        {
            var seconds = _netClock.IsRunning ? _netClock.Elapsed.TotalSeconds : 0;
            _netClock.Restart();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var st = nic.GetIPStatistics();
                double? rx = null, tx = null;
                if (_net.TryGetValue(nic.Id, out var prev) && seconds > 0.05)
                {
                    rx = Math.Max(0, st.BytesReceived - prev.Rx) / seconds;
                    tx = Math.Max(0, st.BytesSent - prev.Tx) / seconds;
                }
                _net[nic.Id] = (st.BytesReceived, st.BytesSent);
                list.Add(new NetStat(nic.Id, nic.Name, rx, tx, nic.Speed > 0 ? nic.Speed / 8 : null));
            }
        }
        catch { /* сеть недоступна - «Обзор» без сети */ }
        return list;
    }

    private static Dictionary<string, double?> Array(IntPtr counter)
    {
        var result = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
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
                result[name] = status is 0 or 1 && double.IsFinite(value) ? value : null;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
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

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
