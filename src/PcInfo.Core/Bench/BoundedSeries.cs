using PcInfo.Core.Sensors;

namespace PcInfo.Core.Bench;

/// <summary>
/// Ряд точек долгого прогона («без ограничения» по времени): не больше <see cref="Capacity"/> точек - когда
/// места нет, старшая половина прореживается через одну. Память ограничена при любой длительности (закон).
/// </summary>
public sealed class BoundedSeries
{
    private readonly List<SensorPoint> _points = new();

    public BoundedSeries(int capacity = 7200) => Capacity = Math.Max(16, capacity);

    public int Capacity { get; }
    public IReadOnlyList<SensorPoint> Points => _points;

    public void Add(double t, double? value)
    {
        if (value is not { } v || !double.IsFinite(v) || !double.IsFinite(t)) return;
        if (_points.Count > 0 && t < _points[^1].T) return;
        _points.Add(new SensorPoint(t, v));
        if (_points.Count <= Capacity) return;
        var half = _points.Count / 2;
        var kept = new List<SensorPoint>(_points.Count);
        for (var i = 0; i < half; i += 2) kept.Add(_points[i]);
        kept.AddRange(_points.Skip(half));
        _points.Clear();
        _points.AddRange(kept);
    }

    public SensorPoint[] ToArray() => _points.ToArray();

    public void Clear() => _points.Clear();

    public double? Max => _points.Count == 0 ? null : _points.Max(p => p.Value);
}
