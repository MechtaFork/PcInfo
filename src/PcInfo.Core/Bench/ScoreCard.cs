using System.Globalization;

namespace PcInfo.Core.Bench;

/// <summary>Полоска части на карточке общего балла: имя, баллы, доля от общего (0..1), прошлое значение.</summary>
public sealed record PartBar(string Key, string Name, string ValueText, double Fraction, string? PrevText);

/// <summary>Карточка общего балла: большое число, строка прошлого прогона, полоски частей.</summary>
public sealed record ScoreCardData(string TotalText, string? PrevLine, IReadOnlyList<PartBar> Bars, bool IsQuick, string WhenText);

/// <summary>
/// Карточка общего балла на вкладке «Все» (этап 10, Алексей 30.10: «большое число, части полосками, сравнение с
/// прошлым»). Строится из записи прогона (<c>bench.full</c> или <c>bench.quick</c>) и прошлой записи того же вида.
/// </summary>
public static class ScoreCard
{
    public const string FullId = "bench.full", QuickId = "bench.quick";

    public static readonly (string Key, string NameKey)[] PartKeys =
    {
        ("pts.cpu", "Full.Part.Cpu"), ("pts.mem", "Full.Part.Memory"), ("pts.disk", "Full.Part.Disk"), ("pts.gpu", "Full.Part.Gpu"),
    };

    /// <summary>Изменение в процентах со знаком: «+3,2 %», «-0,5 %».</summary>
    public static string Change(double before, double after, Lang lang)
    {
        if (!(before > 0) || !double.IsFinite(after)) return "";
        var c = (after / before - 1) * 100;
        return (c >= 0 ? "+" : "") + Units.Number(c, 1, lang) + " %";
    }

    public static ScoreCardData? Build(BenchRecord? latest, BenchRecord? prev, Lang lang)
    {
        if (latest is null) return null;
        var m = Points.Derive(latest.Metrics);
        var p = prev is null ? null : Points.Derive(prev.Metrics);
        if (!m.TryGetValue("pts.total", out var total) || !(total > 0)) return null;
        var bars = new List<PartBar>();
        foreach (var (key, name) in PartKeys)
        {
            double? v = m.TryGetValue(key, out var x) ? x : null;
            double? pv = p is not null && p.TryGetValue(key, out var y) ? y : null;
            bars.Add(new PartBar(key, Strings.T(name, lang), v is { } a ? Units.Number(a, 0, lang) : Strings.T("Ov.NoData", lang),
                v is { } b ? Math.Clamp(b / total, 0, 1) : 0, pv is { } c ? Units.Number(c, 0, lang) : null));
        }
        string? prevLine = null;
        if (prev is not null && p!.TryGetValue("pts.total", out var pt) && pt > 0)
            prevLine = Strings.F("Card.PrevLine", lang, prev.When.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                Units.Number(pt, 0, lang), Change(pt, total, lang));
        return new ScoreCardData(Units.Number(total, 0, lang), prevLine, bars, latest.TestId == QuickId,
            latest.When.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>Последний прогон (полный или быстрый) и прошлый того же вида.</summary>
    public static (BenchRecord? Latest, BenchRecord? Prev) Pick(IReadOnlyList<BenchRecord> records)
    {
        var latest = records.LastOrDefault(r => r.TestId is FullId or QuickId);
        if (latest is null) return (null, null);
        var prev = records.LastOrDefault(r => r.TestId == latest.TestId && !ReferenceEquals(r, latest) && r.When <= latest.When);
        return (latest, prev);
    }
}
