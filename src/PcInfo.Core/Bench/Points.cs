namespace PcInfo.Core.Bench;

/// <summary>Баллы частей и общий (сумма частей, как у AnTuTu). Часть null - не измерена.</summary>
public sealed record PointParts(double? Cpu, double? Memory, double? Disk, double? Gpu)
{
    public double Total => (Cpu ?? 0) + (Memory ?? 0) + (Disk ?? 0) + (Gpu ?? 0);
    public bool Any => Cpu is not null || Memory is not null || Disk is not null || Gpu is not null;
}

/// <summary>
/// Абсолютные баллы (этап 10, Алексей 30.10: «оценка странная», баллы ~1000 от своего же ПК -> как AnTuTu).
/// Балл теста = объём работы за секунду в естественных единицах (млн операций, МБ, кадры × мегапиксели...) × постоянный
/// вес сложности. Веса заданы раз и навсегда и от ПК не зависят: другой ПК получает сравнимые числа, вдвое быстрее -
/// вдвое больше баллов (закон монотонности). Часть - сумма своих тестов, общий балл - сумма частей.
/// Баллы выводятся из сырых метрик истории (<see cref="Derive"/>), поэтому и старые прогоны получают их задним числом.
/// </summary>
public static class Points
{
    /// <summary>
    /// Тесты счёта процессора: эталон скорости в коде (<see cref="CpuScore.Tests"/>, единиц в секунду) и вес -
    /// баллов за единицу работы в секунду (млн целых операций, млрд умножений-сложений, МБ, млн элементов).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (double Unit, double Weight)> CpuWeights = new Dictionary<string, (double, double)>
    {
        ["int"] = (1e6, 10),      // млн целочисленных операций в секунду × 10
        ["float"] = (1e9, 500),   // млрд умножений-сложений в секунду × 500
        ["deflate"] = (1e6, 20),  // МБ/с сжатия × 20
        ["aes"] = (1e6, 5),       // МБ/с шифрования × 5
        ["sha256"] = (1e6, 2),    // МБ/с хэша × 2
        ["sort"] = (1e6, 200),    // млн элементов в секунду × 200
    };

    /// <summary>Трассировка лучей: баллов за миллион сэмплов (лучей с отскоками) в секунду.</summary>
    public const double RayCpuWeight = 2000, RayGpuWeight = 4;

    /// <summary>Память: за ГБ/с чтения, записи, копирования ОЗУ; за ГБ/с чтения кэшей; задержка - 1e6 / нс.</summary>
    public const double RamGBps = 1000, CacheGBps = 50, LatencyNs = 1_000_000;

    /// <summary>Диск: за МБ/с последовательно, 4K с очередью 1 и с очередью 32.</summary>
    public const double DiskSeqMBps = 10, DiskRndMBps = 100, DiskQ32MBps = 20;

    /// <summary>Видеокарта: сцена - кадры в секунду × мегапиксели кадра × вес сложности сцены.</summary>
    public static readonly IReadOnlyDictionary<string, double> SceneWeights = new Dictionary<string, double>
    {
        ["city"] = 40, ["cubes"] = 25, ["particles"] = 30,
    };

    /// <summary>Разрешения сцен реального времени: ключ, ширина, высота.</summary>
    public static readonly IReadOnlyList<(string Key, int Width, int Height)> Resolutions = new[] { ("1080", 1920, 1080), ("1440", 2560, 1440) };

    /// <summary>Вычисления видеокарты: за ГФлопс FP32, FP64 и за ГБ/с памяти.</summary>
    public const double GpuFp32 = 1, GpuFp64 = 20, GpuMemGBps = 50;

    private static double? Get(IReadOnlyDictionary<string, double> m, string k) =>
        m.TryGetValue(k, out var v) && double.IsFinite(v) && v > 0 ? v : null;

    private static double? Sum(IEnumerable<double?> v)
    {
        double s = 0;
        var any = false;
        foreach (var x in v) if (x is { } y) { s += y; any = true; }
        return any ? s : null;
    }

    /// <summary>Балл одного теста счёта по относительному баллу (1000 = эталон скорости).</summary>
    public static double? CpuTest(string id, double relative)
    {
        var t = CpuScore.Tests.FirstOrDefault(x => x.Id == id);
        if (t is null || !CpuWeights.TryGetValue(id, out var w) || !double.IsFinite(relative) || relative <= 0) return null;
        return relative / 1000 * t.ReferencePerSecond / w.Unit * w.Weight;
    }

    /// <summary>
    /// Дописать к метрикам баллы «pts.*»: тесты процессора (pts.int.1 / pts.int.n), части (pts.cpu, pts.mem, pts.disk,
    /// pts.gpu) и общий (pts.total). Исходные метрики не меняются; чего нет в метриках - того нет и в баллах.
    /// </summary>
    public static Dictionary<string, double> Derive(IReadOnlyDictionary<string, double> m)
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (k, v) in m) d[k] = v;

        var single = new List<double?>();
        var multi = new List<double?>();
        foreach (var id in CpuWeights.Keys)
        {
            double? s = Get(m, "score." + id + ".1") is { } a ? CpuTest(id, a) : null;
            double? n = Get(m, "score." + id + ".n") is { } b ? CpuTest(id, b) : null;
            if (s is { } x) d["pts." + id + ".1"] = x;
            if (n is { } y) d["pts." + id + ".n"] = y;
            single.Add(s);
            multi.Add(n);
        }
        if (Sum(single) is { } s1) d["pts.cpu.1"] = s1;
        if (Sum(multi) is { } sn) d["pts.cpu.n"] = sn;
        if (Get(m, "rt.cpu.msps") is { } rc) d["pts.rt.cpu"] = rc * RayCpuWeight;
        if (Sum(new[] { Opt(d, "pts.cpu.1"), Opt(d, "pts.cpu.n"), Opt(d, "pts.rt.cpu") }) is { } cpu) d["pts.cpu"] = cpu;

        var mem = Sum(new[]
        {
            Get(m, "mem.ram.read") / 1e9 * RamGBps, Get(m, "mem.ram.write") / 1e9 * RamGBps, Get(m, "mem.ram.copy") / 1e9 * RamGBps,
            Get(m, "mem.ram.latency") is { } ns ? LatencyNs / ns : null,
            Get(m, "mem.l1.read") / 1e9 * CacheGBps, Get(m, "mem.l2.read") / 1e9 * CacheGBps, Get(m, "mem.l3.read") / 1e9 * CacheGBps,
        });
        if (mem is { } mm) d["pts.mem"] = mm;

        var disk = Sum(new[]
        {
            Get(m, "disk.seq.read") / 1e6 * DiskSeqMBps, Get(m, "disk.seq.write") / 1e6 * DiskSeqMBps,
            Get(m, "disk.rnd.read") / 1e6 * DiskRndMBps, Get(m, "disk.rnd.write") / 1e6 * DiskRndMBps,
            Get(m, "disk.rnd.q32.read") / 1e6 * DiskQ32MBps, Get(m, "disk.rnd.q32.write") / 1e6 * DiskQ32MBps,
        });
        if (disk is { } dd) d["pts.disk"] = dd;

        var gpu = new List<double?>();
        foreach (var (scene, w) in SceneWeights)
            foreach (var (res, width, height) in Resolutions)
                if (Get(m, $"gpu.{scene}.{res}.fps") is { } fps)
                {
                    var p = fps * width * height / 1e6 * w;
                    d[$"pts.{scene}.{res}"] = p;
                    gpu.Add(p);
                }
        gpu.Add(Get(m, "gpu.fp32") * GpuFp32);
        gpu.Add(Get(m, "gpu.fp64") * GpuFp64);
        gpu.Add(Get(m, "gpu.mem") * GpuMemGBps);
        if (Get(m, "rt.gpu.msps") is { } rg) { d["pts.rt.gpu"] = rg * RayGpuWeight; gpu.Add(rg * RayGpuWeight); }
        if (Sum(gpu) is { } g) d["pts.gpu"] = g;

        var parts = PartsOf(d);
        if (parts.Any) d["pts.total"] = parts.Total;
        return d;
    }

    private static double? Opt(IReadOnlyDictionary<string, double> d, string k) => d.TryGetValue(k, out var v) ? v : null;

    /// <summary>Части из метрик, где уже есть «pts.*» (после <see cref="Derive"/>).</summary>
    public static PointParts PartsOf(IReadOnlyDictionary<string, double> d) =>
        new(Opt(d, "pts.cpu"), Opt(d, "pts.mem"), Opt(d, "pts.disk"), Opt(d, "pts.gpu"));
}
