using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Core.Overview;
using PcInfo.Core.Sensors;

namespace PcInfo.App.ViewModels;

/// <summary>Вариант выбора кнопкой-«чипом» (вид нагрузки, длительность).</summary>
public sealed partial class ChoiceOption(string key, string text) : ObservableObject
{
    public string Key { get; } = key;
    [ObservableProperty] private string _text = text;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>
/// Этап 6: стресс процессора и троттлинг. Нагрузка - все логические ядра, вид (целые / дробные AVX2 / смешанный) и
/// срок (5 / 15 / 30 мин / без ограничения) выбираются; останавливает только «Стоп» или срок (решение Алексея 25.10).
/// Пока идёт - датчики опрашиваются раз в 0,5 с, живые графики частоты, загрузки, температуры и мощности. Итог -
/// троттлинг да/нет, на сколько %, через сколько секунд, причина; прогон пишется в историю и сравнивается с прошлым
/// прогоном того же теста.
/// </summary>
public sealed partial class StressViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly SensorsViewModel _sensors;
    private readonly BenchHistory _history;
    private StressSession? _session;
    private DispatcherTimer? _timer;
    private double _t0 = double.NaN;
    private BenchRecord? _previous;
    private readonly BoundedSeries _clock = new(), _load = new(), _temp = new(), _power = new(), _fan = new();

    /// <summary>Сроки: 2 / 5 / 15 / 30 мин / без ограничения (этап 10: добавлено «2 мин»); по умолчанию 5.</summary>
    public static readonly int[] DurationMinutes = { 2, 5, 15, 30, 0 };

    /// <summary>Окно графиков, как в Диспетчере задач: фиксированное, новая точка у правого края, история уходит влево.</summary>
    public const double ChartSeconds = 60;

    public StressViewModel(AppServices services, SensorsViewModel sensors, BenchHistory history)
    {
        _services = services;
        _sensors = sensors;
        _history = history;
        Kinds = Enum.GetValues<StressKind>().Select(k => new ChoiceOption(k.ToString(), "")).ToList();
        Durations = DurationMinutes.Select(m => new ChoiceOption(m.ToString(System.Globalization.CultureInfo.InvariantCulture), "")).ToList();
        Kinds[2].IsChecked = true;
        Durations[1].IsChecked = true;
        Relabel();
        _sensors.Applied += OnFrame;
        Loc.Instance.Changed += Relabel;
    }

    public IReadOnlyList<ChoiceOption> Kinds { get; private set; }
    public IReadOnlyList<ChoiceOption> Durations { get; private set; }

    [ObservableProperty] private bool _isRunning;

    private TestGate? _testGate;

    /// <summary>Один тест за раз (этап 10): общий для раздела замок; null - без замка (законы модели отдельно).</summary>
    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    public const string GateName = "cpu.stress";

    /// <summary>Кнопка запуска доступна: этот тест не идёт и не идёт никакой другой.</summary>
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStart));
    [ObservableProperty] private string _elapsedText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IReadOnlyList<SensorPoint> _clockPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _loadPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _tempPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _powerPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private double _chartNow;
    /// <summary>Часы в момент ChartNow: по ним подсказка графика пишет время точки ЧЧ:ММ:СС (и после конца теста).</summary>
    [ObservableProperty] private DateTime _chartWall = DateTime.MinValue;

    /// <summary>Есть что рисовать (графики показываются, когда стресс шёл).</summary>
    public bool HasCharts => ClockPoints.Count + LoadPoints.Count + TempPoints.Count + PowerPoints.Count > 0;
    partial void OnClockPointsChanged(IReadOnlyList<SensorPoint> value) => OnPropertyChanged(nameof(HasCharts));
    partial void OnLoadPointsChanged(IReadOnlyList<SensorPoint> value) => OnPropertyChanged(nameof(HasCharts));
    [ObservableProperty] private double _chartWindow = 60;
    [ObservableProperty] private IReadOnlyList<InfoRow> _resultRows = Array.Empty<InfoRow>();

    /// <summary>Разбор «температура в начале стресса выше, чем потом» (замечание Алексея 30.10).</summary>
    [ObservableProperty] private string _tempStartText = "";

    public TempStartResult? LastTempStart { get; private set; }

    /// <summary>Вывод о троттлинге одной строкой над таблицей («Троттлинг: нет» / «частота упала на ...»).</summary>
    [ObservableProperty] private string _throttleText = "";
    [ObservableProperty] private string _compareText = "";
    [ObservableProperty] private string _liveText = "";

    public StressKind SelectedKind => Enum.TryParse<StressKind>(Kinds.FirstOrDefault(k => k.IsChecked)?.Key, out var k) ? k : StressKind.Mixed;

    public TimeSpan? SelectedDuration =>
        int.TryParse(Durations.FirstOrDefault(d => d.IsChecked)?.Key, out var m) && m > 0 ? TimeSpan.FromMinutes(m) : null;

    /// <summary>Сколько потоков (по умолчанию все логические процессоры; законы ставят 1-2).</summary>
    public int Threads { get; set; } = Environment.ProcessorCount;

    /// <summary>Срок вместо выбранного (законы и полный прогон: секунды, 2 минуты).</summary>
    public TimeSpan? DurationOverride { get; set; }

    /// <summary>Срок идущего (или последнего) прогона - то, что дошло до самого теста.</summary>
    public TimeSpan? RunningDuration => _session?.Duration;

    /// <summary>Приоритет потоков (законы - пониженный).</summary>
    public ThreadPriority Priority { get; set; } = ThreadPriority.Normal;

    public ThrottleResult? LastResult { get; private set; }
    public BenchRecord? LastRecord { get; private set; }
    public StressSession? Session => _session;

    /// <summary>Прогон закончился (полный прогон ждёт это событие).</summary>
    public event Action<BenchRecord>? Finished;

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        foreach (var k in Kinds) k.Text = Strings.T("Stress.Kind." + k.Key, lang);
        foreach (var d in Durations) d.Text = d.Key == "0" ? Strings.T("Stress.Unlimited", lang) : Strings.F("Stress.Minutes", lang, d.Key);
        if (LastResult is { } r && LastRecord is { } rec) ShowResult(r, rec, lang, _previous);
    }

    [RelayCommand]
    private void SelectKind(ChoiceOption o)
    {
        foreach (var x in Kinds) x.IsChecked = x == o;
    }

    [RelayCommand]
    private void SelectDuration(ChoiceOption o)
    {
        foreach (var x in Durations) x.IsChecked = x == o;
    }

    [RelayCommand]
    public void Start()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        foreach (var s in new[] { _clock, _load, _temp, _power, _fan }) s.Clear();
        TempStartText = "";
        ClockPoints = LoadPoints = TempPoints = PowerPoints = Array.Empty<SensorPoint>();
        _t0 = double.NaN;
        ResultRows = Array.Empty<InfoRow>();
        ThrottleText = "";
        CompareText = "";
        LastResult = null;
        _session = new StressSession(SelectedKind, Math.Max(1, Threads), DurationOverride ?? SelectedDuration, Priority);
        _session.Start();
        IsRunning = true;
        Status = Strings.F("Stress.Running", Loc.Instance.Lang, Strings.T("Stress.Kind." + SelectedKind, Loc.Instance.Lang), _session.ThreadCount);
        _sensors.SetFastPolling(true);
        if (_services.LiveSensors)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }
    }

    /// <summary>Раз в 0,5 с: время, конец срока (законы зовут напрямую).</summary>
    public void Tick()
    {
        if (_session is null || !IsRunning) return;
        var e = _session.Elapsed;
        ElapsedText = Strings.F("Stress.Elapsed", Loc.Instance.Lang, $"{(int)e.TotalMinutes}:{e.Seconds:00}");
        if (!_session.IsRunning) Finish(stopped: false);
    }

    private void OnFrame(double t, IReadOnlyList<SensorReading> readings)
    {
        if (!IsRunning) return;
        if (double.IsNaN(_t0)) _t0 = t;
        var rel = t - _t0;
        var cpu = OverviewBuilder.Build(null, readings, Loc.Instance.Lang)[0];
        var power = readings.Where(r => r.DeviceKind == DeviceKind.Cpu && r.Kind == SensorKind.Power && r.Value is > 0)
            .OrderByDescending(r => r.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)).Select(r => r.Value).FirstOrDefault();
        _clock.Add(rel, cpu.ClockMhz);
        _load.Add(rel, cpu.Percent);
        _temp.Add(rel, cpu.TempC);
        _power.Add(rel, power);
        // обороты вентиляторов процессора и платы (наибольшие) - для разбора «температура в начале выше»
        var fan = readings.Where(r => r.Kind == SensorKind.Fan && r.DeviceKind != DeviceKind.Gpu && r.Value is > 0).Select(r => r.Value).DefaultIfEmpty(null).Max();
        _fan.Add(rel, fan);
        ClockPoints = _clock.ToArray();
        LoadPoints = _load.ToArray();
        TempPoints = _temp.ToArray();
        PowerPoints = _power.ToArray();
        ChartNow = rel;
        ChartWindow = ChartSeconds;
        ChartWall = DateTime.Now;
        var lang = Loc.Instance.Lang;
        LiveText = string.Join(" · ", new[]
        {
            cpu.ClockMhz is { } c ? Units.Mhz((int)Math.Round(c), lang) : null,
            cpu.Percent is { } p ? Units.Number(p, 0, lang) + " %" : null,
            cpu.TempC is { } tc ? Units.Celsius(tc, lang) : null,
            power is { } w ? Units.Number(w, 0, lang) + (lang == Lang.Ru ? " Вт" : " W") : null,
        }.Where(x => x is not null));
    }

    [RelayCommand]
    public void Stop()
    {
        if (!IsRunning || _session is null) return;
        _session.Stop(TimeSpan.FromSeconds(1));
        Finish(stopped: true);
    }

    private void Finish(bool stopped)
    {
        _timer?.Stop();
        _timer = null;
        _sensors.SetFastPolling(false);
        var s = _session!;
        IsRunning = false;
        var lang = Loc.Instance.Lang;
        double? limit = null;
        try { limit = _sensors.Monitor.Limits.Cpu; } catch { /* без порога - причина по своему максимуму */ }
        var result = ThrottleAnalyzer.Analyze(_clock.Points, _temp.Points, _power.Points, limit);
        LastTempStart = TempStart.Analyze(_temp.Points, _fan.Points, _clock.Points);
        TempStartText = TempStart.Explain(LastTempStart, Loc.Instance.Lang) ?? "";
        var seconds = Math.Max(s.Elapsed.TotalSeconds, 1e-3);
        var metrics = new Dictionary<string, double> { ["cpu.ops"] = s.Ops / seconds, ["cpu.seconds"] = seconds, ["cpu.threads"] = s.ThreadCount };
        if (result.BaseMhz is { } b) metrics["cpu.clock.start"] = b;
        if (result.EndMhz is { } en && double.IsFinite(en)) metrics["cpu.clock.end"] = en;
        if (result.DropPercent is { } d && result.Throttled) metrics["cpu.drop"] = d;
        if (_temp.Max is { } tm) metrics["cpu.temp.max"] = tm;
        if (_power.Max is { } pm) metrics["cpu.power.max"] = pm;
        var record = new BenchRecord("cpu.stress." + s.Kind, _services.WallClock(), metrics,
            Note: stopped ? "stop" : "time");
        var previous = _history.Last(record.TestId);
        _history.Add(record);
        LastResult = result;
        LastRecord = record;
        _previous = previous;
        ShowResult(result, record, lang, previous);
        Status = Strings.T(stopped ? "Stress.Stopped" : "Stress.Done", lang);
        s.Dispose();
        _session = null;
        Finished?.Invoke(record);
    }

    private void ShowResult(ThrottleResult r, BenchRecord rec, Lang lang, BenchRecord? previous)
    {
        ResultRows = ResultRowsOf(r, rec, lang);
        ThrottleText = Strings.T("Stress.Throttling", lang) + ": " + Verdict(r, lang);
        CompareText = previous is null ? Strings.T("Stress.FirstRun", lang) : CompareLine(previous, rec, "cpu.ops", lang);
    }

    public static IReadOnlyList<InfoRow> ResultRowsOf(ThrottleResult r, BenchRecord rec, Lang lang)
    {
        string T(string k) => Strings.T(k, lang);
        var rows = new List<InfoRow>();
        var verdict = Verdict(r, lang);
        rows.Add(new InfoRow(T("Stress.Throttling"), verdict));
        if (r.BaseMhz is { } b && r.EndMhz is { } e && double.IsFinite(e))
            rows.Add(new InfoRow(T("Stress.Clock"), $"{Units.Mhz((int)Math.Round(b), lang)} → {Units.Mhz((int)Math.Round(e), lang)}"));
        if (rec.Metrics.TryGetValue("cpu.temp.max", out var tm)) rows.Add(new InfoRow(T("Stress.TempMax"), Units.Celsius(tm, lang)));
        if (rec.Metrics.TryGetValue("cpu.power.max", out var pm)) rows.Add(new InfoRow(T("Stress.PowerMax"), Units.Number(pm, 0, lang) + (lang == Lang.Ru ? " Вт" : " W")));
        if (rec.Metrics.TryGetValue("cpu.ops", out var ops)) rows.Add(new InfoRow(T("Stress.Ops"), Units.Number(ops, 0, lang)));
        if (rec.Metrics.TryGetValue("cpu.seconds", out var sec)) rows.Add(new InfoRow(T("Stress.Duration"), Units.Number(sec, 0, lang) + (lang == Lang.Ru ? " с" : " s")));
        return rows;
    }

    /// <summary>Вывод о троттлинге: нет данных о частоте / упала на X % через Y с, причина / нет.</summary>
    public static string Verdict(ThrottleResult r, Lang lang) =>
        r.Reason == ThrottleReason.NoData ? Strings.T("Stress.NoClock", lang)
        : r.Throttled ? Strings.F("Stress.Throttled", lang, Units.Number(r.DropPercent ?? 0, 1, lang), Units.Number(r.AfterSeconds ?? 0, 0, lang),
            Strings.T("Stress.Reason." + r.Reason, lang))
        : Strings.T("Stress.NotThrottled", lang);

    /// <summary>«Сравнение с прошлым прогоном: +3,1 % (лучше)».</summary>
    public static string CompareLine(BenchRecord previous, BenchRecord current, string key, Lang lang)
    {
        var c = BenchMetrics.Compare(previous, current).FirstOrDefault(x => x.Key == key);
        if (c is null) return Strings.T("Stress.FirstRun", lang);
        var pct = (c.Change >= 0 ? "+" : "") + Units.Number(c.Change * 100, 1, lang) + " %";
        var word = Math.Abs(c.Change) < 0.005 ? Strings.T("Cmp.Same", lang) : Strings.T(c.Better ? "Cmp.Better" : "Cmp.Worse", lang);
        return Strings.F("Stress.Compare", lang, pct, word, Units.Date(previous.When, lang));
    }

    public void Dispose()
    {
        _sensors.Applied -= OnFrame;
        Loc.Instance.Changed -= Relabel;
        _timer?.Stop();
        if (_session is not null)
        {
            _session.Dispose();
            _session = null;
            _sensors.SetFastPolling(false);
        }
    }
}
