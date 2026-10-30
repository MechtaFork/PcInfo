using System.Globalization;
using System.Net;
using System.Text;
using PcInfo.Core.Report;
using PcInfo.Core.Sensors;

namespace PcInfo.Core.Bench;

/// <summary>Баллы частей полного прогона (как AnTuTu): процессор, память, диск, видеокарта и общий (сумма).</summary>
public sealed record PartScores(double? Cpu, double? Memory, double? Disk, double? Gpu)
{
    /// <summary>Общий балл - сумма частей, которые удалось измерить (как у AnTuTu).</summary>
    public double Total => (Cpu ?? 0) + (Memory ?? 0) + (Disk ?? 0) + (Gpu ?? 0);
}

/// <summary>
/// Полный прогон (этап 9): баллы частей от постоянных эталонов (1000 - этот же уровень у ПК, на котором эталон
/// снят: Ryzen 7 5700X, DDR4-2667, NVMe PCIe 3.0, RTX 5060 Ti). Меньше - хуже, больше - лучше.
/// </summary>
public static class FullRun
{
    public const double RamReadRef = 22e9, RamLatencyRef = 80, DiskSeqRef = 3.0e9, DiskRndRef = 400e6;

    public static double? Ratio(double? value, double reference, bool higherIsBetter = true) =>
        value is { } v && double.IsFinite(v) && v > 0 ? (higherIsBetter ? v / reference : reference / v) * 1000 : null;

    private static double? Geo(params double?[] v)
    {
        var ok = v.Where(x => x is > 0).Select(x => x!.Value).ToList();
        return ok.Count == 0 ? null : Math.Exp(ok.Average(Math.Log));
    }

    /// <summary>Части из метрик последних прогонов (ключи - как в истории).</summary>
    public static PartScores Parts(IReadOnlyDictionary<string, double> m)
    {
        double? M(string k) => m.TryGetValue(k, out var v) && double.IsFinite(v) ? v : null;
        var cpu = Geo(M("score.single"), M("score.multi"));
        var mem = Geo(Ratio(M("mem.ram.read"), RamReadRef), Ratio(M("mem.ram.latency"), RamLatencyRef, higherIsBetter: false));
        var disk = Geo(Ratio(M("disk.seq.read"), DiskSeqRef), Ratio(M("disk.rnd.q32.read"), DiskRndRef));
        var gpu = M("gpu.score") is > 0 ? M("gpu.score") : null;
        return new PartScores(cpu, mem, disk, gpu);
    }
}

/// <summary>Что попадает в отчёт тестов: модели, части, строки результатов, графики стресса.</summary>
public sealed record BenchReportData(string Version, DateTime When, string? CpuModel, string? GpuModel, string? MemoryText,
    PartScores Parts, IReadOnlyList<(string Section, IReadOnlyList<(string Label, string Value)> Rows)> Sections,
    IReadOnlyList<(string Title, IReadOnlyList<SensorPoint> Points, string Unit)> Charts);

/// <summary>
/// Отчёт тестов в HTML (этап 9): части и общий балл, результаты, графики стресса (SVG прямо в файле - открывается без
/// интернета). Без серийников, MAC, UUID, имени ПК и пользователя: текст проходит ту же вычистку, что отчёт «Мой ПК»
/// (закон). Всё, что пришло снаружи (имена моделей), экранируется.
/// </summary>
public static class BenchReport
{
    public static string Html(BenchReportData d, Lang lang, IEnumerable<string>? secrets = null)
    {
        string T(string k) => Strings.T(k, lang);
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var c = Units.Culture(lang);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(lang == Lang.Ru ? "ru" : "en").Append("\"><head><meta charset=\"utf-8\">");
        sb.Append("<title>").Append(E(T("Full.ReportTitle"))).Append("</title><style>");
        sb.Append("body{font-family:Segoe UI,sans-serif;margin:24px;color:#1b1b1f;background:#fafafc}h1{margin:0 0 4px}h2{margin:22px 0 8px}");
        sb.Append("table{border-collapse:collapse}td{padding:3px 14px 3px 0;vertical-align:top}td:first-child{color:#55586a}");
        sb.Append(".parts{display:flex;gap:12px;flex-wrap:wrap}.part{background:#fff;border:1px solid #dcdce6;border-radius:10px;padding:10px 16px;min-width:140px}");
        sb.Append(".part b{font-size:22px;display:block}.note{color:#66697a;font-size:13px}svg{background:#fff;border:1px solid #dcdce6;border-radius:8px}");
        sb.Append("</style></head><body>");
        sb.Append("<h1>").Append(E(T("Full.ReportTitle"))).Append("</h1>");
        sb.Append("<div class=\"note\">").Append(E(Strings.F("Report.Generated", lang, d.Version))).Append(", ")
          .Append(E(d.When.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture))).Append(". ").Append(E(T("Report.Intro"))).Append("</div>");
        sb.Append("<table style=\"margin-top:10px\">");
        void Row(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) sb.Append("<tr><td>").Append(E(label)).Append("</td><td>").Append(E(value)).Append("</td></tr>"); }
        Row(T("Device.Cpu"), d.CpuModel);
        Row(T("Device.Gpu"), d.GpuModel);
        Row(T("Device.Memory"), d.MemoryText);
        sb.Append("</table>");

        sb.Append("<h2>").Append(E(T("Full.Parts"))).Append("</h2><div class=\"parts\">");
        void Part(string key, double? v) => sb.Append("<div class=\"part\">").Append(E(T(key))).Append("<b>")
            .Append(v is { } x ? E(Units.Number(x, 0, lang)) : E(T("Ov.NoData"))).Append("</b></div>");
        Part("Full.Total", d.Parts.Total);
        Part("Full.Part.Cpu", d.Parts.Cpu);
        Part("Full.Part.Memory", d.Parts.Memory);
        Part("Full.Part.Disk", d.Parts.Disk);
        Part("Full.Part.Gpu", d.Parts.Gpu);
        sb.Append("</div><div class=\"note\">").Append(E(T("Full.ScoreNote"))).Append("</div>");

        foreach (var (section, rows) in d.Sections)
        {
            if (rows.Count == 0) continue;
            sb.Append("<h2>").Append(E(section)).Append("</h2><table>");
            foreach (var (label, value) in rows) Row(label, value);
            sb.Append("</table>");
        }
        foreach (var (title, points, unit) in d.Charts)
        {
            if (points.Count < 2) continue;
            sb.Append("<h2>").Append(E(title)).Append("</h2>").Append(Svg(points, unit, c));
        }
        sb.Append("</body></html>");
        return Privacy.Redact(sb.ToString(), secrets);
    }

    /// <summary>Ломаная графика в SVG 720×180 с подписями min/max.</summary>
    public static string Svg(IReadOnlyList<SensorPoint> pts, string unit, CultureInfo c)
    {
        var good = pts.Where(p => double.IsFinite(p.T) && double.IsFinite(p.Value)).ToList();
        if (good.Count < 2) return "";
        double t0 = good[0].T, t1 = good[^1].T, lo = good.Min(p => p.Value), hi = good.Max(p => p.Value);
        if (t1 <= t0) t1 = t0 + 1;
        if (hi - lo < 1e-9) { hi += 1; lo -= 1; }
        const int w = 720, h = 180, pad = 26;
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var path = string.Join(" ", good.Select((p, i) =>
            (i == 0 ? "M" : "L") + F(pad + (p.T - t0) / (t1 - t0) * (w - 2 * pad)) + "," + F(h - pad - (p.Value - lo) / (hi - lo) * (h - 2 * pad))));
        var u = WebUtility.HtmlEncode(unit);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{w}\" height=\"{h}\" viewBox=\"0 0 {w} {h}\">"
             + $"<path d=\"{path}\" fill=\"none\" stroke=\"#4f6bed\" stroke-width=\"2\"/>"
             + $"<text x=\"4\" y=\"16\" font-size=\"13\" fill=\"#55586a\">{hi.ToString("0", c)} {u}</text>"
             + $"<text x=\"4\" y=\"{h - 6}\" font-size=\"13\" fill=\"#55586a\">{lo.ToString("0", c)} {u}</text></svg>";
    }
}
