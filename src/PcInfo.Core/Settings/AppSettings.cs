using System.Globalization;

namespace PcInfo.Core.Settings;

/// <summary>Темы - те же пять, что в Paint Pro, в том же порядке и под теми же именами.</summary>
public static class ThemeCatalog
{
    public sealed record ThemeInfo(string Id, string Ru, string En);

    public static readonly IReadOnlyList<ThemeInfo> All = new[]
    {
        new ThemeInfo("Glass", "Стеклянная", "Glass"),
        new ThemeInfo("Formal", "Строгая", "Formal"),
        new ThemeInfo("Light", "Светлая", "Light"),
        new ThemeInfo("Night", "Ночная", "Night"),
        new ThemeInfo("Warm", "Тёплая", "Warm"),
    };

    public const string DefaultId = "Glass";

    public static string Normalize(string? id)
    {
        var t = id?.Trim();
        return All.FirstOrDefault(x => string.Equals(x.Id, t, StringComparison.OrdinalIgnoreCase))?.Id ?? DefaultId;
    }

    public static string Name(string id, Lang lang)
    {
        var t = All.First(x => x.Id == Normalize(id));
        return lang == Lang.Ru ? t.Ru : t.En;
    }
}

/// <summary>Пороги перегрева по типу устройства, °C.</summary>
public sealed record Thresholds(double Cpu, double Gpu, double Storage, double Board)
{
    public static readonly Thresholds Default = new(90, 85, 65, 80);

    public const double Min = 30, Max = 120;

    public static double Clamp(double v, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(Math.Round(v), Min, Max) : fallback;
}

/// <summary>
/// Настройки программы: тема, язык, пороги, папка и размер теста диска. Файл
/// «ключ=значение» по строке; неизвестные ключи и мусор пропускаются, не хватает -
/// берётся исходное. Испорченный файл не роняет запуск (закон SettingsLaws).
/// </summary>
public sealed record AppSettings(string Theme, Lang Language, Thresholds Limits, string? DiskFolder, int DiskSizeMb)
{
    public static readonly int[] DiskSizes = { 64, 256, 1024, 4096 };

    public static AppSettings Default => new(ThemeCatalog.DefaultId, Lang.Ru, Thresholds.Default, null, 256);

    public static AppSettings Parse(string? text)
    {
        var s = Default;
        if (string.IsNullOrEmpty(text)) return s;
        var limits = s.Limits;
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().ToLowerInvariant();
            var val = line[(eq + 1)..].Trim();
            double Num(double fallback) =>
                double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? Thresholds.Clamp(d, fallback) : fallback;
            switch (key)
            {
                case "theme": s = s with { Theme = ThemeCatalog.Normalize(val) }; break;
                case "lang": s = s with { Language = Strings.ParseLang(val) }; break;
                case "limit.cpu": limits = limits with { Cpu = Num(limits.Cpu) }; break;
                case "limit.gpu": limits = limits with { Gpu = Num(limits.Gpu) }; break;
                case "limit.storage": limits = limits with { Storage = Num(limits.Storage) }; break;
                case "limit.board": limits = limits with { Board = Num(limits.Board) }; break;
                case "disk.folder": s = s with { DiskFolder = val.Length is > 0 and < 1024 && val.IndexOfAny(Path.GetInvalidPathChars()) < 0 ? val : null }; break;
                case "disk.size":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) && DiskSizes.Contains(mb))
                        s = s with { DiskSizeMb = mb };
                    break;
            }
        }
        return s with { Limits = limits };
    }

    public string Format()
    {
        string N(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            "theme=" + ThemeCatalog.Normalize(Theme),
            "lang=" + (Language == Lang.En ? "en" : "ru"),
            "limit.cpu=" + N(Limits.Cpu),
            "limit.gpu=" + N(Limits.Gpu),
            "limit.storage=" + N(Limits.Storage),
            "limit.board=" + N(Limits.Board),
            "disk.size=" + DiskSizeMb.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(DiskFolder) && !DiskFolder.Contains('\n')) lines.Add("disk.folder=" + DiskFolder);
        return string.Join("\n", lines) + "\n";
    }
}
