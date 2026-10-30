using PcInfo.Core.Sensors;

namespace PcInfo.Core.Bench;

/// <summary>Почему упала частота: перегрев, лимит мощности, неизвестно; нет данных - датчики частоты молчали.</summary>
public enum ThrottleReason { None, Thermal, Power, Unknown, NoData }

/// <summary>Итог стресса: был ли троттлинг, на сколько % упала частота, через сколько секунд и почему.</summary>
public sealed record ThrottleResult(bool Throttled, double? DropPercent, double? AfterSeconds, ThrottleReason Reason,
    double? BaseMhz, double? EndMhz);

/// <summary>
/// Троттлинг (решение Claude 25.10, принято Алексеем): частота под нагрузкой упала больше чем на 5 % от первых 30 с
/// и не вернулась. Ряды частоты, температуры, мощности - точки датчиков за прогон (раз в 0,5 с). Средние берутся
/// окном 10 с: один провал шума троттлингом не считается. Причина - по датчикам в момент падения: температура у
/// порога - перегрев; мощность у своего потолка (полка) - лимит мощности; иначе - неизвестно.
/// </summary>
public static class ThrottleAnalyzer
{
    public const double DefaultBaseline = 30, DefaultDrop = 5, Window = 10;

    public static ThrottleResult Analyze(IReadOnlyList<SensorPoint>? clock, IReadOnlyList<SensorPoint>? temp = null,
        IReadOnlyList<SensorPoint>? power = null, double? tempLimit = null, double baselineSeconds = DefaultBaseline,
        double dropPercent = DefaultDrop)
    {
        var pts = Clean(clock);
        if (pts.Count < 4) return new ThrottleResult(false, null, null, ThrottleReason.NoData, null, null);
        var t0 = pts[0].T;
        var span = pts[^1].T - t0;
        // Короткий прогон: база - первая треть.
        var baseEnd = t0 + Math.Min(baselineSeconds, Math.Max(span / 3, 1e-9));
        var baseline = Median(pts.Where(p => p.T <= baseEnd).Select(p => p.Value).ToList());
        var endMean = Mean(pts.Where(p => p.T >= pts[^1].T - Window).Select(p => p.Value));
        if (baseline <= 0) return new ThrottleResult(false, null, null, ThrottleReason.NoData, null, null);
        var limit = baseline * (1 - dropPercent / 100);

        // Скользящее среднее окном Window после базы.
        double? crossT = null;
        var minMean = double.PositiveInfinity;
        var rest = pts.Where(p => p.T > baseEnd).ToList();
        for (var i = 0; i < rest.Count; i++)
        {
            var from = rest[i].T - Window;
            var mean = Mean(pts.Where(p => p.T > from && p.T <= rest[i].T).Select(p => p.Value));
            if (mean < minMean) minMean = mean;
            if (crossT is null && mean < limit)
            {
                // Падение должно держаться: среднее всего, что после, тоже ниже порога.
                var after = Mean(pts.Where(p => p.T >= rest[i].T).Select(p => p.Value));
                if (after < limit) crossT = rest[i].T;
            }
        }
        if (crossT is null) return new ThrottleResult(false, Math.Max(0, (baseline - endMean) / baseline * 100), null, ThrottleReason.None, baseline, endMean);
        var drop = (baseline - minMean) / baseline * 100;
        return new ThrottleResult(true, drop, crossT.Value - t0, Reason(crossT.Value, temp, power, tempLimit), baseline, endMean);
    }

    private static ThrottleReason Reason(double at, IReadOnlyList<SensorPoint>? temp, IReadOnlyList<SensorPoint>? power, double? tempLimit)
    {
        var t = Clean(temp);
        var p = Clean(power);
        if (t.Count == 0 && p.Count == 0) return ThrottleReason.Unknown;
        var near = t.Where(x => Math.Abs(x.T - at) <= Window).Select(x => x.Value).ToList();
        if (near.Count > 0)
        {
            var hot = near.Max();
            var lim = tempLimit ?? Math.Max(t.Max(x => x.Value) - 1, 85);
            if (hot >= lim - 3) return ThrottleReason.Thermal;
        }
        var pw = p.Where(x => Math.Abs(x.T - at) <= Window).Select(x => x.Value).ToList();
        if (pw.Count >= 3)
        {
            var max = p.Max(x => x.Value);
            var mean = pw.Average();
            var spread = pw.Max() - pw.Min();
            if (max > 0 && mean >= max * 0.93 && spread <= Math.Max(2, max * 0.08)) return ThrottleReason.Power;
        }
        return ThrottleReason.Unknown;
    }

    private static List<SensorPoint> Clean(IReadOnlyList<SensorPoint>? pts) =>
        pts is null ? new() : pts.Where(p => double.IsFinite(p.T) && double.IsFinite(p.Value) && p.Value > 0).OrderBy(p => p.T).ToList();

    private static double Mean(IEnumerable<double> v)
    {
        double s = 0;
        var n = 0;
        foreach (var x in v) { s += x; n++; }
        return n == 0 ? double.NaN : s / n;
    }

    public static double Median(List<double> v)
    {
        if (v.Count == 0) return double.NaN;
        v.Sort();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
