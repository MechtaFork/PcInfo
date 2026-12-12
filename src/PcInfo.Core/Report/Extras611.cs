using System.Globalization;
using System.IO.Compression;
using System.Text;
using PcInfo.Core.Sensors;

namespace PcInfo.Core.Report;

/// <summary>
/// Журнал датчиков (П-611, как запись в HWiNFO): каждый опрос - строка с временем и значением каждого датчика; новые
/// датчики добавляют колонку, пропавший - пустая ячейка. Ограничение по строкам (по умолчанию сутки при опросе раз в
/// секунду) - старые строки уходят. CSV с разделителем «;» и десятичной точкой открывается в Excel и LibreOffice.
/// </summary>
public sealed class SensorLog
{
    private readonly List<string> _ids = new();
    private readonly Dictionary<string, int> _col = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly LinkedList<(DateTime At, Dictionary<int, double> Values)> _rows = new();

    public SensorLog(int maxRows = 86_400) => MaxRows = Math.Max(1, maxRows);

    public int MaxRows { get; }
    public int Rows => _rows.Count;
    public int Columns => _ids.Count;
    public bool Recording { get; set; }

    /// <summary>Записать опрос (если запись включена). Пустые значения и бесконечности не пишутся.</summary>
    public void Add(DateTime at, IReadOnlyList<SensorReading> readings)
    {
        if (!Recording) return;
        var row = new Dictionary<int, double>();
        foreach (var r in readings)
        {
            if (r.Value is not { } v || !double.IsFinite(v)) continue;
            if (!_col.TryGetValue(r.Id, out var c))
            {
                c = _ids.Count;
                _ids.Add(r.Id);
                _col[r.Id] = c;
                var u = Unit(r.Kind);
                _names[r.Id] = u.Length > 0 ? $"{r.Device} / {r.Name} ({u})" : $"{r.Device} / {r.Name}";
            }
            row[c] = v;
        }
        _rows.AddLast((at, row));
        while (_rows.Count > MaxRows) _rows.RemoveFirst();
    }

    public void Clear() => _rows.Clear();

    /// <summary>CSV: заголовок «Время;датчик (единица);...», строка на опрос.</summary>
    public string Csv()
    {
        var sb = new StringBuilder();
        sb.Append("Time");
        foreach (var id in _ids) sb.Append(';').Append(Q(_names[id]));
        sb.Append("\r\n");
        foreach (var (at, values) in _rows)
        {
            sb.Append(at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            for (var c = 0; c < _ids.Count; c++)
            {
                sb.Append(';');
                if (values.TryGetValue(c, out var v)) sb.Append(v.ToString("0.###", CultureInfo.InvariantCulture));
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>Мин, среднее и макс каждого датчика за всё записанное.</summary>
    public IReadOnlyList<(string Name, double Min, double Avg, double Max)> Summary()
    {
        var res = new List<(string, double, double, double)>();
        for (var c = 0; c < _ids.Count; c++)
        {
            var vals = _rows.Where(r => r.Values.ContainsKey(c)).Select(r => r.Values[c]).ToList();
            if (vals.Count > 0) res.Add((_names[_ids[c]], vals.Min(), vals.Average(), vals.Max()));
        }
        return res;
    }

    private static string Unit(SensorKind k) => k switch
    {
        SensorKind.Temperature => "°C", SensorKind.Load => "%", SensorKind.Clock => "MHz", SensorKind.Fan => "RPM",
        SensorKind.Power => "W", SensorKind.Data => "GB", _ => "",
    };

    private static string Q(string s) => s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}

/// <summary>
/// Прогноз износа диска по SMART (П-611): если за наработку стёрто W % ресурса, при том же темпе остаток (100 - W) %
/// уйдёт за наработку * (100 - W) / W часов. Ноль износа или мало часов - прогноза нет (честно), за пределами 50 лет -
/// «больше 50 лет». Часы в годы - по фактической работе: 8 часов в день, если наработка меньше возраста не знаем.
/// </summary>
public static class DiskForecast
{
    public const double HoursPerDay = 8;

    /// <summary>Часов работы до 100 % износа при том же темпе; null - прогноза нет.</summary>
    public static double? HoursLeft(int? wearPercent, long? powerOnHours)
    {
        if (wearPercent is not { } w || powerOnHours is not { } h) return null;
        if (w <= 0 || w > 100 || h < 100) return null;
        if (w >= 100) return 0;
        return h * (100.0 - w) / w;
    }

    /// <summary>Строка прогноза: «≈ 12 лет при 8 ч в день» или null.</summary>
    public static string? Text(int? wearPercent, long? powerOnHours, Lang lang)
    {
        if (HoursLeft(wearPercent, powerOnHours) is not { } left) return null;
        if (left <= 0) return Strings.T("Forecast.Worn", lang);
        var years = left / HoursPerDay / 365.25;
        if (years > 50) return Strings.T("Forecast.Over50", lang);
        return Strings.F("Forecast.Years", lang, Units.Number(years, years < 10 ? 1 : 0, lang), HoursPerDay);
    }
}

/// <summary>
/// PDF без сторонних библиотек (отчёт одной кнопкой, П-611): каждая страница - картинка отчёта (RGB, сжатие Flate),
/// размер страницы A4 по ширине картинки. Текст в PDF не выделяется - так и подписано в окне.
/// </summary>
public static class PdfWriter
{
    /// <summary>Страница: пиксели RGB построчно (3 байта на точку), ширина и высота.</summary>
    public sealed record Page(byte[] Rgb, int Width, int Height);

    public static byte[] FromImages(IReadOnlyList<Page> pages)
    {
        if (pages.Count == 0) throw new ArgumentException("нет страниц", nameof(pages));
        var ms = new MemoryStream();
        var offsets = new List<long>();
        void W(string s) { var b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }
        void Obj(Action body) { offsets.Add(ms.Position); W($"{offsets.Count} 0 obj\n"); body(); W("\nendobj\n"); }
        W("%PDF-1.4\n%");
        ms.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }); // двоичная метка: файл не текстовый
        // 1 - каталог, 2 - дерево страниц, дальше по три объекта на страницу: страница, содержимое, картинка
        var n = pages.Count;
        string Kids() => string.Join(" ", Enumerable.Range(0, n).Select(i => $"{3 + i * 3} 0 R"));
        Obj(() => W("<< /Type /Catalog /Pages 2 0 R >>"));
        Obj(() => W($"<< /Type /Pages /Kids [{Kids()}] /Count {n} >>"));
        for (var i = 0; i < n; i++)
        {
            var p = pages[i];
            if (p.Width <= 0 || p.Height <= 0 || p.Rgb.Length != p.Width * p.Height * 3) throw new ArgumentException($"страница {i + 1}: размер не сходится с пикселями");
            // ширина страницы A4 (595 pt), высота по пропорции картинки
            var pw = 595.0;
            var ph = Math.Round(pw * p.Height / p.Width, 2);
            var page = 3 + i * 3;
            Obj(() => W(FormattableString.Invariant($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw} {ph}] /Resources << /XObject << /Im{i} {page + 2} 0 R >> >> /Contents {page + 1} 0 R >>")));
            var content = FormattableString.Invariant($"q {pw} 0 0 {ph} 0 0 cm /Im{i} Do Q");
            Obj(() => { W($"<< /Length {content.Length} >>\nstream\n"); W(content); W("\nendstream"); });
            var packed = Deflate(p.Rgb);
            Obj(() =>
            {
                W($"<< /Type /XObject /Subtype /Image /Width {p.Width} /Height {p.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {packed.Length} >>\nstream\n");
                ms.Write(packed, 0, packed.Length);
                W("\nendstream");
            });
        }
        var xref = ms.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    /// <summary>Разобрать свой PDF обратно (законы): страницы, их картинки распакованы.</summary>
    public static List<Page> ReadBack(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var res = new List<Page>();
        var at = 0;
        while ((at = text.IndexOf("/Subtype /Image", at, StringComparison.Ordinal)) >= 0)
        {
            int Num(string key)
            {
                var k = text.IndexOf(key, at, StringComparison.Ordinal) + key.Length;
                var e = k;
                while (char.IsDigit(text[e])) e++;
                return int.Parse(text[k..e], CultureInfo.InvariantCulture);
            }
            int w = Num("/Width "), h = Num("/Height "), len = Num("/Length ");
            var start = text.IndexOf("stream\n", at, StringComparison.Ordinal) + 7;
            using var z = new ZLibStream(new MemoryStream(pdf, start, len), CompressionMode.Decompress);
            var outp = new MemoryStream();
            z.CopyTo(outp);
            res.Add(new Page(outp.ToArray(), w, h));
            at = start + len;
        }
        return res;
    }
}
