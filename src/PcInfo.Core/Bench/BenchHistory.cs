using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcInfo.Core.Bench;

/// <summary>
/// Один прогон теста: какой тест, когда, числа (метрики) и балл. Метрики - по ключам «cpu.ops», «mem.read» и т.п.;
/// у каждого ключа своё направление «больше - лучше» или «меньше - лучше» (<see cref="BenchMetrics.HigherIsBetter"/>).
/// В записи нет ничего личного: ни имени ПК, ни серийников - только числа и модели.
/// </summary>
public sealed record BenchRecord(string TestId, DateTime When, IReadOnlyDictionary<string, double> Metrics, double? Score = null,
    string? Note = null);

/// <summary>Сравнение одной метрики двух прогонов: было, стало, изменение (стало/было - 1) и «лучше ли».</summary>
public sealed record MetricChange(string Key, double Before, double After, double Change, bool Better);

public static class BenchMetrics
{
    /// <summary>Меньше - лучше: задержки, время, температура, падение частоты, ошибки.</summary>
    public static bool HigherIsBetter(string key) =>
        !(key.Contains("latency", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".ms", StringComparison.OrdinalIgnoreCase)
          || key.Contains("temp", StringComparison.OrdinalIgnoreCase) || key.Contains("drop", StringComparison.OrdinalIgnoreCase)
          || key.Contains("errors", StringComparison.OrdinalIgnoreCase) || key.Contains("jitter", StringComparison.OrdinalIgnoreCase)
          || key.Contains("missed", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Сравнение двух прогонов по общим метрикам. Симметрично (закон): изменение b к a и a к b связаны
    /// (1 + x)(1 + y) = 1, а «лучше» у них противоположное (кроме равных).
    /// </summary>
    public static IReadOnlyList<MetricChange> Compare(BenchRecord before, BenchRecord after)
    {
        var list = new List<MetricChange>();
        foreach (var (key, a) in before.Metrics.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (!after.Metrics.TryGetValue(key, out var b) || !double.IsFinite(a) || !double.IsFinite(b) || a <= 0 || b <= 0) continue;
            var change = b / a - 1;
            var better = change != 0 && (change > 0 == HigherIsBetter(key));
            list.Add(new MetricChange(key, a, b, change, better));
        }
        return list;
    }
}

/// <summary>
/// История прогонов - один JSON-файл (%APPDATA%\PcInfo\bench\history.json). Битый файл не роняет программу:
/// он откладывается рядом («.broken») и история начинается заново (закон). Запись - через временный файл.
/// Хранится не больше <see cref="MaxRecords"/> последних прогонов.
/// </summary>
public sealed class BenchHistory
{
    public const int MaxRecords = 500;
    private readonly string? _path;
    private readonly List<BenchRecord> _records = new();

    public BenchHistory(string? path)
    {
        _path = path;
        Load();
    }

    public static string? DefaultPath()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "PcInfo", "bench", "history.json");
        }
        catch { return null; }
    }

    public IReadOnlyList<BenchRecord> Records => _records;

    /// <summary>Был ли файл битым при загрузке (отложен в «.broken»).</summary>
    public bool WasBroken { get; private set; }

    public BenchRecord? Last(string testId, BenchRecord? except = null) =>
        _records.LastOrDefault(r => r.TestId == testId && !ReferenceEquals(r, except));

    private readonly HashSet<BenchRecord> _session = new(ReferenceEqualityComparer.Instance);

    /// <summary>Прогон добавлен (таблицы карточек перестраиваются сами).</summary>
    public event Action<BenchRecord>? Added;

    /// <summary>Запись сделана в этом сеансе программы (а не прочитана из файла).</summary>
    public bool IsSession(BenchRecord r) => _session.Contains(r);

    /// <summary>
    /// Для таблицы теста: этот прогон (последний за сеанс, иначе null) и прошлый (перед ним; нет этого - последний из файла).
    /// Тест - точное имя или его разновидность через точку («cpu.stress» берёт и «cpu.stress.int»).
    /// </summary>
    public (BenchRecord? Current, BenchRecord? Previous) CurrentAndPrevious(string testId)
    {
        bool Match(BenchRecord r) => r.TestId == testId || r.TestId.StartsWith(testId + ".", StringComparison.Ordinal);
        var all = _records.Where(Match).ToList();
        if (all.Count == 0) return (null, null);
        var last = all[^1];
        if (!_session.Contains(last)) return (null, last);
        return (last, all.Count > 1 ? all[^2] : null);
    }

    public void Add(BenchRecord r)
    {
        _records.Add(r);
        _session.Add(r);
        if (_records.Count > MaxRecords) _records.RemoveRange(0, _records.Count - MaxRecords);
        Save();
        Added?.Invoke(r);
    }

    public void Clear()
    {
        _records.Clear();
        Save();
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? throw new JsonException("не объект");
            foreach (var n in root["runs"] as JsonArray ?? throw new JsonException("нет runs"))
            {
                if (n is not JsonObject o) continue;
                var id = o["test"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(id)) continue;
                var when = o["when"]?.GetValue<DateTime>() ?? DateTime.MinValue;
                var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
                if (o["metrics"] is JsonObject m)
                    foreach (var (k, v) in m)
                        if (v is JsonValue jv && jv.TryGetValue<double>(out var d) && double.IsFinite(d)) metrics[k] = d;
                double? score = o["score"] is JsonValue sv && sv.TryGetValue<double>(out var s) && double.IsFinite(s) ? s : null;
                _records.Add(new BenchRecord(id, when, metrics, score, o["note"]?.GetValue<string>()));
            }
            if (_records.Count > MaxRecords) _records.RemoveRange(0, _records.Count - MaxRecords);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            WasBroken = true;
            _records.Clear();
            try { File.Move(_path, _path + ".broken", overwrite: true); }
            catch { /* отложить не вышло - просто начнём заново, файл перезапишется */ }
        }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var runs = new JsonArray();
            foreach (var r in _records)
            {
                var m = new JsonObject();
                foreach (var (k, v) in r.Metrics) if (double.IsFinite(v)) m[k] = v;
                var o = new JsonObject { ["test"] = r.TestId, ["when"] = r.When, ["metrics"] = m };
                if (r.Score is { } s && double.IsFinite(s)) o["score"] = s;
                if (r.Note is not null) o["note"] = r.Note;
                runs.Add(o);
            }
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, new JsonObject { ["version"] = 1, ["runs"] = runs }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* история не записалась - прогон всё равно показан */ }
    }
}
