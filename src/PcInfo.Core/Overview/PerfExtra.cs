using PcInfo.Core.Hardware;
using PcInfo.Core.Tasks;

namespace PcInfo.Core.Overview;

/// <summary>Память системы подробно, как вкладка «Память» Диспетчера задач (байт; не узнать - null).</summary>
public sealed record MemoryDetail(long? Total, long? Available, long? Committed, long? CommitLimit, long? Cached, long? PagedPool,
    long? NonPagedPool, long? Modified, long? Standby, long? Free, long? Installed, long? Compressed);

/// <summary>Счётчики системы для вкладки «ЦП»: процессы, потоки, дескрипторы, время работы, виртуализация.</summary>
public sealed record SystemCounts(int? Processes, int? Threads, int? Handles, double? UptimeSeconds, bool? Virtualization);

/// <summary>
/// Подробности «Обзора» сверх графиков (этап 12, Алексей 04.11: «как в оригинальном»): память по частям, счётчики системы,
/// движки и память видеокарты, время отклика дисков, адреса сети. Чего не узнали - пусто.
/// </summary>
public sealed record PerfExtra(MemoryDetail? Memory, SystemCounts? Counts, IReadOnlyList<GpuEngineSample> Engines, IReadOnlyList<GpuAdapterMemory> GpuMemory,
    IReadOnlyDictionary<string, string> GpuNames, IReadOnlyDictionary<string, double> DiskResponseMs, IReadOnlyDictionary<string, string> NetAddresses)
{
    public static readonly PerfExtra Empty = new(null, null, Array.Empty<GpuEngineSample>(), Array.Empty<GpuAdapterMemory>(),
        new Dictionary<string, string>(), new Dictionary<string, double>(), new Dictionary<string, string>());
}

/// <summary>Полоса «Структура памяти»: используется / изменено / ожидание / свободно (сумма = всего).</summary>
public sealed record MemoryParts(long InUse, long Modified, long Standby, long Free)
{
    public long Total => InUse + Modified + Standby + Free;
}

/// <summary>Сборка подробностей «Обзора». Чистые функции: законы на случайных и противоречивых входах.</summary>
public static class PerfDetails
{
    /// <summary>
    /// Части памяти как у Диспетчера задач: доступно = ожидание + свободно, изменено - из занятого, используется - остальное.
    /// Счётчики Windows снимаются не одновременно и могут противоречить друг другу - части всё равно не меньше нуля и в
    /// сумме дают ровно «всего». Нет всего или доступного - null.
    /// </summary>
    public static MemoryParts? Parts(MemoryDetail? m)
    {
        if (m?.Total is not > 0 || m.Available is not { } a0) return null;
        var total = m.Total.Value;
        var avail = Math.Clamp(a0, 0, total);
        var free = Math.Clamp(m.Free ?? 0, 0, avail);
        var standby = avail - free;
        var modified = Math.Clamp(m.Modified ?? 0, 0, total - avail);
        return new MemoryParts(total - avail - modified, modified, standby, free);
    }

    /// <summary>Зарезервировано аппаратно: установлено минус видно Windows (не меньше нуля).</summary>
    public static long? Reserved(MemoryDetail? m) =>
        m?.Installed is > 0 && m.Total is > 0 ? Math.Max(0, m.Installed.Value - m.Total.Value) : null;

    /// <summary>Адаптер видеокарты для строки «Обзора»: по имени (DXGI и библиотека датчиков пишут по-разному), а одна на одну - сразу.</summary>
    public static string? AdapterFor(string? model, PerfExtra x)
    {
        var adapters = x.Engines.Select(e => e.Adapter).Concat(x.GpuMemory.Select(g => g.Adapter)).Distinct().ToList();
        if (model is { Length: > 0 })
            foreach (var a in adapters)
                if (x.GpuNames.TryGetValue(a, out var name) && (name.Contains(model, StringComparison.OrdinalIgnoreCase) || model.Contains(name, StringComparison.OrdinalIgnoreCase)))
                    return a;
        // имена не сошлись: адаптер с выделенной памятью, если он один (встроенная видеокарта её почти не имеет)
        var real = x.GpuMemory.Where(g => g.Dedicated > 0).Select(g => g.Adapter).Distinct().ToList();
        if (real.Count == 1) return real[0];
        return adapters.Count == 1 ? adapters[0] : null;
    }

    /// <summary>Движки видеокарты по порядку Диспетчера задач: 3D, Copy, Video Encode, Video Decode, потом остальные.</summary>
    public static List<(string Type, double Percent)> Engines(string adapter, PerfExtra x)
    {
        var order = new[] { "3D", "Copy", "VideoEncode", "VideoDecode" };
        var types = TaskMath.EngineTypes(x.Engines.Where(e => e.Adapter == adapter));
        var list = types.Select(kv => (Type: kv.Key.Type, Percent: kv.Value)).ToList();
        foreach (var o in order)
            if (!list.Any(e => e.Type.Equals(o, StringComparison.OrdinalIgnoreCase))) list.Add((o, 0));
        return list.OrderBy(e => Array.FindIndex(order, o => o.Equals(e.Type, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : 99)
            .ThenBy(e => e.Type, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Подпись движка по-человечески.</summary>
    public static string EngineName(string type, Lang lang) => type.ToLowerInvariant() switch
    {
        "3d" => "3D",
        "copy" => lang == Lang.Ru ? "Копирование" : "Copy",
        "videoencode" => lang == Lang.Ru ? "Кодирование видео" : "Video Encode",
        "videodecode" => lang == Lang.Ru ? "Декодирование видео" : "Video Decode",
        "compute_0" or "compute_1" or "compute" => lang == Lang.Ru ? "Вычисления" : "Compute",
        _ => type,
    };

    /// <summary>Время работы как у Диспетчера задач: д:чч:мм:сс.</summary>
    public static string Uptime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds / 2)));
        return $"{(int)t.TotalDays}:{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    /// <summary>Строки подробностей по виду устройства (добавляются к основным: загрузка, температура, занято).</summary>
    public static List<InfoRow> Rows(OverviewItem i, PerfExtra? x, HardwareSnapshot? hw, Lang lang)
    {
        x ??= PerfExtra.Empty;
        string T(string k) => Strings.T(k, lang);
        var rows = new List<InfoRow>();
        switch (i.Kind)
        {
            case OverviewKind.Cpu:
                var cpu = hw?.Cpus.FirstOrDefault();
                if (cpu?.MaxClockMhz is { } mhz) rows.Add(new(T("Ov.BaseSpeed"), Units.Mhz(mhz, lang)));
                if (hw is { Cpus.Length: > 0 }) rows.Add(new(T("Ov.Sockets"), hw.Cpus.Length.ToString()));
                if (cpu?.Cores is { } cores) rows.Add(new(T("Ov.Cores"), cores.ToString()));
                if (cpu?.Threads is { } th) rows.Add(new(T("Ov.Logical"), th.ToString()));
                if (cpu?.L2CacheKb is { } l2) rows.Add(new(T("Ov.L2"), Units.Bytes(l2 * 1024, lang)));
                if (cpu?.L3CacheKb is { } l3) rows.Add(new(T("Ov.L3"), Units.Bytes(l3 * 1024, lang)));
                if (x.Counts?.Virtualization is { } v) rows.Add(new(T("Ov.Virt"), T(v ? "Ov.On" : "Ov.Off")));
                if (x.Counts?.Processes is { } p) rows.Add(new(T("Ov.Processes"), Units.Number(p, 0, lang)));
                if (x.Counts?.Threads is { } t) rows.Add(new(T("Ov.Threads"), Units.Number(t, 0, lang)));
                if (x.Counts?.Handles is { } h) rows.Add(new(T("Ov.Handles"), Units.Number(h, 0, lang)));
                if (x.Counts?.UptimeSeconds is { } up) rows.Add(new(T("Ov.Uptime"), Uptime(up)));
                break;
            case OverviewKind.Memory:
                var m = x.Memory;
                if (m?.Total is { } tot && m.Available is { } av)
                {
                    var inUse = Math.Clamp(tot - av, 0, tot);
                    rows.Add(new(T("Ov.InUse"), Units.Bytes(inUse, lang) + (m.Compressed is > 0 ? " (" + Strings.F("Ov.Compressed", lang, Units.Bytes(m.Compressed.Value, lang)) + ")" : "")));
                    rows.Add(new(T("Ov.Available"), Units.Bytes(Math.Clamp(av, 0, tot), lang)));
                }
                if (m?.Committed is { } c && m.CommitLimit is { } cl) rows.Add(new(T("Ov.Committed"), Units.Bytes(c, lang) + " / " + Units.Bytes(cl, lang)));
                if (m?.Cached is { } ca) rows.Add(new(T("Ov.Cached"), Units.Bytes(ca, lang)));
                if (m?.PagedPool is { } pp) rows.Add(new(T("Ov.PagedPool"), Units.Bytes(pp, lang)));
                if (m?.NonPagedPool is { } np) rows.Add(new(T("Ov.NonPagedPool"), Units.Bytes(np, lang)));
                var mods = hw?.Memory.Modules ?? Array.Empty<MemoryModule>();
                if (mods.Select(mm => mm.ConfiguredMts ?? mm.SpeedMts).FirstOrDefault(s => s is > 0) is { } speed) rows.Add(new(T("Ov.Speed"), Strings.F("Ov.Mts", lang, speed)));
                if (mods.Count > 0) rows.Add(new(T("Ov.Slots"), hw!.Memory.TotalSlots is > 0 ? Strings.F("Ov.SlotsOf", lang, mods.Count, hw.Memory.TotalSlots!.Value) : mods.Count.ToString()));
                if (mods.Select(mm => mm.FormFactor).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f)) is { } ff) rows.Add(new(T("Ov.FormFactor"), ff));
                if (Reserved(m) is > 0 and var rs) rows.Add(new(T("Ov.Reserved"), Units.Bytes(rs, lang)));
                break;
            case OverviewKind.Gpu:
                if (AdapterFor(i.Model, x) is { } a)
                {
                    foreach (var (type, pct) in Engines(a, x).Take(4)) rows.Add(new(EngineName(type, lang), Units.Number(pct, 0, lang) + " %"));
                    if (x.GpuMemory.FirstOrDefault(g => g.Adapter == a) is { } gm)
                    {
                        rows.Add(new(T("Ov.GpuDedicated"), Units.Bytes(gm.Dedicated, lang) + (i.Total is { } vt ? " / " + Units.Bytes(vt, lang) : "")));
                        rows.Add(new(T("Ov.GpuShared"), Units.Bytes(gm.Shared, lang) + (x.Memory?.Total is { } mt ? " / " + Units.Bytes(mt / 2, lang) : "")));
                    }
                }
                var gpu = hw?.Gpus.FirstOrDefault(g => i.Model is { } mo && (g.Name.Contains(mo, StringComparison.OrdinalIgnoreCase) || mo.Contains(g.Name, StringComparison.OrdinalIgnoreCase)));
                if (gpu?.DriverVersion is { } dv) rows.Add(new(T("Ov.Driver"), dv));
                if (gpu?.DriverDate is { } dd) rows.Add(new(T("Ov.DriverDate"), Units.Date(dd, lang)));
                break;
            case OverviewKind.Disk:
                if (i.Id.StartsWith("ov/disk/", StringComparison.Ordinal) && x.DiskResponseMs.TryGetValue(i.Id["ov/disk/".Length..], out var ms))
                    rows.Add(new(T("Ov.Response"), Units.Number(ms, 1, lang) + (lang == Lang.Ru ? " мс" : " ms")));
                break;
            case OverviewKind.Network:
                if (i.Id.StartsWith("ov/net/", StringComparison.Ordinal) && x.NetAddresses.TryGetValue(i.Id["ov/net/".Length..], out var addr))
                    rows.Add(new(T("Ov.Addresses"), addr));
                break;
        }
        return rows;
    }
}
