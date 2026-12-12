using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Core.Settings;

namespace PcInfo.App.ViewModels;

/// <summary>Вариант размера («256 МБ»).</summary>
public sealed partial class SizeOption(int mb, string text) : ObservableObject
{
    public int Mb { get; } = mb;
    public string Text { get; } = text;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Тест диска и тест памяти. Отмена - в любой момент; временный файл удаляет ядро.</summary>
public sealed partial class TestsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private CancellationTokenSource? _cts;

    public static readonly int[] MemSizes = { 256, 512, 1024, 2048 };

    public TestsViewModel(AppServices services, Func<AppSettings> settings, Action<AppSettings> save)
    {
        _services = services;
        _settings = settings;
        _save = save;
        var s = settings();
        _folder = s.DiskFolder ?? DefaultFolder();
        DiskSizes = AppSettings.DiskSizes.Select(mb => new SizeOption(mb, Units.Bytes((long)mb << 20, Loc.Instance.Lang))).ToList();
        foreach (var o in DiskSizes) o.IsChecked = o.Mb == s.DiskSizeMb;
        MemOptions = MemSizes.Select(mb => new SizeOption(mb, Units.Bytes((long)mb << 20, Loc.Instance.Lang))).ToList();
        MemOptions[1].IsChecked = true;
    }

    public static string DefaultFolder() => System.IO.Path.GetTempPath();

    public IReadOnlyList<SizeOption> DiskSizes { get; }
    public IReadOnlyList<SizeOption> MemOptions { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(OnSystemDrive))] private string _folder;

    /// <summary>Папка теста - на системном диске: тест пишет туда гигабайты (ревью 30.10, В8) - предупреждаем.</summary>
    public bool OnSystemDrive => IsSystemDrive(Folder, _services.SystemFolder);

    public static bool IsSystemDrive(string? folder, string? systemFolder)
    {
        static string? Root(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            try { return System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(p.Trim()))?.TrimEnd('\\', '/').ToUpperInvariant(); }
            catch { return null; }
        }
        var a = Root(folder);
        return a is { Length: > 0 } && a == Root(systemFolder);
    }
    [ObservableProperty] private bool _isRunning;

    private TestGate? _testGate;

    /// <summary>Один тест за раз (этап 10): общий для раздела замок; null - без замка (законы модели отдельно).</summary>
    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    public const string GateName = "tests";

    /// <summary>Вкладки раздела (этап 10, Алексей 30.10): Все | Процессор | Видеокарта | Память и кэш | Диск | Задержки.</summary>
    public static readonly string[] TabKeys = { "all", "cpu", "gpu", "mem", "disk", "lat" };

    /// <summary>Какая часть раздела на какой вкладке; каждая часть - ровно на одной (закон).</summary>
    public static readonly IReadOnlyDictionary<string, string> SectionTab = new Dictionary<string, string>
    {
        ["FullCard"] = "all", ["HistoryCard"] = "all",
        ["StressCard"] = "cpu", ["ScoreCard"] = "cpu",
        ["Gpu3DCard"] = "gpu", ["RayCard"] = "gpu", ["GpuComputeCard"] = "gpu", ["GpuStressCard"] = "gpu", ["VideoCard"] = "gpu",
        ["CacheCard"] = "mem", ["StabCard"] = "mem", ["MemCard"] = "mem",
        ["DiskCard"] = "disk",
        ["LatCard"] = "lat",
    };

    private IReadOnlyList<ChoiceOption>? _tabs;

    public IReadOnlyList<ChoiceOption> Tabs => _tabs ??= MakeTabs();

    [ObservableProperty] private string _tab = "all";

    private Action? _relabelTabs;

    private IReadOnlyList<ChoiceOption> MakeTabs()
    {
        var list = TabKeys.Select(k => new ChoiceOption(k, Strings.T("Tests.Tab." + k, Loc.Instance.Lang)) { IsChecked = k == "all" }).ToList();
        _relabelTabs = () => { foreach (var t in list) t.Text = Strings.T("Tests.Tab." + t.Key, Loc.Instance.Lang); };
        Loc.Instance.Changed += _relabelTabs;
        return list;
    }

    /// <summary>Снять подписку на смену языка (иначе статический Loc держит модель и всё окно).</summary>
    public void Detach()
    {
        if (_relabelTabs is not null) Loc.Instance.Changed -= _relabelTabs;
        _relabelTabs = null;
    }

    [RelayCommand]
    public void SelectTab(ChoiceOption o)
    {
        foreach (var t in Tabs) t.IsChecked = t == o;
        Tab = o.Key;
    }

    /// <summary>Кнопка запуска доступна: этот тест не идёт и не идёт никакой другой.</summary>
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanStart));
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _diskRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<InfoRow> _memRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _diskStatus = "";
    [ObservableProperty] private string _memStatus = "";
    [ObservableProperty] private bool _memFailed;

    /// <summary>Стресс процессора (этап 6) - своя модель, карточка на этой же странице.</summary>
    public StressViewModel? Stress { get; set; }

    /// <summary>Счёт, кэш и память, стабильность, задержки (этап 7).</summary>
    public PerfViewModel? Perf { get; set; }

    /// <summary>Видеокарта: 3D-счёт, вычисления, стресс (этап 8).</summary>
    public GpuViewModel? Gpu { get; set; }

    /// <summary>Трассировка лучей на процессоре и видеокарте (этап 10).</summary>
    public RayViewModel? Ray { get; set; }

    /// <summary>Видео: декодирование и кодирование (этап 10).</summary>
    public VideoViewModel? Video { get; set; }

    /// <summary>Полный прогон и история (этап 9).</summary>
    public FullRunViewModel? FullRun { get; set; }
    public HistoryViewModel? History { get; set; }

    /// <summary>Таблицы результатов всех карточек (этап 10).</summary>
    public TableBoard? Tables { get; set; }

    /// <summary>Куда писать прогоны диска и памяти (история и сравнение).</summary>
    public BenchHistory? BenchHistory { get; set; }

    public DiskResult? LastDisk { get; private set; }
    public MemResult? LastMem { get; private set; }

    public int SelectedDiskMb => DiskSizes.FirstOrDefault(o => o.IsChecked)?.Mb ?? 256;
    public int SelectedMemMb => MemOptions.FirstOrDefault(o => o.IsChecked)?.Mb ?? 512;

    [RelayCommand]
    public async Task RunDiskAsync()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        var lang = Loc.Instance.Lang;
        var folder = Folder.Trim();
        var mb = SelectedDiskMb;
        _save(_settings() with { DiskFolder = folder, DiskSizeMb = mb });
        _cts = new CancellationTokenSource();
        IsRunning = true;
        DiskStatus = "";
        DiskRows = Array.Empty<InfoRow>();
        var progress = new Progress<BenchProgress>(p => { Progress = p.Fraction; StageText = Strings.F("Tests.Running", Loc.Instance.Lang, Strings.T(p.StageKey, Loc.Instance.Lang)); });
        try
        {
            var token = _cts.Token;
            var result = await Task.Run(() => DiskBenchmark.Run(_services.BenchFs, folder,
                new DiskOptions((long)mb << 20, RndSeconds: _services.DiskRandomSeconds), progress, token, _services.BenchClock), token);
            LastDisk = result;
            DiskRows = DiskResultRows(result, lang);
            BenchHistory?.Add(new BenchRecord("disk", _services.WallClock(), new Dictionary<string, double>
            {
                ["disk.seq.read"] = result.SeqRead, ["disk.seq.write"] = result.SeqWrite, ["disk.rnd.read"] = result.RndRead,
                ["disk.rnd.write"] = result.RndWrite, ["disk.rnd.q32.read"] = result.RndReadQ32, ["disk.rnd.q32.write"] = result.RndWriteQ32,
                ["disk.rnd.read.iops"] = result.RndReadIops, ["disk.rnd.write.iops"] = result.RndWriteIops,
                ["disk.rnd.q32.read.iops"] = result.RndReadQ32Iops, ["disk.rnd.q32.write.iops"] = result.RndWriteQ32Iops,
            }.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value), Note: Units.Bytes((long)mb << 20, Lang.En)));
            DiskStatus = Strings.T("Tests.Done", lang);
        }
        catch (OperationCanceledException) { DiskStatus = Strings.T("Tests.Cancelled", lang); }
        catch (NotEnoughSpaceException e) { DiskStatus = Strings.F("Tests.Disk.NoSpace", lang, Units.Bytes(e.Need, lang), Units.Bytes(e.Free, lang)); }
        catch (Exception e) { DiskStatus = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
            Progress = 0;
        }
    }

    public static IReadOnlyList<InfoRow> DiskResultRows(DiskResult r, Lang lang) => new[]
    {
        new InfoRow(Strings.T("Tests.SeqWrite", lang), Units.Rate(r.SeqWrite, lang)),
        new InfoRow(Strings.T("Tests.SeqRead", lang), Units.Rate(r.SeqRead, lang)),
        new InfoRow(Strings.T("Tests.RndWrite", lang), $"{Units.Rate(r.RndWrite, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndWriteIops, 0, lang))})"),
        new InfoRow(Strings.T("Tests.RndRead", lang), $"{Units.Rate(r.RndRead, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndReadIops, 0, lang))})"),
    }.Concat(r.RndReadQ32 > 0 ? new[]
    {
        new InfoRow(Strings.T("Tests.RndWriteQ32", lang), $"{Units.Rate(r.RndWriteQ32, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndWriteQ32Iops, 0, lang))})"),
        new InfoRow(Strings.T("Tests.RndReadQ32", lang), $"{Units.Rate(r.RndReadQ32, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndReadQ32Iops, 0, lang))})"),
    } : Array.Empty<InfoRow>()).ToArray();

    [RelayCommand]
    public async Task RunMemoryAsync()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        var lang = Loc.Instance.Lang;
        var mb = SelectedMemMb;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        MemStatus = "";
        MemRows = Array.Empty<InfoRow>();
        var progress = new Progress<BenchProgress>(p => { Progress = p.Fraction; StageText = Strings.F("Tests.Running", Loc.Instance.Lang, Strings.T(p.StageKey, Loc.Instance.Lang)); });
        try
        {
            var token = _cts.Token;
            long? free;
            try { free = _services.FreeMemory(); }
            catch { free = null; }
            var r = await Task.Run(() => MemoryBenchmark.Run(mb, progress, token, secondsPerTest: _services.MemorySecondsPerTest,
                latencySteps: _services.MemorySecondsPerTest < 0.1 ? 50_000 : 2_000_000, freeBytes: free), token);
            LastMem = r;
            MemRows = MemResultRows(r, lang);
            BenchHistory?.Add(new BenchRecord("mem.bench", _services.WallClock(), new Dictionary<string, double>
            {
                ["mem.read"] = r.ReadBps, ["mem.write"] = r.WriteBps, ["mem.copy"] = r.CopyBps, ["mem.latency"] = r.LatencyNs, ["mem.errors"] = r.Errors,
            }));
            MemFailed = r.Errors > 0;
            MemStatus = Strings.T("Tests.Done", lang);
        }
        catch (OperationCanceledException) { MemStatus = Strings.T("Tests.Cancelled", lang); }
        catch (NotEnoughMemoryException e) { MemStatus = Strings.F("Tests.Mem.NoMemory", lang, Units.Bytes(e.Need, lang), Units.Bytes(e.Free, lang)); }
        catch (OutOfMemoryException) { MemStatus = Strings.F("Tests.Failed", lang, "OutOfMemory"); }
        catch (Exception e) { MemStatus = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
            Progress = 0;
        }
    }

    public static IReadOnlyList<InfoRow> MemResultRows(MemResult r, Lang lang) => new[]
    {
        new InfoRow(Strings.T("Tests.Mem.Read", lang), Units.Rate(r.ReadBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Write", lang), Units.Rate(r.WriteBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Copy", lang), Units.Rate(r.CopyBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Latency", lang), Units.Number(r.LatencyNs, 1, lang) + (lang == Lang.Ru ? " нс" : " ns")),
        new InfoRow(Strings.T("Tests.Mem.Check", lang), r.Errors == 0
            ? Strings.F("Tests.Mem.CheckOk", lang, Units.Bytes(r.CheckedBytes, lang))
            : Strings.F("Tests.Mem.CheckBad", lang, r.Errors)),
    };

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void SelectDisk(SizeOption o)
    {
        foreach (var x in DiskSizes) x.IsChecked = x == o;
    }

    [RelayCommand]
    private void SelectMem(SizeOption o)
    {
        foreach (var x in MemOptions) x.IsChecked = x == o;
    }
}
