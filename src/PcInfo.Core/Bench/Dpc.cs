namespace PcInfo.Core.Bench;

/// <summary>Одно событие DPC или прерывания из журнала ядра: адрес процедуры драйвера и длительность в микросекундах.</summary>
public readonly record struct DpcEvent(ulong Routine, double Microseconds, bool IsInterrupt);

/// <summary>Драйвер в памяти ядра: начальный адрес и имя файла (ndis.sys).</summary>
public readonly record struct DriverImage(ulong Base, string Name);

/// <summary>Драйвер в итоге: сколько DPC, наибольшая и средняя длительность, сумма (мкс).</summary>
public sealed record DriverDpc(string Driver, int Count, double MaxUs, double MeanUs, double TotalUs);

/// <summary>Итог замера DPC: все события, перцентили, разбивка по длительности (как у LatencyMon) и драйверы-лидеры.</summary>
public sealed record DpcResult(int Count, int Interrupts, double MeanUs, double P99Us, double MaxUs, IReadOnlyList<int> Buckets,
    IReadOnlyList<DriverDpc> Drivers, double Seconds);

/// <summary>Почему DPC не замерены: нет прав администратора, журнал ядра занят другой программой, ошибка Windows.</summary>
public enum DpcUnavailable { NotAdmin, KernelLoggerBusy, Failed }

public sealed class DpcUnavailableException(DpcUnavailable reason, string message) : Exception(message)
{
    public DpcUnavailable Reason { get; } = reason;
}

/// <summary>Замер DPC через ETW (журнал ядра Windows) - только от администратора.</summary>
public interface IDpcSource
{
    DpcResult Measure(double seconds, CancellationToken ct);
}

/// <summary>
/// Разбор DPC (этап 10, ответ Алексея 30.10: «DPC через ETW, от администратора»): какой драйвер сколько держит процессор
/// в отложенных вызовах. Границы разбивки - как у LatencyMon: до 10, 10-50, 50-100, 100-500, 500-1000, больше 1000 мкс.
/// </summary>
public static class DpcStats
{
    public static readonly double[] BucketEdgesUs = { 10, 50, 100, 500, 1000 };

    public const string Unknown = "?";

    /// <summary>Драйвер, в чьей памяти лежит адрес: ближайший снизу по началу (список сортируется здесь же).</summary>
    public static string DriverOf(ulong routine, IReadOnlyList<DriverImage> sortedDrivers)
    {
        int lo = 0, hi = sortedDrivers.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (sortedDrivers[mid].Base <= routine) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found < 0 ? Unknown : sortedDrivers[found].Name;
    }

    public static int Bucket(double us)
    {
        for (var i = 0; i < BucketEdgesUs.Length; i++) if (us < BucketEdgesUs[i]) return i;
        return BucketEdgesUs.Length;
    }

    /// <summary>Итог по событиям: битые длительности (не число, меньше нуля, больше 10 с) отбрасываются.</summary>
    public static DpcResult Aggregate(IEnumerable<DpcEvent> events, IEnumerable<DriverImage> drivers, double seconds, int top = 8)
    {
        var sorted = drivers.Where(d => d.Base != 0).OrderBy(d => d.Base).ToList();
        var dpcs = new List<double>();
        var interrupts = 0;
        var buckets = new int[BucketEdgesUs.Length + 1];
        var by = new Dictionary<string, (int Count, double Max, double Sum)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in events)
        {
            if (!double.IsFinite(e.Microseconds) || e.Microseconds < 0 || e.Microseconds > 1e7) continue;
            if (e.IsInterrupt) { interrupts++; continue; }
            dpcs.Add(e.Microseconds);
            buckets[Bucket(e.Microseconds)]++;
            var name = DriverOf(e.Routine, sorted);
            var cur = by.GetValueOrDefault(name);
            by[name] = (cur.Count + 1, Math.Max(cur.Max, e.Microseconds), cur.Sum + e.Microseconds);
        }
        dpcs.Sort();
        double P(double q) => dpcs.Count == 0 ? 0 : dpcs[Math.Clamp((int)Math.Ceiling(q * dpcs.Count) - 1, 0, dpcs.Count - 1)];
        var list = by.Select(kv => new DriverDpc(kv.Key, kv.Value.Count, kv.Value.Max, kv.Value.Sum / kv.Value.Count, kv.Value.Sum))
            .OrderByDescending(d => d.MaxUs).ThenBy(d => d.Driver, StringComparer.OrdinalIgnoreCase).Take(Math.Max(0, top)).ToList();
        return new DpcResult(dpcs.Count, interrupts, dpcs.Count == 0 ? 0 : dpcs.Average(), P(0.99), dpcs.Count == 0 ? 0 : dpcs[^1], buckets, list, seconds);
    }

    /// <summary>Метрики для истории и таблицы (мс): dpc.mean.ms, dpc.p99.ms, dpc.max.ms, dpc.count.</summary>
    public static Dictionary<string, double> Metrics(DpcResult r) => new()
    {
        ["dpc.mean.ms"] = r.MeanUs / 1000, ["dpc.p99.ms"] = r.P99Us / 1000, ["dpc.max.ms"] = r.MaxUs / 1000, ["dpc.count"] = r.Count,
    };
}
