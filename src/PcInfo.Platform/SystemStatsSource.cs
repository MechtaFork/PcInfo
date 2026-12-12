using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using PcInfo.Core.Overview;
using PcInfo.Core.Tasks;

namespace PcInfo.Platform;

/// <summary>
/// Счётчики Windows для «Обзора» - без прав администратора: память (GlobalMemoryStatusEx), диски (PDH PhysicalDisk:
/// % простоя, чтение и запись байт/с; место - по буквам томов этого диска), сеть (байты адаптеров между опросами).
/// Ничего личного: MAC не читается, имя адаптера - как в Windows («Ethernet»).
/// </summary>
public sealed class SystemStatsSource : ISystemStatsSource
{
    private const string Idle = @"\PhysicalDisk(*)\% Idle Time", Read_ = @"\PhysicalDisk(*)\Disk Read Bytes/sec",
        Write = @"\PhysicalDisk(*)\Disk Write Bytes/sec", Resp = @"\PhysicalDisk(*)\Avg. Disk sec/Transfer",
        Modified = @"\Memory\Modified Page List Bytes", FreeZero = @"\Memory\Free & Zero Page List Bytes",
        StandbyCore = @"\Memory\Standby Cache Core Bytes", StandbyNormal = @"\Memory\Standby Cache Normal Priority Bytes",
        StandbyReserve = @"\Memory\Standby Cache Reserve Bytes", Engine = @"\GPU Engine(*)\Utilization Percentage",
        Dedicated = @"\GPU Adapter Memory(*)\Dedicated Usage", Shared = @"\GPU Adapter Memory(*)\Shared Usage";
    private readonly Pdh _pdh = new(Idle, Read_, Write, Resp, Modified, FreeZero, StandbyCore, StandbyNormal, StandbyReserve, Engine, Dedicated, Shared);
    private readonly Dictionary<string, (long Rx, long Tx)> _net = new();
    private readonly Stopwatch _netClock = new();
    private IReadOnlyDictionary<string, string>? _gpuNames;

    public SystemStats Read()
    {
        var mem = MemoryStatus.Read();
        var collected = false;
        try { collected = _pdh.Collect(); }
        catch { /* счётчики недоступны - без дисков и подробностей */ }
        var disks = collected ? Disks() : new List<DiskStat>();
        return new SystemStats(mem?.Total, mem?.Free, disks, Nets()) { Extra = collected ? Extra(mem) : PerfExtra.Empty with { Counts = SystemInfo.Counts() } };
    }

    private PerfExtra Extra((long Total, long Free)? mem)
    {
        try
        {
            var perf = SystemInfo.Performance();
            long? L(double? v) => v is { } x && x >= 0 ? (long)x : null;
            var standby = L(_pdh.Single(StandbyCore)) + L(_pdh.Single(StandbyNormal)) + L(_pdh.Single(StandbyReserve));
            var md = new MemoryDetail(mem?.Total, mem?.Free, perf?.Committed, perf?.CommitLimit, perf?.Cached, perf?.Paged, perf?.NonPaged,
                L(_pdh.Single(Modified)), standby, L(_pdh.Single(FreeZero)), SystemInfo.InstalledBytes(), null);
            var engines = _pdh.Values(Engine).Select(kv => TaskMath.ParseEngine(kv.Key, kv.Value)).Where(e => e is not null).Select(e => e!).ToList();
            var ded = _pdh.Values(Dedicated);
            var sh = _pdh.Values(Shared);
            var gm = ded.Keys.Union(sh.Keys).Select(k => new GpuAdapterMemory(k.ToLowerInvariant(), (long)ded.GetValueOrDefault(k), (long)sh.GetValueOrDefault(k))).ToList();
            var resp = new Dictionary<string, double>();
            foreach (var (name, v) in _pdh.Values(Resp))
                if (Regex.Match(name, @"^(\d+)") is { Success: true } m) resp[m.Groups[1].Value] = v * 1000;
            return new PerfExtra(md, SystemInfo.Counts(perf), engines, gm, _gpuNames ??= SystemInfo.GpuNames(), resp, Addresses());
        }
        catch { return PerfExtra.Empty; }
    }

    private static Dictionary<string, string> Addresses()
    {
        var res = new Dictionary<string, string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var list = nic.GetIPProperties().UnicastAddresses.Select(a => a.Address)
                    .Where(a => !System.Net.IPAddress.IsLoopback(a)).OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
                    .Select(a => a.ToString()).ToList();
                if (list.Count > 0) res[nic.Id] = string.Join(", ", list);
            }
        }
        catch { /* сеть недоступна - без адресов */ }
        return res;
    }

    private List<DiskStat> Disks()
    {
        var list = new List<DiskStat>();
        if (!_pdh.Ok) return list;
        try
        {
            var idle = _pdh.Values(Idle);
            var read = _pdh.Values(Read_);
            var write = _pdh.Values(Write);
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
                list.Add(new DiskStat(m.Groups[1].Value, label, Math.Clamp(100 - idleValue, 0, 100), used, total,
                    read.TryGetValue(name, out var r) ? r : null, write.TryGetValue(name, out var w) ? w : null));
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

    public void Dispose() => _pdh.Dispose();
}
