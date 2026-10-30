namespace PcInfo.Core.Sensors;

/// <summary>Data - объём в МБ (видеопамять: занято / всего).</summary>
public enum SensorKind { Temperature, Load, Clock, Fan, Power, Data, Other }

public enum DeviceKind { Cpu, Gpu, Storage, Board, Memory, Other }

/// <summary>Одно показание. Value = null - датчик есть, но сейчас молчит (бывает без прав).</summary>
public sealed record SensorReading(string Id, string Device, DeviceKind DeviceKind, string Name, SensorKind Kind, double? Value);

/// <summary>
/// Датчики-пороги. У NVMe библиотека отдаёт «Warning Temperature» и «Critical Temperature» тем же типом, что и
/// температуру, но это постоянные пороги из паспорта диска (SMART WCTEMP/CCTEMP), а не показания: 99 °C у
/// холодного диска выглядели перегревом (Алексей 25.10: «точно ли у меня что-то настолько горячее?»).
/// </summary>
public static class SensorRules
{
    public static bool IsThreshold(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = name.ToLowerInvariant();
        return n.Contains("warning temperature") || n.Contains("critical temperature")
            || n.Contains("temperature limit") || n.Contains("tjmax") || n.Contains("tj max");
    }

    /// <summary>Ключ подписи типа устройства для заголовка группы («Накопитель · AGI1T0G43AI818»).</summary>
    public static string DeviceKey(DeviceKind kind) => "Device." + kind;

    /// <summary>
    /// Заголовок группы: тип и модель. У памяти библиотека называет устройства «Total Memory» и «Virtual Memory» -
    /// это не модели, а виды памяти: оперативная и виртуальная (с файлом подкачки) - ревью 30.10, В3.
    /// </summary>
    public static string DeviceTitle(DeviceKind kind, string? device, Lang lang)
    {
        device = device?.Trim() ?? "";
        if (kind == DeviceKind.Memory)
            return device.Contains("virtual", StringComparison.OrdinalIgnoreCase)
                ? Strings.T("Device.VirtualMemory", lang)
                : Strings.T(DeviceKey(kind), lang);
        var label = Strings.T(DeviceKey(kind), lang);
        return device.Length == 0 ? label : $"{label} · {device}";
    }

    /// <summary>Подпись строки датчика: у памяти «Memory» - это занятость, так и пишем.</summary>
    public static string DisplayName(SensorReading r, Lang lang) =>
        r.DeviceKind == DeviceKind.Memory && r.Kind == SensorKind.Load && string.Equals(r.Name, "Memory", StringComparison.OrdinalIgnoreCase)
            ? Strings.T("Sensor.MemoryUsed", lang)
            : r.Name;
}

/// <summary>Что с библиотекой датчиков: запустилась ли, есть ли драйвер, права.</summary>
public sealed record SensorStatus(bool Started, string? Error, bool DriverInstalled, bool IsAdmin);

/// <summary>Источник датчиков: настоящий - LibreHardwareMonitor, в тестах - поддельный с шумом.</summary>
public interface ISensorSource : IDisposable
{
    SensorStatus Status { get; }
    IReadOnlyList<SensorReading> Read();
}

/// <summary>Точка графика: секунды от начала и значение.</summary>
public readonly record struct SensorPoint(double T, double Value);

/// <summary>
/// История датчиков за последние <see cref="Window"/> секунд. Память ограничена ВСЕГДА:
/// у каждого ряда не больше <see cref="Capacity"/> точек, а ряд, который не обновлялся
/// дольше окна, удаляется (датчик пропал - его история не копится вечно). Закон
/// SensorHistoryLaws гоняет два часа ускоренного времени.
/// </summary>
public sealed class SensorHistory
{
    private sealed class Series
    {
        public SensorReading Last = null!;
        public readonly Queue<SensorPoint> Points = new();
        public double LastSeen;
        public double Min = double.PositiveInfinity, Max = double.NegativeInfinity;
    }

    private readonly Dictionary<string, Series> _series = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();

    public SensorHistory(double windowSeconds = 300, int capacity = 600)
    {
        Window = windowSeconds > 0 && double.IsFinite(windowSeconds) ? windowSeconds : 300;
        Capacity = Math.Max(2, capacity);
    }

    public double Window { get; }
    public int Capacity { get; }
    public double Now { get; private set; } = double.NegativeInfinity;

    public int SeriesCount => _series.Count;

    public int TotalPoints => _series.Values.Sum(s => s.Points.Count);

    /// <summary>Порядок появления датчиков (так их и показывать: не прыгают).</summary>
    public IReadOnlyList<string> Ids => _order;

    /// <summary>
    /// Добавить показания момента <paramref name="t"/> (секунды). Время назад (часы
    /// перевели, кадр опоздал) - кадр пропускается. NaN и бесконечность - пропуск точки.
    /// </summary>
    public void Add(double t, IEnumerable<SensorReading> readings)
    {
        if (!double.IsFinite(t) || t < Now) return;
        Now = t;
        foreach (var r in readings)
        {
            if (r is null || string.IsNullOrEmpty(r.Id)) continue;
            if (!_series.TryGetValue(r.Id, out var s))
            {
                s = new Series();
                _series[r.Id] = s;
                _order.Add(r.Id);
            }
            s.Last = r;
            s.LastSeen = t;
            if (r.Value is { } v && double.IsFinite(v))
            {
                s.Points.Enqueue(new SensorPoint(t, v));
                if (v < s.Min) s.Min = v;
                if (v > s.Max) s.Max = v;
            }
            if (s.Points.Count > Capacity)
            {
                while (s.Points.Count > Capacity) s.Points.Dequeue();
                Recount(s); // ушедшая точка могла быть минимумом или максимумом
            }
        }
        Trim();
    }

    private void Trim()
    {
        var cutoff = Now - Window;
        List<string>? dead = null;
        foreach (var (id, s) in _series)
        {
            var removed = false;
            while (s.Points.Count > 0 && s.Points.Peek().T < cutoff)
            {
                s.Points.Dequeue();
                removed = true;
            }
            if (removed) Recount(s);
            if (s.LastSeen < cutoff) (dead ??= new()).Add(id);
        }
        if (dead is null) return;
        foreach (var id in dead)
        {
            _series.Remove(id);
            _order.Remove(id);
        }
    }

    private static void Recount(Series s)
    {
        s.Min = double.PositiveInfinity;
        s.Max = double.NegativeInfinity;
        foreach (var p in s.Points)
        {
            if (p.Value < s.Min) s.Min = p.Value;
            if (p.Value > s.Max) s.Max = p.Value;
        }
    }

    public IReadOnlyList<SensorPoint> Points(string id) =>
        _series.TryGetValue(id, out var s) ? s.Points.ToArray() : Array.Empty<SensorPoint>();

    public SensorReading? Last(string id) => _series.TryGetValue(id, out var s) ? s.Last : null;

    /// <summary>Наименьшее и наибольшее за окно; точек нет - null.</summary>
    public (double Min, double Max)? Range(string id) =>
        _series.TryGetValue(id, out var s) && s.Points.Count > 0 ? (s.Min, s.Max) : null;
}

/// <summary>Предупреждение о перегреве: один раз на эпизод.</summary>
public sealed record OverheatAlert(SensorReading Sensor, double Limit);

/// <summary>
/// Перегрев по порогам типа устройства. Эпизод начинается, когда температура достигла
/// порога, и кончается, только когда она опустилась ниже «порог - гистерезис»: дрожание
/// около порога не даёт десяти предупреждений подряд. Молчащий датчик (null) эпизод
/// не кончает.
/// </summary>
public sealed class OverheatMonitor
{
    private readonly HashSet<string> _hot = new(StringComparer.Ordinal);

    public OverheatMonitor(Settings.Thresholds limits, double hysteresis = 5)
    {
        Limits = limits;
        Hysteresis = hysteresis >= 0 && double.IsFinite(hysteresis) ? hysteresis : 5;
    }

    public Settings.Thresholds Limits { get; set; }
    public double Hysteresis { get; }

    public IReadOnlyCollection<string> Hot => _hot;

    public double? LimitFor(DeviceKind kind) => kind switch
    {
        DeviceKind.Cpu => Limits.Cpu,
        DeviceKind.Gpu => Limits.Gpu,
        DeviceKind.Storage => Limits.Storage,
        DeviceKind.Board => Limits.Board,
        _ => null,
    };

    /// <summary>Новые предупреждения этого кадра (только начала эпизодов).</summary>
    public IReadOnlyList<OverheatAlert> Check(IEnumerable<SensorReading> readings)
    {
        var alerts = new List<OverheatAlert>();
        foreach (var r in readings)
        {
            if (r is null || r.Kind != SensorKind.Temperature || r.Value is not { } v || !double.IsFinite(v)) continue;
            if (SensorRules.IsThreshold(r.Name)) continue;
            if (LimitFor(r.DeviceKind) is not { } limit) continue;
            if (_hot.Contains(r.Id))
            {
                if (v < limit - Hysteresis) _hot.Remove(r.Id);
            }
            else if (v >= limit)
            {
                _hot.Add(r.Id);
                alerts.Add(new OverheatAlert(r, limit));
            }
        }
        return alerts;
    }
}
