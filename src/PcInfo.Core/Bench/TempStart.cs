using PcInfo.Core.Sensors;

namespace PcInfo.Core.Bench;

/// <summary>Отчего температура в начале стресса выше, чем потом.</summary>
public enum TempStartCause { None, NoData, FansLate, BoostThenLimit, FansAndBoost, SensorSpike }

/// <summary>Итог разбора: была ли «горка» в начале, на сколько градусов выше конца, причина и подсказки-числа.</summary>
public sealed record TempStartResult(bool Overshoot, double? PeakC, double? SettledC, double? PeakAtSeconds, TempStartCause Cause,
    double? FanStartRpm, double? FanEndRpm, double? ClockStartMhz, double? ClockEndMhz);

/// <summary>
/// Разбор замечания Алексея 30.10: «температура под 100 % нагрузки начинается высоко и падает». Сравнивается вершина
/// температуры в первые 45 с с «полкой» (медиана второй половины прогона). Причины, которые видно по датчикам:
/// вентиляторы раскручиваются позже нагрева (обороты в начале ниже на 15 %+), процессор первые секунды бустит
/// на большей частоте и напряжении, а потом его прижимает предел мощности/тока (частота в начале выше на 3 %+).
/// Ни того, ни другого - кратковременный всплеск датчика (у Ryzen Tctl отзывчив к скачкам напряжения).
/// </summary>
public static class TempStart
{
    public const double MinRiseC = 3, PeakWindow = 45, FanLag = 0.85, BoostRatio = 1.03;

    private static double? Median(IEnumerable<double> v)
    {
        var s = v.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (s.Count == 0) return null;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static (double? Start, double? End) StartEnd(IReadOnlyList<SensorPoint> pts, double total)
    {
        var start = Median(pts.Where(p => p.T <= Math.Min(10, total / 4)).Select(p => p.Value));
        var end = Median(pts.Where(p => p.T >= total / 2).Select(p => p.Value));
        return (start, end);
    }

    public static TempStartResult Analyze(IReadOnlyList<SensorPoint> temp, IReadOnlyList<SensorPoint> fan, IReadOnlyList<SensorPoint> clock)
    {
        var t = temp.Where(p => double.IsFinite(p.T) && double.IsFinite(p.Value) && p.Value > 0).OrderBy(p => p.T).ToList();
        if (t.Count < 6 || t[^1].T - t[0].T < 40)
            return new TempStartResult(false, null, null, null, TempStartCause.NoData, null, null, null, null);
        var t0 = t[0].T;
        var total = t[^1].T - t0;
        var rel = t.Select(p => new SensorPoint(p.T - t0, p.Value)).ToList();
        var early = rel.Where(p => p.T <= Math.Min(PeakWindow, total / 2)).ToList();
        var peak = early.MaxBy(p => p.Value);
        var settled = Median(rel.Where(p => p.T >= total / 2).Select(p => p.Value))!.Value;
        var rise = peak.Value - settled;
        static IReadOnlyList<SensorPoint> Rel(IReadOnlyList<SensorPoint> pts, double t0) =>
            pts.Where(p => double.IsFinite(p.T) && double.IsFinite(p.Value) && p.Value > 0).Select(p => new SensorPoint(p.T - t0, p.Value)).ToList();
        var (fs, fe) = StartEnd(Rel(fan, t0), total);
        var (cs, ce) = StartEnd(Rel(clock, t0), total);
        if (rise < MinRiseC)
            return new TempStartResult(false, peak.Value, settled, peak.T, TempStartCause.None, fs, fe, cs, ce);
        var fansLate = fs is { } a && fe is { } b && b > 0 && a < b * FanLag;
        var boost = cs is { } c && ce is { } d && d > 0 && c > d * BoostRatio;
        var cause = fansLate && boost ? TempStartCause.FansAndBoost : fansLate ? TempStartCause.FansLate : boost ? TempStartCause.BoostThenLimit : TempStartCause.SensorSpike;
        return new TempStartResult(true, peak.Value, settled, peak.T, cause, fs, fe, cs, ce);
    }

    /// <summary>Объяснение словами для карточки стресса (null - горки не было или мало данных).</summary>
    public static string? Explain(TempStartResult r, Lang lang)
    {
        if (!r.Overshoot || r.PeakC is not { } peak || r.SettledC is not { } settled) return null;
        var head = Strings.F("TempStart.Head", lang, Units.Celsius(peak, lang), Units.Number(r.PeakAtSeconds ?? 0, 0, lang), Units.Celsius(settled, lang));
        var why = r.Cause switch
        {
            TempStartCause.FansLate => Strings.F("TempStart.Fans", lang, Units.Number(r.FanStartRpm ?? 0, 0, lang), Units.Number(r.FanEndRpm ?? 0, 0, lang)),
            TempStartCause.BoostThenLimit => Strings.F("TempStart.Boost", lang, Units.Mhz((int)Math.Round(r.ClockStartMhz ?? 0), lang), Units.Mhz((int)Math.Round(r.ClockEndMhz ?? 0), lang)),
            TempStartCause.FansAndBoost => Strings.F("TempStart.Both", lang, Units.Number(r.FanStartRpm ?? 0, 0, lang), Units.Number(r.FanEndRpm ?? 0, 0, lang),
                Units.Mhz((int)Math.Round(r.ClockStartMhz ?? 0), lang), Units.Mhz((int)Math.Round(r.ClockEndMhz ?? 0), lang)),
            _ => Strings.T("TempStart.Spike", lang),
        };
        return head + " " + why;
    }
}
