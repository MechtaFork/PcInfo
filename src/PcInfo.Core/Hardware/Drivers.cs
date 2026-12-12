using PcInfo.Core.Sources;

namespace PcInfo.Core.Hardware;

/// <summary>Драйвер устройства: имя устройства, класс, версия, дата, поставщик, подписан ли.</summary>
public sealed record DriverInfo(string Device, string Class, string? Version, DateTime? Date, string? Provider, bool? Signed);

/// <summary>
/// Драйверы и их версии (П-611, как в AIDA64 «Устройства Windows»): Win32_PnPSignedDriver, по классам; повторы одного
/// устройства и пустые строки отброшены; неподписанные помечены. На странице «Железо» - отдельный раздел внизу (в отчёт
/// «мой ПК» не идёт - слишком длинно).
/// </summary>
public static class Drivers
{
    public const string SectionId = "drivers";

    public static (IReadOnlyList<DriverInfo> List, SourceStatus Status) Collect(IWmiSource wmi)
    {
        WmiResult r;
        try { r = wmi.Query(WmiNs.Cimv2, "Win32_PnPSignedDriver"); }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return (Array.Empty<DriverInfo>(), SourceStatus.Error); }
        return (Parse(r.Rows), r.Status);
    }

    public static IReadOnlyList<DriverInfo> Parse(IEnumerable<WmiRow> rows)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<DriverInfo>();
        foreach (var row in rows)
        {
            var name = row.Str("DeviceName") ?? row.Str("FriendlyName");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = row.Str("DeviceID") ?? name;
            if (!seen.Add(id)) continue;
            var cls = row.Str("DeviceClass");
            list.Add(new DriverInfo(name.Trim(), string.IsNullOrWhiteSpace(cls) ? "OTHER" : cls.Trim().ToUpperInvariant(),
                row.Str("DriverVersion"), Raw.CimDate(row["DriverDate"]), row.Str("DriverProviderName") ?? row.Str("Manufacturer"), row.Bool("IsSigned")));
        }
        return list.OrderBy(d => d.Class, StringComparer.Ordinal).ThenBy(d => d.Device, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Раздел страницы: группа на класс, строка на устройство «версия · дата · поставщик», неподписанные - с пометкой.</summary>
    public static InfoSection Section(IReadOnlyList<DriverInfo> list, SourceStatus status, Lang lang)
    {
        var groups = list.GroupBy(d => d.Class).Select(g => new InfoGroup(ClassName(g.Key, lang),
            g.Select(d => new InfoRow(d.Device, Value(d, lang), d.Signed == false ? Strings.T("Drv.Unsigned", lang) : null)).ToList(),
            Strings.F("Drv.Count", lang, g.Count()))).ToList();
        var notes = new List<string>();
        if (list.Count == 0) notes.Add(Strings.T(status == SourceStatus.Ok ? "Note.Nothing" : "Drv.NoData", lang));
        else notes.Add(Strings.F("Drv.Total", lang, list.Count, list.Count(d => d.Signed == false)));
        return new InfoSection(SectionId, Strings.T("Sec.drivers", lang), groups, notes);
    }

    public static string Value(DriverInfo d, Lang lang)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(d.Version)) parts.Add(d.Version!);
        if (d.Date is { } dt && dt.Year > 1980) parts.Add(Units.Date(dt, lang));
        if (!string.IsNullOrWhiteSpace(d.Provider)) parts.Add(d.Provider!);
        return parts.Count == 0 ? "-" : string.Join(" · ", parts);
    }

    private static string ClassName(string cls, Lang lang)
    {
        var key = "Drv.Class." + cls;
        var t = Strings.T(key, lang);
        return t == key ? cls : t;
    }
}
