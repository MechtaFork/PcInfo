using System.Globalization;

namespace PcInfo.Core.Sources;

/// <summary>
/// Одна строка ответа WMI/CIM: имя свойства -> значение как есть (uint, ulong, string,
/// массив, null). Имена без учёта регистра: WMI сам их не различает.
/// </summary>
public sealed class WmiRow
{
    private readonly Dictionary<string, object?> _values;

    public WmiRow(IEnumerable<KeyValuePair<string, object?>> values)
    {
        _values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in values) _values[k] = v;
    }

    public WmiRow(params (string Key, object? Value)[] values)
        : this(values.Select(v => new KeyValuePair<string, object?>(v.Key, v.Value))) { }

    public IReadOnlyDictionary<string, object?> Values => _values;

    public object? this[string key] => _values.TryGetValue(key, out var v) ? v : null;

    /// <summary>Строка без мусора: обрезанная, без нулей в конце, пустая - null.</summary>
    public string? Str(string key) => Raw.Text(this[key]);

    public long? Long(string key) => Raw.Long(this[key]);

    public double? Double(string key) => Raw.Double(this[key]);

    public bool? Bool(string key) => Raw.Bool(this[key]);
}

/// <summary>Состояние ответа источника: прочитано, нет прав, нет такого класса, ошибка.</summary>
public enum SourceStatus { Ok, AccessDenied, NotAvailable, Error }

/// <summary>Ответ на запрос WMI. Ошибка не бросается дальше, а приходит состоянием.</summary>
public sealed record WmiResult(SourceStatus Status, IReadOnlyList<WmiRow> Rows, string? Message = null)
{
    public static WmiResult Ok(IReadOnlyList<WmiRow> rows) => new(SourceStatus.Ok, rows);
    public static WmiResult Fail(SourceStatus status, string? message = null) => new(status, Array.Empty<WmiRow>(), message);
}

/// <summary>
/// Терпеливое превращение «сырых» значений в числа и строки. Ответы WMI бывают любого
/// типа: число приходит uint, ulong, string («17179869184»), double, а то и массивом;
/// поддельный или битый ответ не должен ронять разбор - он даёт null.
/// </summary>
public static class Raw
{
    public static string? Text(object? value)
    {
        string? s = value switch
        {
            null => null,
            string str => str,
            ushort[] chars => FromUShorts(chars),
            byte[] bytes => FromUShorts(bytes.Select(b => (ushort)b).ToArray()),
            string[] strings => string.Join(", ", strings.Select(Text).Where(t => t is not null)),
            Array { Length: 0 } => null,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        if (s is null) return null;
        s = s.Replace("\0", "").Trim();
        // Подряд идущие пробелы у WMI обычны (имя процессора с хвостом пробелов внутри).
        while (s.Contains("  ", StringComparison.Ordinal)) s = s.Replace("  ", " ", StringComparison.Ordinal);
        return s.Length == 0 ? null : s;
    }

    private static string FromUShorts(ushort[] chars)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in chars)
        {
            if (c == 0) break;
            if (c < 32 || c > 0xFFFD) continue;
            sb.Append((char)c);
        }
        return sb.ToString();
    }

    public static long? Long(object? value)
    {
        switch (value)
        {
            case null: return null;
            case long l: return l;
            case int i: return i;
            case uint ui: return ui;
            case short sh: return sh;
            case ushort us: return us;
            case byte b: return b;
            case sbyte sb: return sb;
            case ulong ul: return ul > long.MaxValue ? null : (long)ul;
            case bool bo: return bo ? 1 : 0;
            case double d: return double.IsFinite(d) && Math.Abs(d) < 9e18 ? (long)Math.Round(d) : null;
            case float f: return float.IsFinite(f) && Math.Abs(f) < 9e18 ? (long)Math.Round(f) : null;
            case decimal m: return m > long.MaxValue || m < long.MinValue ? null : (long)Math.Round(m);
            case string s:
                s = s.Trim();
                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return null;
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var dd) ? Long(dd) : null;
            default: return null;
        }
    }

    public static double? Double(object? value) => value switch
    {
        null => null,
        double d => double.IsFinite(d) ? d : null,
        float f => float.IsFinite(f) ? f : null,
        string s => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null,
        _ => Long(value),
    };

    public static bool? Bool(object? value) => value switch
    {
        null => null,
        bool b => b,
        string s when bool.TryParse(s.Trim(), out var v) => v,
        string => null,
        _ => Long(value) is { } l ? l != 0 : null,
    };

    /// <summary>
    /// Дата CIM «yyyyMMddHHmmss.ffffff+UUU» (минуты сдвига). Обрезанная, нулевая или
    /// мусорная строка - null. Месяц и день проверяются: 20231340 - не дата.
    /// </summary>
    public static DateTime? CimDate(object? value)
    {
        var s = Text(value);
        if (s is null || s.Length < 8) return null;
        if (!int.TryParse(s.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
            !int.TryParse(s.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var mo) ||
            !int.TryParse(s.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var d))
            return null;
        if (y < 1980 || y > 2200 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
        int h = 0, mi = 0, se = 0;
        if (s.Length >= 14 &&
            int.TryParse(s.AsSpan(8, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hh) &&
            int.TryParse(s.AsSpan(10, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var mm) &&
            int.TryParse(s.AsSpan(12, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var ss) &&
            hh < 24 && mm < 60 && ss < 60)
        {
            h = hh; mi = mm; se = ss;
        }
        return new DateTime(y, mo, d, h, mi, se, DateTimeKind.Unspecified);
    }
}
