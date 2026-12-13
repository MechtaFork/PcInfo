namespace PcInfo.Core.Overview;

/// <summary>
/// «Обзор» коротким текстом для Telegram-бота n8n (команда /pc, Алексей 04.11: «загрузка, температуры, оперативка,
/// видеопамять, диски, сеть - как в обзоре PcInfo»). Тот же OverviewBuilder, что у окна, - второго сбора нет.
/// Чистая функция: законы на случайных входах (OverviewTextLaws).
/// </summary>
public static class OverviewText
{
    /// <summary>Telegram режет сообщение на 4096 символах; сводка всегда короче.</summary>
    public const int MaxLength = 3500;

    public static string Format(IReadOnlyList<OverviewItem>? items, Lang lang, bool isAdmin, DateTime when)
    {
        items ??= Array.Empty<OverviewItem>();
        string L(string ru, string en) => lang == Lang.Ru ? ru : en;
        var lines = new List<string> { "🖥 " + L("Сведения о ПК", "PC info") + " " + when.ToString("HH:mm") };
        foreach (var i in items.Where(i => i is not null))
        {
            var head = Icon(i.Kind) + " " + i.Title + (string.IsNullOrWhiteSpace(i.Model) ? "" : " (" + i.Model.Trim() + ")");
            var parts = new List<string>();
            switch (i.Kind)
            {
                case OverviewKind.Cpu:
                    parts.Add(Units.Percent(i.Percent, lang));
                    parts.Add(i.TempC is null && !isAdmin ? L("температура - нужны права администратора", "temperature needs admin rights")
                        : Units.Celsius(i.TempC, lang));
                    if (i.ClockMhz is { } mhz) parts.Add(Units.Mhz((int)Math.Round(mhz), lang));
                    break;
                case OverviewKind.Memory:
                    parts.Add(Units.Percent(i.Percent, lang));
                    if (i.Total is not null) parts.Add(Space(i, lang));
                    break;
                case OverviewKind.Gpu:
                    parts.Add(Units.Percent(i.Percent, lang));
                    parts.Add(Units.Celsius(i.TempC, lang));
                    if (i.Total is not null) parts.Add(L("видеопамять ", "VRAM ") + Space(i, lang));
                    break;
                case OverviewKind.Disk:
                    parts.Add(L("активность ", "active ") + Units.Percent(i.Percent, lang));
                    if (i.Total is not null) parts.Add(L("занято ", "used ") + Space(i, lang));
                    if (i.InBps is > 0 || i.OutBps is > 0) parts.Add("R " + Units.Rate(i.InBps, lang) + " W " + Units.Rate(i.OutBps, lang));
                    break;
                case OverviewKind.Network:
                    parts.Add("↓ " + Units.Rate(i.InBps, lang) + " ↑ " + Units.Rate(i.OutBps, lang));
                    break;
            }
            lines.Add(head + ": " + string.Join(", ", parts));
        }
        if (lines.Count == 1) lines.Add(L("Нет данных датчиков.", "No sensor data."));
        var text = string.Join("\n", lines);
        return text.Length <= MaxLength ? text : text[..(MaxLength - 1)] + "…";
    }

    private static string Space(OverviewItem i, Lang lang) =>
        i.Used is null ? Units.Bytes(i.Total, lang) + (lang == Lang.Ru ? " всего" : " total")
            : Units.Bytes(i.Used, lang) + " / " + Units.Bytes(i.Total, lang);

    private static string Icon(OverviewKind k) => k switch
    {
        OverviewKind.Cpu => "🧠",
        OverviewKind.Memory => "🧮",
        OverviewKind.Gpu => "🎮",
        OverviewKind.Disk => "💽",
        _ => "🌐",
    };
}
