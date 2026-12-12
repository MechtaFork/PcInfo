using PcInfo.Core.Sensors;

namespace PcInfo.Core.Overview;

public enum OverviewKind { Cpu, Memory, Disk, Gpu, Network }

/// <summary>Физический диск: активность (% времени работы, как в Диспетчере задач), место на его томах, скорость.</summary>
public sealed record DiskStat(string Id, string Name, double? ActivePercent, long? UsedBytes, long? TotalBytes, double? ReadBps, double? WriteBps);

/// <summary>Сетевой адаптер: приём и передача байт/с, скорость канала (байт/с).</summary>
public sealed record NetStat(string Id, string Name, double? RxBps, double? TxBps, long? LinkBps);

/// <summary>То, чего нет у библиотеки датчиков: память системы, диски, сеть (счётчики Windows, без прав).</summary>
public sealed record SystemStats(long? MemTotal, long? MemFree, IReadOnlyList<DiskStat> Disks, IReadOnlyList<NetStat> Nets)
{
    public static readonly SystemStats Empty = new(null, null, Array.Empty<DiskStat>(), Array.Empty<NetStat>());

    /// <summary>Подробности как в Диспетчере задач (этап 12): части памяти, движки видеокарты, отклик дисков, адреса.</summary>
    public PerfExtra? Extra { get; init; }
}

public interface ISystemStatsSource : IDisposable
{
    SystemStats Read();
}

/// <summary>Нет счётчиков Windows (тесты, кадры без них): пустые сведения.</summary>
public sealed class NoSystemStats : ISystemStatsSource
{
    public SystemStats Read() => SystemStats.Empty;
    public void Dispose() { }
}

/// <summary>
/// Строка «Обзора» (как «Производительность» Диспетчера задач, Алексей 25.10): загрузка %, температура, частота,
/// занято / всего, приём / передача. null - «нет данных», а не ноль.
/// </summary>
public sealed record OverviewItem(string Id, OverviewKind Kind, string Title, string? Model, double? Percent, double? TempC,
    double? ClockMhz, long? Used, long? Total, double? InBps, double? OutBps)
{
    /// <summary>Что рисует график: загрузка %, у сети - приём + передача, байт/с.</summary>
    public double? ChartValue => Kind == OverviewKind.Network ? (InBps is null && OutBps is null ? null : (InBps ?? 0) + (OutBps ?? 0)) : Percent;
}

/// <summary>Сборка «Обзора» из кадра датчиков и счётчиков Windows. Чистая функция - законы на случайных входах.</summary>
public static class OverviewBuilder
{
    public const string CpuId = "ov/cpu", MemoryId = "ov/mem";

    public static IReadOnlyList<OverviewItem> Build(SystemStats? stats, IReadOnlyList<SensorReading>? sensors, Lang lang)
    {
        stats ??= SystemStats.Empty;
        sensors ??= Array.Empty<SensorReading>();
        var list = new List<OverviewItem> { Cpu(sensors, lang), Memory(stats, sensors, lang) };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in stats.Disks.Where(d => d is not null && !string.IsNullOrEmpty(d.Id)))
        {
            if (!seen.Add("ov/disk/" + d.Id)) continue;
            var (used, total) = Space(d.UsedBytes, d.TotalBytes);
            list.Add(new OverviewItem("ov/disk/" + d.Id, OverviewKind.Disk, Strings.F("Ov.Disk", lang, d.Name), null,
                Pct(d.ActivePercent), null, null, used, total, Rate(d.ReadBps), Rate(d.WriteBps)));
        }

        foreach (var g in sensors.Where(r => r is not null && r.DeviceKind == DeviceKind.Gpu).GroupBy(r => r.Device))
        {
            double? Pick(SensorKind kind, params string[] names) =>
                names.Select(n => g.FirstOrDefault(r => r.Kind == kind && string.Equals(r.Name, n, StringComparison.OrdinalIgnoreCase))?.Value)
                     .FirstOrDefault(v => v is not null);
            var usedMb = Pick(SensorKind.Data, "GPU Memory Used", "D3D Dedicated Memory Used");
            var totalMb = Pick(SensorKind.Data, "GPU Memory Total", "D3D Dedicated Memory Total");
            var (used, total) = Space(Mb(usedMb), Mb(totalMb));
            var id = "ov/gpu/" + g.Key;
            if (!seen.Add(id)) continue;
            list.Add(new OverviewItem(id, OverviewKind.Gpu, Strings.T("Ov.Gpu", lang), g.Key,
                Pct(Pick(SensorKind.Load, "GPU Core", "D3D 3D")), Temp(Pick(SensorKind.Temperature, "GPU Core", "GPU Hot Spot")),
                Positive(Pick(SensorKind.Clock, "GPU Core")), used, total, null, null));
        }

        foreach (var n in stats.Nets.Where(n => n is not null && !string.IsNullOrEmpty(n.Id)))
        {
            var id = "ov/net/" + n.Id;
            if (!seen.Add(id)) continue;
            var rx = Rate(n.RxBps);
            var tx = Rate(n.TxBps);
            double? pct = n.LinkBps is > 0 && (rx is not null || tx is not null) ? Math.Clamp(((rx ?? 0) + (tx ?? 0)) / n.LinkBps.Value * 100, 0, 100) : null;
            list.Add(new OverviewItem(id, OverviewKind.Network, Strings.F("Ov.Net", lang, n.Name), null, pct, null, null, null, null, rx, tx));
        }
        return list;
    }

    private static OverviewItem Cpu(IReadOnlyList<SensorReading> sensors, Lang lang)
    {
        var cpu = sensors.Where(r => r is not null && r.DeviceKind == DeviceKind.Cpu).ToList();
        var model = cpu.FirstOrDefault()?.Device;
        var total = cpu.FirstOrDefault(r => r.Kind == SensorKind.Load && r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))?.Value;
        if (total is null)
        {
            var cores = cpu.Where(r => r.Kind == SensorKind.Load && r.Value is not null).Select(r => r.Value!.Value).ToList();
            if (cores.Count > 0) total = cores.Average();
        }
        double? temp = null;
        foreach (var key in new[] { "Tctl", "Package", "Core Max", "Core Average" })
        {
            temp = cpu.FirstOrDefault(r => r.Kind == SensorKind.Temperature && r.Value is not null && r.Name.Contains(key, StringComparison.OrdinalIgnoreCase))?.Value;
            if (temp is not null) break;
        }
        temp ??= cpu.Where(r => r.Kind == SensorKind.Temperature && r.Value is > 0).Select(r => r.Value).Max();
        var clocks = cpu.Where(r => r.Kind == SensorKind.Clock && r.Value is > 0).ToList();
        var windows = clocks.FirstOrDefault(r => r.Id == SensorFrame.WindowsCpuClockId)?.Value;
        // Средняя частота ядер (не «Bus Speed»); без прав - частота от Windows.
        var cores2 = clocks.Where(r => r.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).Select(r => r.Value!.Value).ToList();
        double? clock = windows ?? (cores2.Count > 0 ? cores2.Average() : null);
        return new OverviewItem(CpuId, OverviewKind.Cpu, Strings.T("Ov.Cpu", lang), model, Pct(total), Temp(temp), Positive(clock), null, null, null, null);
    }

    private static OverviewItem Memory(SystemStats s, IReadOnlyList<SensorReading> sensors, Lang lang)
    {
        var (used, total) = Space(s.MemTotal is { } t && s.MemFree is { } f ? t - f : null, s.MemTotal);
        double? pct = used is { } u && total is { } tt ? (double)u / tt * 100 : null;
        // Счётчиков Windows нет - занятость от библиотеки (только оперативная, не виртуальная).
        pct ??= sensors.FirstOrDefault(r => r is not null && r.DeviceKind == DeviceKind.Memory && r.Kind == SensorKind.Load
            && !r.Device.Contains("virtual", StringComparison.OrdinalIgnoreCase))?.Value;
        return new OverviewItem(MemoryId, OverviewKind.Memory, Strings.T("Ov.Memory", lang), null, Pct(pct), null, null, used, total, null, null);
    }

    /// <summary>Занято и всего: оба в пределах (0 &lt;= занято &lt;= всего), иначе пары нет.</summary>
    public static (long? Used, long? Total) Space(long? used, long? total) =>
        total is > 0 && used is >= 0 && used <= total ? (used, total) : (null, total is > 0 ? total : null);

    private static long? Mb(double? mb) => mb is { } v && double.IsFinite(v) && v >= 0 && v < 1e9 ? (long)Math.Round(v * 1024 * 1024) : null;

    public static double? Pct(double? v) => v is { } x && double.IsFinite(x) && x >= 0 ? Math.Min(x, 100) : null;
    private static double? Temp(double? v) => v is { } x && double.IsFinite(x) && x > 0 && x < 200 ? x : null;
    private static double? Positive(double? v) => v is { } x && double.IsFinite(x) && x > 0 ? x : null;
    private static double? Rate(double? v) => v is { } x && double.IsFinite(x) && x >= 0 ? x : null;

    /// <summary>Доля «занято» для полосы (0..1) или null.</summary>
    public static double? UsedFraction(OverviewItem i) => i.Used is { } u && i.Total is > 0 ? Math.Clamp((double)u / i.Total.Value, 0, 1) : null;
}
