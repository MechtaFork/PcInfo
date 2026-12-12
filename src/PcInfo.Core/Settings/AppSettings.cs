using System.Globalization;

namespace PcInfo.Core.Settings;

/// <summary>
/// Темы - те же 10, что в Paint Pro (выбор Алексея 11.12, П-592), в том же порядке и под теми же ключами. Цвета - словари
/// Resources/Themes и ThemeExtras приложения (их пишет tools/themes/export.mjs репо Paint); здесь - имена, подача и эффекты.
/// Старый выбор (Glass, Formal, Light, Night, Warm) переходит в ближайшую новую тему (решение 11.12, В-21).
/// </summary>
public static class ThemeCatalog
{
    /// <param name="Style">Подача: modern, brand, winter, crt, mac84, win95.</param>
    /// <param name="Fx">Эффекты темы: snow, frost (зима), scan (терминал); выключаются одним выключателем.</param>
    public sealed record ThemeInfo(string Id, string Ru, string En, string NoteRu, string NoteEn, string Style, string[] Fx);

    public static readonly IReadOnlyList<ThemeInfo> All = new[]
    {
        new ThemeInfo("EmeraldGlass", "Изумрудное стекло", "Emerald glass", "Зелёное стекло на тёмном, мягкий градиент", "Green glass on dark, soft gradient", "modern", Array.Empty<string>()),
        new ThemeInfo("Sunset", "Закат", "Sunset", "Тёплое стекло: коралл и сливовый вечер", "Warm glass: coral and a plum evening", "modern", Array.Empty<string>()),
        new ThemeInfo("OceanGlass", "Океан", "Ocean", "Синее стекло, голубой акцент", "Blue glass, light-blue accent", "modern", Array.Empty<string>()),
        new ThemeInfo("Cotton", "Хлопок", "Cotton", "Светлая, почти без цвета, чёрный акцент", "Light, almost colourless, black accent", "modern", Array.Empty<string>()),
        new ThemeInfo("BrandDark", "MechtaFork тёмная", "MechtaFork dark", "Цвета MechtaFork: тёмная хвоя и янтарь", "MechtaFork colours: dark pine and amber", "brand", Array.Empty<string>()),
        new ThemeInfo("WinterNight", "Зимняя ночь", "Winter night", "Холодное стекло, снег и иней (выключаются)", "Cold glass, snow and frost (can be switched off)", "winter", new[] { "snow", "frost" }),
        new ThemeInfo("Oled", "OLED-чёрная", "OLED black", "Чистый чёрный для тёмной комнаты и OLED", "Pure black for a dark room and OLED", "modern", Array.Empty<string>()),
        new ThemeInfo("TermAmber", "Терминал: янтарь", "Amber terminal", "Янтарный монитор, развёртка (выключается)", "Amber monitor, scanlines (can be switched off)", "crt", new[] { "scan" }),
        new ThemeInfo("Mac84", "Макинтош 84", "Macintosh 84", "Чёрно-белый Макинтош 1984 года", "Black and white Macintosh of 1984", "mac84", Array.Empty<string>()),
        new ThemeInfo("Retro95", "Ретро 95", "Retro 95", "Объёмные серые кнопки, как в Windows 95", "Bevelled grey buttons, as in Windows 95", "win95", Array.Empty<string>()),
    };

    /// <summary>Алексей 12.12 поздно (П-698): «базовая тема должна быть mechtafork темная».</summary>
    public const string DefaultId = "BrandDark";

    /// <summary>Перенос старого выбора: ключ - старое имя без учёта регистра.</summary>
    public static readonly IReadOnlyDictionary<string, string> Migrate = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Glass"] = "EmeraldGlass", ["Formal"] = "BrandDark", ["Light"] = "Cotton", ["Night"] = "Oled", ["Warm"] = "Sunset",
        ["Dark"] = "BrandDark",
    };

    /// <summary>Сохранённое имя -> тема: новые как есть (без учёта регистра), старые 5 - ближайшая новая, мусор - по умолчанию.</summary>
    public static string Normalize(string? id)
    {
        var t = id?.Trim();
        var hit = All.FirstOrDefault(x => string.Equals(x.Id, t, StringComparison.OrdinalIgnoreCase));
        if (hit is not null) return hit.Id;
        return t is not null && Migrate.TryGetValue(t, out var to) ? to : DefaultId;
    }

    public static ThemeInfo Get(string? id) => All.First(x => x.Id == Normalize(id));

    public static string Name(string id, Lang lang) => lang == Lang.Ru ? Get(id).Ru : Get(id).En;

    public static string Note(string id, Lang lang) => lang == Lang.Ru ? Get(id).NoteRu : Get(id).NoteEn;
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
/// <param name="Fx">Эффекты темы (снег, иней, развёртка) включены; выключатель один на все темы.</param>
/// <param name="TrayAlerts">П-611 (В-23, «Вариант 2»): значок в трее только для оповещений о перегреве; по умолчанию выключен.</param>
public sealed record AppSettings(string Theme, Lang Language, Thresholds Limits, string? DiskFolder, int DiskSizeMb, bool Fx = true, bool HelpSeen = false, bool TrayAlerts = false)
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
                case "fx": s = s with { Fx = val != "0" }; break;
                case "help.seen": s = s with { HelpSeen = val == "1" }; break;
                case "tray.alerts": s = s with { TrayAlerts = val == "1" }; break;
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
            "fx=" + (Fx ? "1" : "0"),
            "help.seen=" + (HelpSeen ? "1" : "0"),
            "tray.alerts=" + (TrayAlerts ? "1" : "0"),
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
