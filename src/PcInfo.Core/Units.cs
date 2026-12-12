using System.Globalization;

namespace PcInfo.Core;

public enum Lang { Ru, En }

/// <summary>
/// Единицы и округления. Объёмы - двоичные (1 ГБ = 1024³ байт), как в Проводнике и
/// Диспетчере задач, чтобы числа совпадали с тем, что человек уже видел в Windows.
/// </summary>
public static class Units
{
    public static CultureInfo Culture(Lang lang) =>
        lang == Lang.Ru ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.GetCultureInfo("en-US");

    private static readonly string[] RuBytes = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };
    private static readonly string[] EnBytes = { "B", "KB", "MB", "GB", "TB", "PB" };

    /// <summary>
    /// Объём: «16 ГБ», «931,5 ГБ», «1,8 ТБ». До 10 единиц - один знак после запятой (если
    /// он не ноль), дальше - целые. Отрицательное и null - «-».
    /// </summary>
    /// <summary>Неразрывные пробелы культуры (U+00A0, U+202F) - обычными: так текст одинаков в окне и в отчёте.</summary>
    private static string PlainSpaces(this string s) => s.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ');

    public static string Bytes(long? bytes, Lang lang)
    {
        if (bytes is not { } b || b < 0) return "-";
        var names = lang == Lang.Ru ? RuBytes : EnBytes;
        double v = b;
        var i = 0;
        while (v >= 1024 && i < names.Length - 1)
        {
            v /= 1024;
            i++;
        }
        // 1023,96 ГБ после округления дало бы «1024 ГБ» - переносим в следующую единицу.
        if (Math.Round(v, v < 10 ? 1 : 0) >= 1024 && i < names.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return Number(v, v < 10 && i > 0 ? 1 : 0, lang) + " " + names[i];
    }

    /// <summary>Число с не более чем <paramref name="digits"/> знаками; ноль в конце отбрасывается.</summary>
    public static string Number(double value, int digits, Lang lang)
    {
        var rounded = Math.Round(value, digits, MidpointRounding.AwayFromZero);
        var fmt = digits <= 0 ? "0" : "0." + new string('#', digits);
        return rounded.ToString(fmt, Culture(lang)).PlainSpaces();
    }

    /// <summary>Большое число с разбивкой на тысячи: «849 048» (баллы, IOPS).</summary>
    public static string Grouped(double value, Lang lang) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("#,0", Culture(lang)).PlainSpaces();

    /// <summary>Частота из МГц: до 1000 - «800 МГц», дальше - «3,6 ГГц» (два знака, если нужны).</summary>
    public static string Mhz(int? mhz, Lang lang)
    {
        if (mhz is not { } m || m <= 0) return "-";
        if (m < 1000) return m.ToString(CultureInfo.InvariantCulture) + (lang == Lang.Ru ? " МГц" : " MHz");
        return Number(m / 1000.0, 2, lang) + (lang == Lang.Ru ? " ГГц" : " GHz");
    }

    /// <summary>Скорость памяти в МТ/с (так её пишут на планках: DDR4-3200).</summary>
    public static string Mts(int? mts, Lang lang) =>
        mts is > 0 ? mts.Value.ToString(CultureInfo.InvariantCulture) + (lang == Lang.Ru ? " МТ/с" : " MT/s") : "-";

    public static string Hz(int? hz, Lang lang) =>
        hz is > 0 ? hz.Value.ToString(CultureInfo.InvariantCulture) + (lang == Lang.Ru ? " Гц" : " Hz") : "-";

    public static string Celsius(double? c, Lang lang) =>
        c is { } v && double.IsFinite(v) ? Number(v, 0, lang) + " °C" : "-";

    public static string Percent(double? p, Lang lang) =>
        p is { } v && double.IsFinite(v) ? Number(v, 0, lang) + " %" : "-";

    /// <summary>Число со словом в нужной форме: «1 устройство», «3 устройства», «5 устройств», «1 device», «2 devices».</summary>
    public static string Plural(long n, Lang lang, string one, string few, string many, string enOne, string enMany)
    {
        if (lang == Lang.En) return n + " " + (n == 1 ? enOne : enMany);
        var a = Math.Abs(n);
        var word = a % 10 == 1 && a % 100 != 11 ? one : a % 10 is >= 2 and <= 4 && a % 100 is < 12 or > 14 ? few : many;
        return n + " " + word;
    }

    /// <summary>Скорость передачи: «512 МБ/с», «2,1 ГБ/с».</summary>
    public static string Rate(double? bytesPerSecond, Lang lang)
    {
        if (bytesPerSecond is not { } v || !double.IsFinite(v) || v < 0) return "-";
        var mb = v / (1024 * 1024);
        if (mb >= 1024) return Number(mb / 1024, 2, lang) + (lang == Lang.Ru ? " ГБ/с" : " GB/s");
        // Меньше мегабайта в секунду (сеть, простаивающий диск) - в килобайтах, а не «0 МБ/с».
        if (mb < 1) return Number(v / 1024, v < 10 * 1024 ? 1 : 0, lang) + (lang == Lang.Ru ? " КБ/с" : " KB/s");
        return Number(mb, mb < 10 ? 1 : 0, lang) + (lang == Lang.Ru ? " МБ/с" : " MB/s");
    }

    public static string Resolution(int? w, int? h) =>
        w is > 0 && h is > 0 ? $"{w}×{h}" : "-";

    /// <summary>Диагональ в дюймах по сантиметрам. Нет размера - null.</summary>
    public static double? DiagonalInches(int? widthCm, int? heightCm)
    {
        if (widthCm is not int w || heightCm is not int h || w <= 0 || h <= 0) return null;
        return Math.Round(Math.Sqrt((double)w * w + (double)h * h) / 2.54, 1);
    }

    public static string Inches(double? inches, Lang lang) =>
        inches is { } v && v > 0 ? Number(v, 1, lang) + "\"" : "-";

    public static string Date(DateTime? d, Lang lang) =>
        d is { } v ? v.ToString(lang == Lang.Ru ? "dd.MM.yyyy" : "yyyy-MM-dd", CultureInfo.InvariantCulture) : "-";

    public static string Hours(long? hours, Lang lang)
    {
        if (hours is not { } h || h < 0) return "-";
        var text = h.ToString("#,0", Culture(lang)).PlainSpaces();
        return text + (lang == Lang.Ru ? " ч" : " h");
    }
}
