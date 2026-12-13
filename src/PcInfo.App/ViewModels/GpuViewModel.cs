using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Gpu;
using PcInfo.Core.Hardware;
using PcInfo.Core.Overview;
using PcInfo.Core.Sensors;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Этапы 8 и 10: видеокарта на DirectX 11 - сцены реального времени (ночной город, кубики Рубика, частицы) в 1080p и
/// 1440p, средний FPS и 1 % низких, абсолютные баллы; вычисления (FP32, FP64 или «не поддерживается», память); стресс
/// видеокарты и совместный стресс с процессором (только «Стоп» или срок), троттлинг тем же анализатором, что у
/// процессора. Сцену видно в окне (выключатель «Показывать сцену», окно или весь экран, FPS поверх).
/// </summary>
public sealed partial class GpuViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly SensorsViewModel _sensors;
    private readonly BenchHistory _history;
    private CancellationTokenSource? _cts;
    private StressSession? _cpu;
    private Task? _gpuTask;
    private DispatcherTimer? _timer;
    private readonly BoundedSeries _fps = new(), _clock = new(), _temp = new(), _power = new(), _load = new();
    private long _frames;
    private double _frameMsSum;
    private readonly object _gate = new();
    private double _t0 = double.NaN;
    private readonly System.Diagnostics.Stopwatch _run = new();
    private BenchRecord? _prev3d, _prevCompute, _prevStress;
    private ISceneHost? _stressHost;

    public GpuViewModel(AppServices services, SensorsViewModel sensors, BenchHistory history)
    {
        _services = services;
        _sensors = sensors;
        _history = history;
        Durations = StressViewModel.DurationMinutes.Select(m => new ChoiceOption(m.ToString(System.Globalization.CultureInfo.InvariantCulture), "")).ToList();
        Durations[1].IsChecked = true;
        Relabel();
        _sensors.Applied += OnFrame;
        Loc.Instance.Changed += Relabel;
    }

    public IReadOnlyList<ChoiceOption> Durations { get; }
    [ObservableProperty] private IReadOnlyList<ChoiceOption> _adapters = Array.Empty<ChoiceOption>();
    [ObservableProperty] private bool _isRunning;

    private TestGate? _testGate;

    /// <summary>Один тест за раз (этап 10): общий для раздела замок; null - без замка (законы модели отдельно).</summary>
    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    public const string GateName = "gpu";

    /// <summary>Кнопка запуска доступна: этот тест не идёт и не идёт никакой другой.</summary>
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStart));
    [ObservableProperty] private bool _isStressing;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private string _compareText = "";

    /// <summary>Вывод о троттлинге после стресса одной строкой над таблицей.</summary>
    [ObservableProperty] private string _throttleText = "";
    [ObservableProperty] private string _liveText = "";
    [ObservableProperty] private IReadOnlyList<SensorPoint> _fpsPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _clockPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _tempPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _powerPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private double _chartNow;
    /// <summary>Часы в момент ChartNow: по ним подсказка графика пишет время точки ЧЧ:ММ:СС (и после конца теста).</summary>
    [ObservableProperty] private DateTime _chartWall = DateTime.MinValue;
    [ObservableProperty] private double _chartWindow = 60;

    public bool HasCharts => FpsPoints.Count + ClockPoints.Count > 0;
    partial void OnFpsPointsChanged(IReadOnlyList<SensorPoint> value) => OnPropertyChanged(nameof(HasCharts));

    /// <summary>Есть ли видеокарта для DirectX 11 (иначе карточка - с понятным сообщением).</summary>
    public bool HasGpu => Adapters.Count > 0;
    partial void OnAdaptersChanged(IReadOnlyList<ChoiceOption> value) => OnPropertyChanged(nameof(HasGpu));

    public double SceneSeconds { get; set; } = 3;
    public double ComputeSeconds { get; set; } = 0.5;
    /// <summary>Во сколько раз тяжелее кадр стресса (сэмплов на пиксель города): видеокарта занята вся, FPS ~30-60.</summary>
    public int StressLoad { get; set; } = 6;
    public int CpuThreads { get; set; } = Environment.ProcessorCount;
    public ThreadPriority CpuPriority { get; set; } = ThreadPriority.Normal;
    public TimeSpan? DurationOverride { get; set; }

    public IReadOnlyList<GpuSceneResult>? LastScenes { get; private set; }
    public GpuComputeResult? LastCompute { get; private set; }
    public ThrottleResult? LastThrottle { get; private set; }
    public bool LastWasCombined { get; private set; }

    public event Action<BenchRecord>? Finished;

    private IGpuBench? Bench => _services.Gpu;

    public int SelectedAdapter => int.TryParse(Adapters.FirstOrDefault(a => a.IsChecked)?.Key, out var i) ? i : IGpuBench.Warp;

    public TimeSpan? SelectedDuration =>
        int.TryParse(Durations.FirstOrDefault(d => d.IsChecked)?.Key, out var m) && m > 0 ? TimeSpan.FromMinutes(m) : null;

    /// <summary>Список видеокарт: настоящие, а программная (WARP) - только если настоящих нет.</summary>
    public void LoadAdapters()
    {
        IReadOnlyList<GpuAdapterInfo> list;
        try { list = Bench?.Adapters() ?? Array.Empty<GpuAdapterInfo>(); }
        catch { list = Array.Empty<GpuAdapterInfo>(); }
        var real = list.Where(a => !a.IsSoftware).ToList();
        var shown = real.Count > 0 ? real : list.ToList();
        var opts = shown.Select(a => new ChoiceOption(a.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Name)).ToList();
        if (opts.Count > 0) opts[0].IsChecked = true;
        Adapters = opts;
        if (opts.Count == 0) Status = Strings.T("Gpu.None", Loc.Instance.Lang);
    }

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        foreach (var d in Durations) d.Text = d.Key == "0" ? Strings.T("Stress.Unlimited", lang) : Strings.F("Stress.Minutes", lang, d.Key);
    }

    [RelayCommand]
    private void SelectAdapter(ChoiceOption o)
    {
        foreach (var x in Adapters) x.IsChecked = x == o;
    }

    [RelayCommand]
    private void SelectDuration(ChoiceOption o)
    {
        foreach (var x in Durations) x.IsChecked = x == o;
    }

    private async Task<T?> RunAsync<T>(string stageKey, Func<IGpuBench, int, CancellationToken, T> work) where T : class
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return null;
        var lang = Loc.Instance.Lang;
        if (Bench is not { } bench || !HasGpu) { Status = Strings.T("Gpu.None", lang); return null; }
        _cts = new CancellationTokenSource();
        IsRunning = true;
        Status = "";
        StageText = Strings.F("Tests.Running", lang, Strings.T(stageKey, lang));
        var adapter = SelectedAdapter;
        try
        {
            var token = _cts.Token;
            var r = await Task.Run(() => work(bench, adapter, token), token);
            Status = Strings.T("Tests.Done", lang);
            return r;
        }
        catch (OperationCanceledException) { Status = Strings.T("Tests.Cancelled", lang); }
        catch (GpuUnavailableException e) { Status = Strings.F("Gpu.Failed", lang, e.Message); }
        catch (Exception e) { Status = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
        }
        return null;
    }

    /// <summary>Показывать сцену в окне (этап 10, Алексей 30.10: «молча - плохо»; выключатель «Показывать сцену»).</summary>
    [ObservableProperty] private bool _showScene = true;

    /// <summary>Окно сцены на весь экран (иначе окно 960×540).</summary>
    [ObservableProperty] private bool _fullScreen;

    /// <summary>Создать окно сцены (ставит окно программы; законы - невидимое или поддельное). null - показывать негде.</summary>
    public Func<bool, ISceneHost>? SceneHostFactory { get; set; }

    /// <summary>Какая карточка идёт: 3d, compute, stress, rt (ход теста виден только в ней).</summary>
    [ObservableProperty] private string _runningPart = "";

    /// <summary>Разрешения сцен: 1080p и 1440p.</summary>
    public static IReadOnlyList<(string Key, int Width, int Height)> Resolutions => Points.Resolutions;

    private ISceneHost? OpenHost()
    {
        if (!ShowScene || SceneHostFactory is null) return null;
        try { return SceneHostFactory(FullScreen); }
        catch (Exception) { return null; }
    }

    [RelayCommand]
    public async Task Run3DAsync()
    {
        var seconds = SceneSeconds;
        var lang = Loc.Instance.Lang;
        RunningPart = "3d";
        var host = OpenHost();
        try
        {
            var r = await RunAsync("Gpu.3D", (b, a, ct) =>
            {
                var list = new List<GpuSceneResult>();
                foreach (var (res, w, h) in Resolutions)
                    for (var scene = 0; scene < GpuMath.Scenes.Length; scene++)
                    {
                        host?.SetTitle(Strings.T("Gpu.Scene." + GpuMath.Scenes[scene], lang) + " · " + w + "×" + h);
                        var f = GpuMath.Frames(b.RenderScene(a, new SceneRequest(scene, w, h, seconds), ct, null, host));
                        var pts = f.AvgFps * w * h / 1e6 * Points.SceneWeights[GpuMath.Scenes[scene]];
                        list.Add(new GpuSceneResult(GpuMath.Scenes[scene], res, f, pts));
                    }
                return list;
            });
            if (r is null) return;
            LastScenes = r;
            var metrics = new Dictionary<string, double>();
            foreach (var x in r)
            {
                metrics[$"gpu.{x.Scene}.{x.Resolution}.fps"] = x.Stats.AvgFps;
                metrics[$"gpu.{x.Scene}.{x.Resolution}.low"] = x.Stats.Low1Fps;
            }
            var total = r.Sum(x => x.Score);
            metrics["gpu.score"] = total;
            _prev3d = _history.Last("gpu.3d");
            var rec = new BenchRecord("gpu.3d", _services.WallClock(), metrics, total);
            _history.Add(rec);
            CompareText = _prev3d is null ? Strings.T("Stress.FirstRun", lang) : StressViewModel.CompareLine(_prev3d, rec, "gpu.score", lang);
        }
        finally
        {
            host?.Close();
            RunningPart = "";
        }
    }

    [RelayCommand]
    public async Task RunComputeAsync()
    {
        var seconds = ComputeSeconds;
        RunningPart = "compute";
        GpuComputeResult? r;
        try { r = await RunAsync("Gpu.Compute", (b, a, ct) => b.Compute(a, seconds, ct)); }
        finally { RunningPart = ""; }
        if (r is null) return;
        LastCompute = r;
        var metrics = new Dictionary<string, double> { ["gpu.fp32"] = r.Fp32Gflops, ["gpu.mem"] = r.MemoryGBps };
        if (r.Fp64Gflops is { } d) metrics["gpu.fp64"] = d;
        _prevCompute = _history.Last("gpu.compute");
        var rec = new BenchRecord("gpu.compute", _services.WallClock(), metrics);
        _history.Add(rec);
        CompareText = _prevCompute is null ? Strings.T("Stress.FirstRun", Loc.Instance.Lang) : StressViewModel.CompareLine(_prevCompute, rec, "gpu.fp32", Loc.Instance.Lang);
    }

    /// <summary>Стресс видеокарты; <paramref name="withCpu"/> - вместе со стрессом процессора (совместный).</summary>
    [RelayCommand]
    public void StartStress(bool withCpu)
    {
        var lang = Loc.Instance.Lang;
        if (IsRunning || IsStressing || !(Gate?.CanStart(GateName) ?? true)) return;
        if (Bench is not { } bench || !HasGpu) { Status = Strings.T("Gpu.None", lang); return; }
        foreach (var s in new[] { _fps, _clock, _temp, _power, _load }) s.Clear();
        FpsPoints = ClockPoints = TempPoints = PowerPoints = Array.Empty<SensorPoint>();
        // новый прогон - с нуля: раньше ChartNow оставался от прошлого (Math.Max), и линии нового начинались из середины
        ChartNow = 0;
        _t0 = double.NaN;
        ChartWindow = StressViewModel.ChartSeconds;
        _frames = 0;
        _frameMsSum = 0;
        LastWasCombined = withCpu;
        _cts = new CancellationTokenSource();
        var duration = DurationOverride ?? SelectedDuration;
        var seconds = duration?.TotalSeconds ?? double.MaxValue;
        var adapter = SelectedAdapter;
        var token = _cts.Token;
        var load = StressLoad;
        if (withCpu)
        {
            _cpu = new StressSession(StressKind.Mixed, Math.Max(1, CpuThreads), duration, CpuPriority);
            _cpu.Start();
        }
        _run.Restart();
        RunningPart = "stress";
        _stressHost = OpenHost();
        _stressHost?.SetTitle(Strings.T(withCpu ? "Gpu.Combined" : "Gpu.Stress", lang));
        var host = _stressHost;
        _gpuTask = Task.Run(() => bench.RenderScene(adapter, new SceneRequest(0, 1920, 1080, seconds, load), token, ms =>
        {
            lock (_gate) { _frames++; _frameMsSum += ms; }
        }, host), token);
        IsStressing = true;
        IsRunning = true;
        Status = Strings.T(withCpu ? "Gpu.Stress.CombinedRunning" : "Gpu.Stress.Running", lang);
        _sensors.SetFastPolling(true);
        if (_services.LiveSensors)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }
    }

    /// <summary>Раз в 0,5 с: FPS за прошедшие полсекунды, конец срока (законы зовут напрямую).</summary>
    public void Tick()
    {
        if (!IsStressing) return;
        if (_gpuTask is { IsCompleted: true }) { FinishStress(stopped: false); return; }
        double fps;
        lock (_gate)
        {
            fps = _frameMsSum > 0 ? _frames / (_frameMsSum / 1000) : 0;
            _frames = 0;
            _frameMsSum = 0;
        }
        var t = _run.Elapsed.TotalSeconds;
        if (fps > 0) _fps.Add(t, fps);
        FpsPoints = _fps.ToArray();
        ChartNow = Math.Max(ChartNow, t);
        ChartWindow = StressViewModel.ChartSeconds;
        ChartWall = DateTime.Now;
    }

    private void OnFrame(double t, IReadOnlyList<SensorReading> readings)
    {
        if (!IsStressing) return;
        if (double.IsNaN(_t0)) _t0 = t;
        var rel = t - _t0;
        var gpu = OverviewBuilder.Build(null, readings, Loc.Instance.Lang).FirstOrDefault(i => i.Kind == OverviewKind.Gpu);
        var power = readings.Where(r => r.DeviceKind == DeviceKind.Gpu && r.Kind == SensorKind.Power && r.Value is > 0)
            .OrderByDescending(r => r.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || r.Name.Contains("Power", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Value).FirstOrDefault();
        _clock.Add(rel, gpu?.ClockMhz);
        _temp.Add(rel, gpu?.TempC);
        _load.Add(rel, gpu?.Percent);
        _power.Add(rel, power);
        ClockPoints = _clock.ToArray();
        TempPoints = _temp.ToArray();
        PowerPoints = _power.ToArray();
        ChartNow = Math.Max(ChartNow, rel);
        ChartWall = DateTime.Now;
        var lang = Loc.Instance.Lang;
        LiveText = string.Join(" · ", new[]
        {
            _fps.Points.Count > 0 ? Units.Number(_fps.Points[^1].Value, 0, lang) + " FPS" : null,
            gpu?.Percent is { } p ? Units.Number(p, 0, lang) + " %" : null,
            gpu?.ClockMhz is { } c ? Units.Mhz((int)Math.Round(c), lang) : null,
            gpu?.TempC is { } tc ? Units.Celsius(tc, lang) : null,
            power is { } w ? Units.Number(w, 0, lang) + (lang == Lang.Ru ? " Вт" : " W") : null,
        }.Where(x => x is not null));
    }

    [RelayCommand]
    public void Cancel()
    {
        if (IsStressing) StopStress();
        else _cts?.Cancel();
    }

    [RelayCommand]
    public void StopStress()
    {
        if (!IsStressing) return;
        FinishStress(stopped: true);
    }

    private void FinishStress(bool stopped)
    {
        _cts?.Cancel();
        _cpu?.Stop(TimeSpan.FromSeconds(1));
        try { _gpuTask?.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { /* отмена или нет видеокарты - итог ниже */ }
        var failed = _gpuTask is { IsFaulted: true } ? _gpuTask.Exception?.InnerException : null;
        _timer?.Stop();
        _timer = null;
        _stressHost?.Close();
        _stressHost = null;
        RunningPart = "";
        _sensors.SetFastPolling(false);
        _run.Stop();
        IsStressing = false;
        IsRunning = false;
        var lang = Loc.Instance.Lang;
        double? limit = null;
        try { limit = _sensors.Monitor.Limits.Gpu; } catch { /* без порога */ }
        var result = ThrottleAnalyzer.Analyze(_clock.Points, _temp.Points, _power.Points, limit);
        LastThrottle = result;
        ThrottleText = Strings.T("Stress.Throttling", lang) + ": " + StressViewModel.Verdict(result, lang);
        var fpsValues = _fps.Points.Select(p => p.Value).ToList();
        var metrics = new Dictionary<string, double> { ["gpu.seconds"] = _run.Elapsed.TotalSeconds };
        if (fpsValues.Count > 0) metrics["gpu.stress.fps"] = fpsValues.Average();
        if (_temp.Max is { } tm) metrics["gpu.temp.max"] = tm;
        if (_power.Max is { } pm) metrics["gpu.power.max"] = pm;
        if (result.Throttled && result.DropPercent is { } d) metrics["gpu.drop"] = d;
        if (_cpu is not null) metrics["cpu.ops"] = _cpu.Ops / Math.Max(_cpu.Elapsed.TotalSeconds, 1e-3);
        var id = LastWasCombined ? "gpu.stress.combined" : "gpu.stress";
        _prevStress = _history.Last(id);
        var rec = new BenchRecord(id, _services.WallClock(), metrics, Note: stopped ? "stop" : "time");
        _history.Add(rec);
        Status = failed is GpuUnavailableException g ? Strings.F("Gpu.Failed", lang, g.Message) : Strings.T(stopped ? "Stress.Stopped" : "Stress.Done", lang);
        CompareText = _prevStress is null || !metrics.ContainsKey("gpu.stress.fps") ? Strings.T("Stress.FirstRun", lang)
            : StressViewModel.CompareLine(_prevStress, rec, "gpu.stress.fps", lang);
        _cpu?.Dispose();
        _cpu = null;
        _gpuTask = null;
        Finished?.Invoke(rec);
    }

    /// <summary>Поток стресса процессора в совместном стрессе (для законов: остановлен ли).</summary>
    public StressSession? CpuSession => _cpu;
    public Task? GpuTask => _gpuTask;

    public void Dispose()
    {
        _sensors.Applied -= OnFrame;
        Loc.Instance.Changed -= Relabel;
        if (IsStressing) FinishStress(stopped: true);
        _cts?.Cancel();
    }
}
