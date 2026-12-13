namespace PcInfo.Core.Sensors;

/// <summary>
/// Точка графика под щелчком (Алексей 25.10: «на графике можно было нажать на точку - там точное время, когда эта
/// точка была, и температура»): ближайшая по времени точка и подпись «14:03:27 · 52 °C».
/// </summary>
public static class ChartPick
{
    /// <summary>Индекс точки, ближайшей по времени к <paramref name="t"/>; точек нет или t не число - -1.</summary>
    public static int Nearest(IReadOnlyList<SensorPoint>? points, double t)
    {
        if (points is null || points.Count == 0 || !double.IsFinite(t)) return -1;
        // Точки идут по времени (история так пишет): двоичный поиск, потом сосед слева или справа.
        int lo = 0, hi = points.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (points[mid].T < t) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && Math.Abs(points[lo - 1].T - t) <= Math.Abs(points[lo].T - t)) lo--;
        return lo;
    }

    /// <summary>Время на часах точки: «сейчас» графика <paramref name="now"/> соответствует часам <paramref name="wallNow"/>.</summary>
    public static DateTime WallTime(double pointT, double now, DateTime wallNow) =>
        double.IsFinite(pointT) && double.IsFinite(now) ? wallNow.AddSeconds(Math.Clamp(pointT - now, -86400, 86400)) : wallNow;

    /// <summary>Подпись точки: «ЧЧ:ММ:СС · значение».</summary>
    public static string Label(SensorPoint p, double now, DateTime wallNow, string valueText) =>
        WallTime(p.T, now, wallNow).ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " · " + valueText;
}
