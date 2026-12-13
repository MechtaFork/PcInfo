using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Этап 7 на странице «Тесты»: счёт процессора (1 ядро и все), кэш и память, стабильность памяти, задержки и
/// таймеры. Один тест за раз, «Отменить» - в любой момент. Каждый прогон пишется в историю и сравнивается с
/// прошлым прогоном того же теста.
/// </summary>
public sealed partial class PerfViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly BenchHistory _history;
    private readonly Func<HardwareSnapshot?> _hardware;
    private CancellationTokenSource? _cts;

    public static readonly int[] StabilityPercents = { 25, 50, 75 };

    public PerfViewModel(AppServices services, BenchHistory history, Func<HardwareSnapshot?> hardware)
    {
        _services = services;
        _history = history;
        _hardware = hardware;
        StabilityOptions = StabilityPercents.Select(p => new ChoiceOption(p.ToString(System.Globalization.CultureInfo.InvariantCulture), p + " %")).ToList();
        StabilityOptions[0].IsChecked = true;
    }

    public IReadOnlyList<ChoiceOption> StabilityOptions { get; }

    [ObservableProperty] private bool _isRunning;

    private TestGate? _testGate;

    /// <summary>Один тест за раз (этап 10): общий для раздела замок; null - без замка (законы модели отдельно).</summary>
    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    public const string GateName = "perf";

    /// <summary>Кнопка запуска доступна: этот тест не идёт и не идёт никакой другой.</summary>
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStart));
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _scoreRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _scoreStatus = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _cacheRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _cacheStatus = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _stabilityRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _stabilityStatus = "";
    [ObservableProperty] private bool _stabilityFailed;
    [ObservableProperty] private IReadOnlyList<InfoRow> _latencyRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _latencyStatus = "";

    /// <summary>Секунд на один замер счёта (законы - доли).</summary>
    public double ScoreSeconds { get; set; } = 0.3;
    public double CacheSeconds { get; set; } = 0.2;
    public int LatencySleeps { get; set; } = 500;
    public double LatencySpinSeconds { get; set; } = 3;
    public int StabilityPasses { get; set; } = 2;
    /// <summary>Предел размера проверки стабильности (законы - десятки МБ).</summary>
    public long? StabilityCap { get; set; }
    public int Threads { get; set; } = Environment.ProcessorCount;
    /// <summary>Буфер «оперативной памяти» в «Кэш и память» (законы - десятки МБ).</summary>
    public long RamBytes { get; set; } = 512L << 20;

    public IReadOnlyList<ScoreResult>? LastScores { get; private set; }
    public IReadOnlyList<CacheResult>? LastCache { get; private set; }
    public StabilityResult? LastStability { get; private set; }
    public LatencyResult? LastLatency { get; private set; }

    [RelayCommand]
    private void SelectStability(ChoiceOption o)
    {
        foreach (var x in StabilityOptions) x.IsChecked = x == o;
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    /// <summary>Какая карточка сейчас идёт: score, cache, stab, lat (ход теста виден только в ней).</summary>
    [ObservableProperty] private string _runningPart = "";

    private async Task<T?> RunAsync<T>(Func<IProgress<BenchProgress>, CancellationToken, T> work, Action<string> status, string part) where T : class
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return null;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        RunningPart = part;
        status("");
        var lang = Loc.Instance.Lang;
        var progress = new Progress<BenchProgress>(p =>
        {
            Progress = p.Fraction;
            StageText = Strings.F("Tests.Running", Loc.Instance.Lang, Strings.T(p.StageKey, Loc.Instance.Lang));
        });
        try
        {
            var token = _cts.Token;
            var r = await Task.Run(() => work(progress, token), token);
            status(Strings.T("Tests.Done", lang));
            return r;
        }
        catch (OperationCanceledException) { status(Strings.T("Tests.Cancelled", lang)); }
        catch (Exception e) { status(Strings.F("Tests.Failed", lang, e.Message)); }
        finally
        {
            IsRunning = false;
            RunningPart = "";
            StageText = "";
            Progress = 0;
        }
        return null;
    }

    [RelayCommand]
    public async Task RunScoreAsync()
    {
        var threads = Math.Max(1, Threads);
        var seconds = ScoreSeconds;
        var r = await RunAsync((p, ct) => CpuScore.Run(CpuScore.Tests, threads, seconds, new StopwatchClock(), p, ct), s => ScoreStatus = s, "score");
        if (r is null) return;
        LastScores = r;
        var metrics = new Dictionary<string, double>
        {
            ["score.single"] = CpuScore.Total(r.Select(x => x.SingleScore)),
            ["score.multi"] = CpuScore.Total(r.Select(x => x.MultiScore)),
        };
        foreach (var x in r)
        {
            metrics["score." + x.Id + ".1"] = x.SingleScore;
            metrics["score." + x.Id + ".n"] = x.MultiScore;
        }
        var rec = Save("cpu.score", metrics, metrics["score.multi"]);
        ScoreRows = ScoreRowsOf(r, Loc.Instance.Lang);
        ScoreStatus = Compare(rec, "score.multi");
    }

    public static IReadOnlyList<InfoRow> ScoreRowsOf(IReadOnlyList<ScoreResult> r, Lang lang)
    {
        string N(double v) => Units.Number(v, 0, lang);
        var rows = r.Select(x => new InfoRow(Strings.T("Score." + x.Id, lang),
            Strings.F("Score.Row", lang, N(x.SingleScore), N(x.MultiScore), Units.Number(Math.Max(x.SingleSpread, x.MultiSpread), 1, lang)))).ToList();
        rows.Insert(0, new InfoRow(Strings.T("Score.Total", lang),
            Strings.F("Score.TotalRow", lang, N(CpuScore.Total(r.Select(x => x.SingleScore))), N(CpuScore.Total(r.Select(x => x.MultiScore))))));
        return rows;
    }

    [RelayCommand]
    public async Task RunCacheAsync()
    {
        var cpu = _hardware()?.Cpus.FirstOrDefault();
        long? free;
        try { free = _services.FreeMemory(); }
        catch { free = null; }
        var plan = CacheBench.Plan(null, cpu?.L2CacheKb * 1024, cpu?.L3CacheKb * 1024, free, RamBytes);
        var seconds = CacheSeconds;
        var steps = seconds < 0.05 ? 20_000 : 2_000_000;
        var r = await RunAsync((p, ct) => CacheBench.Run(plan, seconds, new StopwatchClock(), p, ct, steps), s => CacheStatus = s, "cache");
        if (r is null) return;
        LastCache = r;
        var metrics = new Dictionary<string, double>();
        foreach (var x in r)
        {
            var k = "mem." + x.Id.ToLowerInvariant();
            metrics[k + ".read"] = x.ReadBps;
            metrics[k + ".write"] = x.WriteBps;
            metrics[k + ".copy"] = x.CopyBps;
            metrics[k + ".latency"] = x.LatencyNs;
        }
        var rec = Save("mem.cache", metrics, null);
        CacheRows = CacheRowsOf(r, Loc.Instance.Lang);
        CacheStatus = Compare(rec, r.Any(x => x.Id == "RAM") ? "mem.ram.read" : "mem.l1.read");
    }

    public static IReadOnlyList<InfoRow> CacheRowsOf(IReadOnlyList<CacheResult> r, Lang lang) =>
        r.Select(x => new InfoRow($"{x.Id} ({Units.Bytes(x.Bytes, lang)})", Strings.F("Cache.Row", lang,
            Units.Rate(x.ReadBps, lang), Units.Rate(x.WriteBps, lang), Units.Rate(x.CopyBps, lang), Units.Number(x.LatencyNs, 1, lang)))).ToList();

    [RelayCommand]
    public async Task RunStabilityAsync()
    {
        long? free;
        try { free = _services.FreeMemory(); }
        catch { free = null; }
        var pct = int.TryParse(StabilityOptions.FirstOrDefault(o => o.IsChecked)?.Key, out var v) ? v : 25;
        var bytes = MemStability.Plan(free, pct / 100.0);
        if (StabilityCap is { } cap) bytes = Math.Min(bytes, cap);
        var lang = Loc.Instance.Lang;
        if (bytes <= 0)
        {
            StabilityStatus = free is null ? Strings.T("Stab.NoFree", lang) : Strings.F("Tests.Mem.NoMemory", lang,
                Units.Bytes(MemoryPlan.Reserve + (64L << 20), lang), Units.Bytes(free, lang));
            return;
        }
        var passes = StabilityPasses;
        var r = await RunAsync((p, ct) => MemStability.Run(bytes, passes, p, ct), s => StabilityStatus = s, "stab");
        if (r is null) return;
        LastStability = r;
        StabilityFailed = r.Errors > 0;
        StabilityRows = StabilityRowsOf(r, lang);
        if (r.Cancelled) StabilityStatus = Strings.T("Tests.Cancelled", lang);
        else Save("mem.stability", new Dictionary<string, double> { ["mem.errors"] = r.Errors, ["mem.checked"] = r.Bytes, ["mem.passes"] = r.Passes }, null);
    }

    public static IReadOnlyList<InfoRow> StabilityRowsOf(StabilityResult r, Lang lang) => new[]
    {
        new InfoRow(Strings.T("Stab.Checked", lang), Strings.F("Stab.CheckedRow", lang, Units.Bytes(r.Bytes, lang), r.Passes)),
        new InfoRow(Strings.T("Stab.Errors", lang), r.Errors == 0 ? Strings.T("Stab.NoErrors", lang) : Strings.F("Tests.Mem.CheckBad", lang, r.Errors)),
        new InfoRow(Strings.T("Stress.Duration", lang), Units.Number(r.Seconds, 0, lang) + (lang == Lang.Ru ? " с" : " s")),
    };

    [RelayCommand]
    public async Task RunLatencyAsync()
    {
        var sleeps = LatencySleeps;
        var spin = LatencySpinSeconds;
        var admin = false;
        try { admin = _services.IsAdmin(); } catch { admin = false; }
        DpcResult? dpc = null;
        DpcUnavailable? dpcWhy = _services.Dpc is null ? DpcUnavailable.Failed : admin ? null : DpcUnavailable.NotAdmin;
        var r = await RunAsync((p, ct) =>
        {
            p.Report(new BenchProgress("Lat.Run", 0));
            // DPC драйверов - журнал ядра (ETW) параллельно с замером таймера, только от администратора
            Task<DpcResult>? etw = dpcWhy is null ? Task.Run(() => _services.Dpc!.Measure(Math.Max(spin, 0.5) + sleeps * 0.0015, ct), ct) : null;
            var lat = TimerLatency.Run(sleeps, spin, ct);
            if (etw is not null)
                try { dpc = etw.GetAwaiter().GetResult(); }
                catch (DpcUnavailableException e) { dpcWhy = e.Reason; }
                catch (Exception) when (!ct.IsCancellationRequested) { dpcWhy = DpcUnavailable.Failed; }
            return lat;
        }, s => LatencyStatus = s, "lat");
        if (r is null) return;
        LastLatency = r;
        LastDpc = dpc;
        DpcText = DpcLine(dpc, dpcWhy, Loc.Instance.Lang);
        var metrics = new Dictionary<string, double>
        {
            ["timer.jitter.ms"] = r.SleepMeanMs, ["timer.jitter.p99.ms"] = r.SleepP99Ms, ["timer.jitter.max.ms"] = r.SleepMaxMs,
            ["thread.missed"] = r.Gaps, ["thread.gap.max.ms"] = r.GapMaxUs / 1000,
        };
        if (dpc is not null) foreach (var (k, v) in DpcStats.Metrics(dpc)) metrics[k] = v;
        var rec = Save("timer.latency", metrics, null);
        LatencyRows = LatencyRowsOf(r, _services.IsAdmin(), Loc.Instance.Lang);
        LatencyStatus = Compare(rec, "timer.jitter.p99.ms");
    }

    /// <summary>DPC по драйверам (замер этого прогона).</summary>
    public DpcResult? LastDpc { get; private set; }

    /// <summary>Строка под таблицей задержек: драйверы с самыми долгими DPC или почему DPC не видно.</summary>
    [ObservableProperty] private string _dpcText = "";

    public static string DpcLine(DpcResult? r, DpcUnavailable? why, Lang lang)
    {
        if (r is null)
            return Strings.T(why switch { DpcUnavailable.NotAdmin => "Lat.DpcAdmin", DpcUnavailable.KernelLoggerBusy => "Lat.DpcBusy", _ => "Lat.DpcFailed" }, lang);
        if (r.Drivers.Count == 0) return Strings.T("Lat.DpcNone", lang);
        var top = string.Join("; ", r.Drivers.Take(5).Select(d => Strings.F("Lat.DpcDriver", lang, d.Driver, Units.Number(d.MaxUs, 0, lang), Units.Number(d.MeanUs, 1, lang), d.Count)));
        return Strings.F("Lat.DpcTop", lang, top);
    }

    public static IReadOnlyList<InfoRow> LatencyRowsOf(LatencyResult r, bool admin, Lang lang)
    {
        string Ms(double v) => Units.Number(v, 2, lang) + (lang == Lang.Ru ? " мс" : " ms");
        return new[]
        {
            new InfoRow(Strings.T("Lat.Sleep", lang), Strings.F("Lat.SleepRow", lang, Ms(r.SleepMeanMs), Ms(r.SleepP99Ms), Ms(r.SleepMaxMs))),
            new InfoRow(Strings.T("Lat.Gaps", lang), Strings.F("Lat.GapsRow", lang, r.Gaps, Units.Number(r.GapMaxUs, 0, lang))),
            new InfoRow("DPC", Strings.T(admin ? "Lat.DpcLater" : "Lat.DpcAdmin", lang)),
        };
    }

    private BenchRecord Save(string id, Dictionary<string, double> metrics, double? score)
    {
        var rec = new BenchRecord(id, _services.WallClock(), metrics, score);
        _previous[id] = _history.Last(id);
        _history.Add(rec);
        return rec;
    }

    private readonly Dictionary<string, BenchRecord?> _previous = new();

    private string Compare(BenchRecord rec, string key)
    {
        var lang = Loc.Instance.Lang;
        var prev = _previous.GetValueOrDefault(rec.TestId);
        return Strings.T("Tests.Done", lang) + ". " + (prev is null ? Strings.T("Stress.FirstRun", lang) : StressViewModel.CompareLine(prev, rec, key, lang));
    }
}
