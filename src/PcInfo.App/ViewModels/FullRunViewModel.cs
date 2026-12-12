using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Core.Report;
using PcInfo.Core.Sensors;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Этап 9: «Полный прогон» одной кнопкой - стресс процессора 2 мин, счёт процессора, кэш и память, диск, 3D и
/// вычисления видеокарты, стресс видеокарты 2 мин; общий балл и части (процессор, память, диск, видеокарта) как
/// AnTuTu; отчёт в файл HTML с графиками и PNG - без серийников и имён.
/// </summary>
public sealed partial class FullRunViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _cancel;

    public FullRunViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCard();
    }

    /// <summary>Карточка общего балла: последний полный или быстрый прогон и прошлый того же вида (null - прогонов не было).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCard), nameof(CardKind))] private ScoreCardData? _card;

    /// <summary>Подпись рядом с числом: «полный прогон 12.12.2026 14:30» или «быстрый прогон ...».</summary>
    public string CardKind => Card is { } c ? Strings.F(c.IsQuick ? "Card.Quick" : "Card.Full", Loc.Instance.Lang, c.WhenText) : "";

    public bool HasCard => Card is not null;

    /// <summary>Перечитать карточку из истории (после прогона, при смене языка, при открытии раздела).</summary>
    public void RefreshCard()
    {
        var (latest, prev) = ScoreCard.Pick(_main.BenchHistory.Records);
        Card = ScoreCard.Build(latest, prev, Loc.Instance.Lang);
    }

    [ObservableProperty] private bool _isRunning;

    private TestGate? _testGate;

    /// <summary>Один тест за раз (этап 10): общий для раздела замок; null - без замка (законы модели отдельно).</summary>
    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    public const string GateName = "full";

    /// <summary>Кнопка запуска доступна: этот тест не идёт и не идёт никакой другой.</summary>
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStart));
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "";

    /// <summary>Стресс процессора и видеокарты в полном прогоне (по заданию - 2 минуты; законы - доли секунды).</summary>
    public TimeSpan StressTime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Секунд трассировки на процессор и на видеокарту в прогоне (законы - доли).</summary>
    public double RaySeconds { get; set; } = 10;

    /// <summary>Срок стрессов в быстром прогоне (Алексей 30.10: «добавить и быстрый»).</summary>
    public static readonly TimeSpan QuickStressTime = TimeSpan.FromSeconds(30);

    /// <summary>Идёт быстрый прогон: стрессы по 30 с, запись в историю - отдельным тестом (с полным не сравнивается).</summary>
    [ObservableProperty] private bool _isQuick;

    [RelayCommand]
    public async Task RunQuickAsync()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        var keep = StressTime;
        IsQuick = true;
        StressTime = QuickStressTime;
        try { await RunAsync(); }
        finally { StressTime = keep; IsQuick = false; }
    }

    public PointParts? LastParts { get; private set; }
    public BenchReportData? LastReport { get; private set; }
    public bool HasReport => LastReport is not null;

    private static readonly string[] Stages = { "Full.Stage.CpuStress", "Full.Stage.Score", "Full.Stage.Cache", "Full.Stage.Disk", "Full.Stage.Gpu3D", "Full.Stage.GpuCompute", "Full.Stage.Ray", "Full.Stage.GpuStress" };

    [RelayCommand]
    public async Task RunAsync()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        IsRunning = true;
        _cancel = false;
        Status = "";
        var lang = Loc.Instance.Lang;
        var metrics = new Dictionary<string, double>();
        try
        {
            for (var i = 0; i < Stages.Length && !_cancel; i++)
            {
                StageText = Strings.F("Full.Stage", Loc.Instance.Lang, i + 1, Stages.Length, Strings.T(Stages[i], Loc.Instance.Lang));
                Progress = (double)i / Stages.Length;
                await RunStage(i, metrics);
            }
            Progress = 1;
            if (_cancel) { Status = Strings.T("Tests.Cancelled", lang); return; }
            var derived = Points.Derive(metrics);
            var parts = Points.PartsOf(derived);
            LastParts = parts;
            var record = new BenchRecord(IsQuick ? ScoreCard.QuickId : ScoreCard.FullId, _main.Services.WallClock(),
                derived.Where(kv => double.IsFinite(kv.Value) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value), parts.Total);
            _main.BenchHistory.Add(record);
            RefreshCard();
            LastReport = BuildReport(parts, record.When);
            OnPropertyChanged(nameof(HasReport));
            Status = Strings.T("Tests.Done", Loc.Instance.Lang);
        }
        finally
        {
            if (Gate is not null) Gate.Delegate = null;
            IsRunning = false;
            StageText = "";
        }
    }

    private async Task RunStage(int i, Dictionary<string, double> m)
    {
        // на время шага прогон разрешает ровно один тест - тот, что запускает сам
        if (Gate is not null) Gate.Delegate = i switch { 0 => StressViewModel.GateName, 1 or 2 => PerfViewModel.GateName, 3 => TestsViewModel.GateName, 6 => RayViewModel.GateName, _ => GpuViewModel.GateName };
        void Take(BenchRecord? r) { if (r is not null) foreach (var (k, v) in r.Metrics) m[k] = v; }
        BenchRecord? Last(string id) => _main.BenchHistory.Records.LastOrDefault(r => r.TestId == id);
        switch (i)
        {
            case 0:
                _main.Stress.DurationOverride = StressTime;
                _main.Stress.Start();
                while (_main.Stress.IsRunning)
                {
                    if (_cancel) _main.Stress.Stop();
                    _main.Stress.Tick();
                    await Task.Delay(100);
                }
                _main.Stress.DurationOverride = null;
                Take(_main.Stress.LastRecord);
                break;
            case 1: await _main.Perf.RunScoreAsync(); Take(Last("cpu.score")); break;
            case 2: await _main.Perf.RunCacheAsync(); Take(Last("mem.cache")); break;
            case 3: await _main.Tests.RunDiskAsync(); Take(Last("disk")); break;
            case 4: if (_main.Gpu.HasGpu) { await _main.Gpu.Run3DAsync(); Take(Last("gpu.3d")); } break;
            case 5: if (_main.Gpu.HasGpu) { await _main.Gpu.RunComputeAsync(); Take(Last("gpu.compute")); } break;
            case 6:
                var (cs, gs) = (_main.Ray.CpuSeconds, _main.Ray.GpuSeconds);
                _main.Ray.CpuSeconds = _main.Ray.GpuSeconds = RaySeconds;
                try { await _main.Ray.RunAsync(); }
                finally { (_main.Ray.CpuSeconds, _main.Ray.GpuSeconds) = (cs, gs); }
                Take(Last("rt"));
                break;
            case 7:
                if (!_main.Gpu.HasGpu) break;
                _main.Gpu.DurationOverride = StressTime;
                _main.Gpu.StartStress(false);
                while (_main.Gpu.IsStressing)
                {
                    if (_cancel) _main.Gpu.StopStress();
                    _main.Gpu.Tick();
                    await Task.Delay(100);
                }
                _main.Gpu.DurationOverride = null;
                Take(Last("gpu.stress"));
                break;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cancel = true;
        _main.Stress.Stop();
        _main.Perf.Cancel();
        _main.Tests.Cancel();
        _main.Gpu.Cancel();
        _main.Ray.Cancel();
    }

    /// <summary>Данные отчёта: модели, части, все строки результатов, графики стресса.</summary>
    public BenchReportData BuildReport(PointParts parts, DateTime when)
    {
        var lang = Loc.Instance.Lang;
        var snap = _main.Hardware.Snapshot;
        var cpu = snap?.Cpus.FirstOrDefault()?.Name;
        var gpu = snap?.Gpus.FirstOrDefault()?.Name;
        var mem = snap?.Memory.TotalBytes is { } tb ? Units.Bytes(tb, lang) : null;
        var t = _main.Tables;
        var tables = new List<(string, ResultTable)>();
        void Add(string key, TableSlot slot) { if (slot.Table is { PrevOnly: false } x) tables.Add((Strings.T(key, lang), x)); }
        Add("Stress.Title", t.Stress);
        Add("Score.Title", t.CpuScore);
        Add("Cache.Title", t.Cache);
        Add("Tests.Disk", t.Disk);
        Add("Gpu.Run3D", t.GpuScenes);
        Add("Gpu.RunCompute", t.GpuCompute);
        Add("Ray.Title", t.Ray);
        Add("Gpu.Stress", t.GpuStress);
        var charts = new List<(string, IReadOnlyList<SensorPoint>, string)>
        {
            (Strings.T("Stress.Chart.Clock", lang) + " · " + Strings.T("Device.Cpu", lang), _main.Stress.ClockPoints, lang == Lang.Ru ? "МГц" : "MHz"),
            (Strings.T("Stress.Chart.Temp", lang) + " · " + Strings.T("Device.Cpu", lang), _main.Stress.TempPoints, "°C"),
            (Strings.T("Gpu.Chart.Fps", lang) + " · " + Strings.T("Device.Gpu", lang), _main.Gpu.FpsPoints, "FPS"),
            (Strings.T("Stress.Chart.Temp", lang) + " · " + Strings.T("Device.Gpu", lang), _main.Gpu.TempPoints, "°C"),
        };
        return new BenchReportData(_main.Version, when, cpu, gpu, mem, parts, tables, charts);
    }

    /// <summary>Записать отчёт HTML (вычищен от серийников и имён этого ПК).</summary>
    public void SaveHtml(string path)
    {
        if (LastReport is not { } r) return;
        System.IO.File.WriteAllText(path, BenchReport.Html(r, Loc.Instance.Lang, Privacy.LocalSecrets()));
    }
}

/// <summary>Строка истории: тест, дата, главное число; выбор - до двух для сравнения.</summary>
public sealed partial class HistoryRowVm(BenchRecord record, string title, string summary) : ObservableObject
{
    public BenchRecord Record { get; } = record;
    public string Title { get; } = title;
    public string Summary { get; } = summary;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>История прогонов (этап 9): список всех, сравнение любых двух одного теста.</summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly BenchHistory _history;

    public HistoryViewModel(BenchHistory history) => _history = history;

    public ObservableCollection<HistoryRowVm> Rows { get; } = new();
    [ObservableProperty] private IReadOnlyList<InfoRow> _compareRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _compareNote = "";
    [ObservableProperty] private bool _isEmpty = true;

    /// <summary>Перечитать историю (новые сверху).</summary>
    [RelayCommand]
    public void Refresh()
    {
        var lang = Loc.Instance.Lang;
        var selected = Rows.Where(r => r.IsSelected).Select(r => r.Record).ToHashSet();
        Rows.Clear();
        foreach (var r in _history.Records.Reverse())
        {
            var row = new HistoryRowVm(r, TestName(r.TestId, lang) + " · " + r.When.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                Summary(r, lang)) { IsSelected = selected.Contains(r) };
            Rows.Add(row);
        }
        IsEmpty = Rows.Count == 0;
        Compare();
    }

    /// <summary>Щелчок по строке: выбрать / снять; выбрано больше двух - снимается самый старый выбор.</summary>
    [RelayCommand]
    public void Toggle(HistoryRowVm row)
    {
        row.IsSelected = !row.IsSelected;
        var chosen = Rows.Where(r => r.IsSelected).ToList();
        if (chosen.Count > 2) chosen.Where(r => r != row).OrderBy(r => r.Record.When).First().IsSelected = false;
        Compare();
    }

    private void Compare()
    {
        var lang = Loc.Instance.Lang;
        var chosen = Rows.Where(r => r.IsSelected).Select(r => r.Record).OrderBy(r => r.When).ToList();
        CompareRows = Array.Empty<InfoRow>();
        if (chosen.Count < 2) { CompareNote = Rows.Count == 0 ? "" : Strings.T("Hist.Pick", lang); return; }
        if (chosen[0].TestId != chosen[1].TestId) { CompareNote = Strings.T("Hist.Different", lang); return; }
        CompareNote = "";
        CompareRows = CompareRowsOf(chosen[0], chosen[1], lang);
    }

    public static IReadOnlyList<InfoRow> CompareRowsOf(BenchRecord a, BenchRecord b, Lang lang) =>
        BenchMetrics.Compare(a, b).Select(c => new InfoRow(MetricLabel(c.Key, lang),
            $"{FormatMetric(c.Key, c.Before, lang)} → {FormatMetric(c.Key, c.After, lang)} ({(c.Change >= 0 ? "+" : "")}{Units.Number(c.Change * 100, 1, lang)} %, "
            + (Math.Abs(c.Change) < 0.005 ? Strings.T("Cmp.Same", lang) : Strings.T(c.Better ? "Cmp.Better" : "Cmp.Worse", lang)) + ")")).ToList();

    public static string TestName(string id, Lang lang)
    {
        var key = id.StartsWith("cpu.stress", StringComparison.Ordinal) ? "cpu.stress" : id;
        var t = Strings.T("Hist.Test." + key, lang);
        return t.StartsWith("Hist.Test.", StringComparison.Ordinal) ? id : t;
    }

    public static string MetricLabel(string key, Lang lang)
    {
        var t = Strings.T("Metric." + key, lang);
        return !t.StartsWith("Metric.", StringComparison.Ordinal) ? t : BenchTables.MetricLabel(key, lang) ?? key;
    }

    private static string Summary(BenchRecord r, Lang lang) =>
        r.Score is { } s ? Strings.F("Hist.Score", lang, Units.Grouped(s, lang))
        : string.Join(" · ", r.Metrics.Take(2).Select(kv => MetricLabel(kv.Key, lang) + " " + FormatMetric(kv.Key, kv.Value, lang)));

    /// <summary>Число метрики по её смыслу: скорости памяти и диска - «ГБ/с», задержки - «нс», остальное - числом.</summary>
    public static string FormatMetric(string key, double v, Lang lang)
    {
        if (Strings.T("Metric." + key, lang).StartsWith("Metric.", StringComparison.Ordinal) && BenchTables.MetricValue(key, v, lang) is { } tv) return tv;
        if ((key.StartsWith("mem.", StringComparison.Ordinal) || key.StartsWith("disk.", StringComparison.Ordinal))
            && (key.EndsWith(".read", StringComparison.Ordinal) || key.EndsWith(".write", StringComparison.Ordinal) || key.EndsWith(".copy", StringComparison.Ordinal)))
            return Units.Rate(v, lang);
        if (key.EndsWith(".latency", StringComparison.Ordinal)) return Units.Number(v, 1, lang) + (lang == Lang.Ru ? " нс" : " ns");
        return Units.Number(v, Math.Abs(v) >= 100 ? 0 : 1, lang);
    }
}
