namespace PcInfo.Core.Hardware;

/// <summary>Строка «подпись - значение» для окна и отчёта.</summary>
public sealed record InfoRow(string Label, string Value, string? Hint = null);

/// <summary>Группа строк (одна планка, один диск); Title - её заголовок или null.</summary>
public sealed record InfoGroup(string? Title, IReadOnlyList<InfoRow> Rows, string? Badge = null);

/// <summary>Раздел «Процессор», «Диски»...: группы и пометки о том, чего не видно.</summary>
public sealed record InfoSection(string Id, string Title, IReadOnlyList<InfoGroup> Groups, IReadOnlyList<string> Notes);

/// <summary>
/// Снимок железа - в разделы с подписями на нужном языке. Одни и те же разделы рисует
/// окно и пишет отчёт, поэтому они не расходятся.
/// </summary>
public static class InfoSections
{
    public static IReadOnlyList<InfoSection> Build(HardwareSnapshot s, Lang lang)
    {
        string T(string k) => Strings.T(k, lang);
        var list = new List<InfoSection>
        {
            Section(HardwareCollector.Sections.Cpu, s, lang, s.Cpus.Select(c => new InfoGroup(c.Name, Rows(
                (T("Row.Vendor"), c.Manufacturer),
                (T("Row.Cores"), c.Cores is null && c.Threads is null ? null : $"{Num(c.Cores)} / {Num(c.Threads)}"),
                (T("Row.MaxClock"), c.MaxClockMhz is null ? null : Units.Mhz(c.MaxClockMhz, lang)),
                // «Текущая частота» Win32_Processor у AMD всегда равна базовой - не показываем (ревью 30.10, В1);
                // живая частота - на страницах «Обзор» и «Датчики».
                (T("Row.Cache"), c.L2CacheKb is null && c.L3CacheKb is null ? null
                    : $"{Units.Bytes(c.L2CacheKb * 1024, lang)} / {Units.Bytes(c.L3CacheKb * 1024, lang)}"),
                (T("Row.Socket"), c.Socket))))),

            Section(HardwareCollector.Sections.Gpu, s, lang, s.Gpus.Select(g => new InfoGroup(g.Name, Rows(
                (T("Row.Vendor"), g.Vendor),
                (T("Row.Vram"), g.VramBytes is null ? null : Units.Bytes(g.VramBytes, lang)),
                (T("Row.Driver"), g.DriverVersion is null ? null
                    : g.DriverDate is null ? g.DriverVersion : $"{g.DriverVersion} ({Units.Date(g.DriverDate, lang)})"),
                (T("Row.Mode"), g.CurrentWidth is null ? null
                    : Units.Resolution(g.CurrentWidth, g.CurrentHeight) + (g.RefreshHz is null ? "" : ", " + Units.Hz(g.RefreshHz, lang))))
                .Select(r => r.Label == T("Row.Vram") && !g.VramFromDxgi ? r with { Hint = T("Row.Vram.Wmi") } : r).ToList()))),

            MemorySection(s, lang),

            Section(HardwareCollector.Sections.Disks, s, lang, s.Disks.Select(d => new InfoGroup(d.Model, Rows(
                (T("Row.Size"), d.SizeBytes is null ? null : Units.Bytes(d.SizeBytes, lang)),
                (T("Row.Type"), Join(MediaName(d.Media, lang), d.Bus)),
                (T("Row.Health"), d.Health is null ? null : T("Health." + d.Health)),
                (T("Row.Firmware"), d.Firmware),
                (T("Row.Temperature"), d.Smart?.TemperatureC is null ? null : Units.Celsius(d.Smart.TemperatureC, lang)),
                (T("Row.Wear"), d.Smart?.WearPercent is null ? null : Units.Percent(d.Smart.WearPercent, lang)),
                (T("Row.PowerOn"), d.Smart?.PowerOnHours is null ? null : Units.Hours(d.Smart.PowerOnHours, lang)),
                (T("Row.Forecast"), PcInfo.Core.Report.DiskForecast.Text(d.Smart?.WearPercent, d.Smart?.PowerOnHours, lang)),
                (T("Row.Errors"), d.Smart is null || (d.Smart.ReadErrors is null && d.Smart.WriteErrors is null) ? null
                    : $"{Num(d.Smart.ReadErrors)} / {Num(d.Smart.WriteErrors)}")),
                // «SMART: нужен запуск от администратора» уже стоит пометкой раздела - строкой не повторяем (В2).
                d.Media == DiskMedia.Unknown ? d.Bus : MediaName(d.Media, lang)))),

            Section(HardwareCollector.Sections.Board, s, lang, BoardGroups(s.Board, lang)),

            Section(HardwareCollector.Sections.Monitors, s, lang, s.Monitors.Select(m => new InfoGroup(m.Name, Rows(
                (T("Row.Vendor"), m.Manufacturer),
                (T("Row.Diagonal"), m.DiagonalInches is null ? null
                    : $"{Units.Inches(m.DiagonalInches, lang)} ({m.WidthCm}×{m.HeightCm} {(lang == Lang.Ru ? "см" : "cm")})"),
                (T("Row.Native"), m.NativeWidth is null ? null : Units.Resolution(m.NativeWidth, m.NativeHeight)),
                (T("Row.Current"), m.CurrentWidth is null ? null
                    : Units.Resolution(m.CurrentWidth, m.CurrentHeight) + (m.RefreshHz is null ? "" : ", " + Units.Hz(m.RefreshHz, lang))),
                (T("Row.Year"), m.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                m.Primary ? T("Row.Primary") : null))),

            Section(HardwareCollector.Sections.Windows, s, lang, new[]
            {
                new InfoGroup(s.Windows.Name, Rows(
                    (T("Row.Version"), s.Windows.DisplayVersion),
                    (T("Row.Build"), s.Windows.Build),
                    (T("Row.Arch"), s.Windows.Architecture),
                    (T("Row.Installed"), s.Windows.InstallDate is null ? null : Units.Date(s.Windows.InstallDate, lang)),
                    (T("Row.RamVisible"), s.Windows.VisibleMemoryBytes is null ? null : Units.Bytes(s.Windows.VisibleMemoryBytes, lang)))),
            }),
        };
        return list;
    }

    private static InfoSection MemorySection(HardwareSnapshot s, Lang lang)
    {
        string T(string k) => Strings.T(k, lang);
        var m = s.Memory;
        var groups = new List<InfoGroup>();
        var summary = Rows(
            (T("Row.Total"), m.TotalBytes is null ? null : Units.Bytes(m.TotalBytes, lang)),
            (T("Row.Slots"), m.TotalSlots is null ? (m.Modules.Count > 0 ? m.Modules.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null)
                : Strings.F("Row.Slots.Used", lang, m.Modules.Count, m.TotalSlots)),
            (T("Row.MaxMemory"), m.MaxCapacityBytes is null ? null : Units.Bytes(m.MaxCapacityBytes, lang)));
        if (summary.Count > 0) groups.Add(new InfoGroup(null, summary));
        foreach (var mod in m.Modules)
        {
            var speed = mod.SpeedMts is null ? null : Units.Mts(mod.SpeedMts, lang);
            if (speed is not null && mod.ConfiguredMts is { } cfg && cfg != mod.SpeedMts)
                speed += ", " + Strings.F("Row.Speed.Configured", lang, Units.Mts(cfg, lang));
            else if (speed is null && mod.ConfiguredMts is not null)
                speed = Units.Mts(mod.ConfiguredMts, lang);
            groups.Add(new InfoGroup(mod.Slot, Rows(
                (T("Row.Capacity"), mod.CapacityBytes is null ? null : Units.Bytes(mod.CapacityBytes, lang)),
                (T("Row.Speed"), speed),
                (T("Row.Type"), Join(mod.Type, mod.FormFactor)),
                (T("Row.Vendor"), mod.Manufacturer),
                (T("Row.Part"), mod.PartNumber)), mod.Type));
        }
        return Section(HardwareCollector.Sections.Memory, s, lang, groups);
    }

    private static IEnumerable<InfoGroup> BoardGroups(BoardInfo b, Lang lang)
    {
        string T(string k) => Strings.T(k, lang);
        var rows = Rows(
            (T("Row.Board"), Join(b.Manufacturer, b.Product, " ")),
            (T("Row.Revision"), b.Version),
            (T("Row.Bios"), Join(b.BiosVendor, b.BiosVersion, " ") is { } bios
                ? b.BiosDate is null ? bios : $"{bios} ({Units.Date(b.BiosDate, lang)})" : null),
            (T("Row.System"), Join(b.SystemManufacturer, b.SystemModel, " ")));
        return rows.Count == 0 ? Array.Empty<InfoGroup>() : new[] { new InfoGroup(null, rows) };
    }

    private static InfoSection Section(string id, HardwareSnapshot s, Lang lang, IEnumerable<InfoGroup> groups)
    {
        var g = groups.Where(x => x.Rows.Count > 0 || x.Title is not null).ToList();
        var related = id == HardwareCollector.Sections.Disks ? new[] { id, HardwareCollector.Sections.Smart } : new[] { id };
        var notes = s.Notes.Where(n => related.Contains(n.Section))
            .Select(n => (n.Section == HardwareCollector.Sections.Smart ? Strings.T("Sec.smart", lang) + ": " : "") + Strings.T("Note." + n.Kind, lang))
            .Distinct().ToList();
        if (g.Count == 0 && notes.Count == 0) notes.Add(Strings.T("Note.Nothing", lang));
        return new InfoSection(id, Strings.T("Sec." + id, lang), g, notes);
    }

    private static List<InfoRow> Rows(params (string Label, string? Value)[] rows) =>
        rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => new InfoRow(r.Label, r.Value!)).ToList();

    private static string Num(long? v) => v?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";
    private static string Num(int? v) => v?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    private static string? Join(string? a, string? b, string sep = ", ") =>
        a is null ? b : b is null ? a : a + sep + b;

    public static string? MediaName(DiskMedia m, Lang lang) => m switch
    {
        DiskMedia.Hdd => Strings.T("Media.Hdd", lang),
        DiskMedia.Ssd => Strings.T("Media.Ssd", lang),
        DiskMedia.Scm => Strings.T("Media.Scm", lang),
        _ => null,
    };

    /// <summary>Разделы простым текстом: для «Копировать» и отчёта.</summary>
    public static string ToText(IEnumerable<InfoSection> sections)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var sec in sections)
        {
            sb.Append("== ").Append(sec.Title).AppendLine(" ==");
            foreach (var n in sec.Notes) sb.Append("  (").Append(n).AppendLine(")");
            foreach (var g in sec.Groups)
            {
                if (g.Title is not null) sb.Append("  ").AppendLine(g.Title);
                foreach (var r in g.Rows) sb.Append("    ").Append(r.Label).Append(": ").AppendLine(r.Value);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
