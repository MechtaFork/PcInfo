using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Report;
using PcInfo.Core.Settings;

namespace PcInfo.App.ViewModels;

public enum AppPage { Overview, Hardware, Sensors, Ports, Disk, Tasks, Folders, Search, Tests, Report }

/// <summary>Главное окно: страницы, тема, язык, права, отчёт.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private AppSettings _settings;

    /// <summary>Один тест за раз во всём разделе «Тесты» (этап 10).</summary>
    public TestGate Gate { get; } = new();

    public MainViewModel(AppServices services, AppSettings settings)
    {
        Services = services;
        _settings = settings;
        Loc.Instance.Lang = settings.Language;
        _theme = ThemeCatalog.Normalize(settings.Theme);
        ThemeService.SetFx(settings.Fx);
        Hardware = new HardwareViewModel(services);
        Sensors = new SensorsViewModel(services, () => _settings, SaveSettings);
        Overview = new OverviewViewModel(services, Sensors);
        Overview.Hardware = () => Hardware.Snapshot;
        Ports = new PortsViewModel(services);
        Disk = new DiskViewModel(services);
        Tasks = new TasksViewModel(services) { ShowPerformance = () => Page = AppPage.Overview };
        Folders = new FoldersViewModel(services);
        Search = new SearchViewModel(services);
        Tests = new TestsViewModel(services, () => _settings, SaveSettings);
        BenchHistory = new PcInfo.Core.Bench.BenchHistory(services.BenchHistoryPath);
        Stress = new StressViewModel(services, Sensors, BenchHistory);
        Tests.Stress = Stress;
        Perf = new PerfViewModel(services, BenchHistory, () => Hardware.Snapshot);
        Tests.Perf = Perf;
        Gpu = new GpuViewModel(services, Sensors, BenchHistory);
        Gpu.LoadAdapters();
        Tests.Gpu = Gpu;
        Ray = new RayViewModel(services, BenchHistory, () => Gpu.SelectedAdapter);
        Tests.Ray = Ray;
        Video = new VideoViewModel(services, BenchHistory);
        Tests.Video = Video;
        Tests.BenchHistory = BenchHistory;
        Tables = new TableBoard(BenchHistory);
        Tests.Tables = Tables;
        FullRun = new FullRunViewModel(this);
        Gate.Register(StressViewModel.GateName, "Gate.Stress", Stress, () => Stress.IsRunning);
        Gate.Register(PerfViewModel.GateName, "Gate.Perf", Perf, () => Perf.IsRunning);
        Gate.Register(TestsViewModel.GateName, "Gate.Tests", Tests, () => Tests.IsRunning);
        Gate.Register(GpuViewModel.GateName, "Gate.Gpu", Gpu, () => Gpu.IsRunning || Gpu.IsStressing);
        Gate.Register(RayViewModel.GateName, "Gate.Ray", Ray, () => Ray.IsRunning);
        Gate.Register(VideoViewModel.GateName, "Gate.Video", Video, () => Video.IsRunning);
        Gate.Register(FullRunViewModel.GateName, "Gate.Full", FullRun, () => FullRun.IsRunning);
        Stress.Gate = Perf.Gate = Tests.Gate = Gpu.Gate = Ray.Gate = Video.Gate = FullRun.Gate = Gate;
        History = new HistoryViewModel(BenchHistory);
        History.Refresh();
        Tests.FullRun = FullRun;
        Tests.History = History;
        try { _isAdmin = services.IsAdmin(); }
        catch { _isAdmin = false; }
        Hardware.Loaded += _ => RebuildReport();
        Loc.Instance.Changed += OnLangChanged;
    }

    public AppServices Services { get; }
    public HardwareViewModel Hardware { get; }
    public SensorsViewModel Sensors { get; }
    public OverviewViewModel Overview { get; }
    public PortsViewModel Ports { get; }

    /// <summary>Этап 11: место на диске (как WinDirStat), кеш и мусор.</summary>
    public DiskViewModel Disk { get; }

    /// <summary>Этап 12: диспетчер задач.</summary>
    public TasksViewModel Tasks { get; }

    /// <summary>Этап 13: история папок (ShellBags).</summary>
    public FoldersViewModel Folders { get; }

    /// <summary>Этап 14: поиск файлов.</summary>
    public SearchViewModel Search { get; }
    public TestsViewModel Tests { get; }
    public StressViewModel Stress { get; }
    public PerfViewModel Perf { get; }
    public GpuViewModel Gpu { get; }
    public RayViewModel Ray { get; }
    public VideoViewModel Video { get; }
    public FullRunViewModel FullRun { get; }
    public HistoryViewModel History { get; }
    public PcInfo.Core.Bench.BenchHistory BenchHistory { get; }

    /// <summary>Таблицы результатов всех тестов (этап 10).</summary>
    public TableBoard Tables { get; }
    public AppSettings Settings => _settings;

    [ObservableProperty] private AppPage _page = AppPage.Hardware;
    [ObservableProperty] private string _theme;
    [ObservableProperty] private bool _isAdmin;
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private IReadOnlyList<PcInfo.Core.Hardware.InfoSection> _reportSections = Array.Empty<PcInfo.Core.Hardware.InfoSection>();
    [ObservableProperty] private string _reportFooter = "";
    [ObservableProperty] private string _toast = "";

    /// <summary>Дата в отчёте (кадры README задают постоянную).</summary>
    public DateTime ReportDate { get; set; } = DateTime.Now;

    public string LangCode => Loc.Instance.Lang == Lang.Ru ? "RU" : "EN";

    public string Version => typeof(MainViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    /// <summary>Сохранение настроек (файл пишет SettingsStore, если ему разрешено).</summary>
    public event Action<AppSettings>? SettingsChanged;

    private void SaveSettings(AppSettings s)
    {
        _settings = s;
        SettingsStore.Save(s);
        SettingsChanged?.Invoke(s);
    }

    /// <summary>Справка «Как пользоваться» (F1, кнопка «?»): что на этой странице и клавиши; при первом запуске открыта.</summary>
    [ObservableProperty] private bool _helpOpen;

    public bool HelpSeen => _settings.HelpSeen;

    public string HelpTitle => Strings.F("Help.Title", Loc.Instance.Lang, Strings.T("Nav." + Page, Loc.Instance.Lang));

    public string HelpText => Strings.T("Help." + Page, Loc.Instance.Lang);

    /// <summary>П-702: клавиши справки таблицей «клавиши | что делают».</summary>
    public IReadOnlyList<HelpKey> HelpKeys => Strings.KeyRows(Strings.T("Help.Keys", Loc.Instance.Lang));

    private void RaiseHelp()
    {
        OnPropertyChanged(nameof(HelpTitle));
        OnPropertyChanged(nameof(HelpText));
        OnPropertyChanged(nameof(HelpKeys));
    }

    [RelayCommand]
    public void ToggleHelp() => HelpOpen = !HelpOpen;

    partial void OnHelpOpenChanged(bool value)
    {
        if (!value && !_settings.HelpSeen) SaveSettings(_settings with { HelpSeen = true });
        RaiseHelp();
    }

    partial void OnPageChanged(AppPage value)
    {
        RaiseHelp();
        if (value == AppPage.Ports && !Ports.Loaded) _ = Ports.RefreshAsync();
        if (value == AppPage.Report) RebuildReport();
        if (value == AppPage.Disk && !Disk.HasResult) Disk.LoadCached();
        Tasks.Active = value == AppPage.Tasks;
        if (value == AppPage.Folders && !Folders.Loaded) _ = Folders.LoadAsync();
        if (value == AppPage.Search) Search.Activate();
        if (value == AppPage.Tests) { History.Refresh(); FullRun.RefreshCard(); }
    }

    [RelayCommand]
    public void SetTheme(string id)
    {
        Theme = ThemeService.Apply(id);
        SaveSettings(_settings with { Theme = Theme });
    }

    /// <summary>Эффекты темы (снег, иней, развёртка): один выключатель на все темы, запоминается.</summary>
    public bool FxEnabled => _settings.Fx;

    [RelayCommand]
    public void ToggleFx()
    {
        var on = !_settings.Fx;
        ThemeService.SetFx(on);
        SaveSettings(_settings with { Fx = on });
        OnPropertyChanged(nameof(FxEnabled));
    }

    [RelayCommand]
    public void ToggleLang()
    {
        var lang = Loc.Instance.Lang == Lang.Ru ? Lang.En : Lang.Ru;
        Loc.Instance.Lang = lang;
        SaveSettings(_settings with { Language = lang });
    }

    private void OnLangChanged()
    {
        OnPropertyChanged(nameof(LangCode));
        RaiseHelp(); // П-702: открытая справка переходит на новый язык сразу, а не после закрытия
        RebuildReport();
        FullRun.RefreshCard();
    }

    public void RebuildReport()
    {
        if (Hardware.Snapshot is null) return;
        var lang = Loc.Instance.Lang;
        ReportText = ReportBuilder.Markdown(Hardware.Snapshot, lang, Version, ReportDate, Privacy.LocalSecrets());
        ReportSections = PcInfo.Core.Hardware.InfoSections.Build(Hardware.Snapshot, lang);
        ReportFooter = Strings.F("Report.Generated", lang, Version) + ", " + Units.Date(ReportDate, lang);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        switch (Page)
        {
            case AppPage.Ports: await Ports.RefreshAsync(); break;
            default: await Hardware.LoadAsync(); break;
        }
    }

    /// <summary>Текст текущей страницы для буфера обмена.</summary>
    public string CurrentText() => Page switch
    {
        AppPage.Ports => Ports.ToText(),
        AppPage.Report => ReportText,
        _ => Privacy.Redact(Hardware.ToText(), Privacy.LocalSecrets()),
    };

    public void ShowToast(string text) => Toast = text;

    public void Dispose()
    {
        Loc.Instance.Changed -= OnLangChanged;
        Tables.Dispose();
        Gate.Dispose();
        Tests.Detach();
        Hardware.Detach();
        Ports.Detach();
        Disk.Dispose();
        Tasks.Dispose();
        Folders.Detach();
        Search.Dispose();
        Overview.Dispose();
        Stress.Dispose();
        Gpu.Dispose();
        Video.Dispose();
        Sensors.Dispose();
    }
}
