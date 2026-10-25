using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Report;
using PcInfo.Core.Settings;

namespace PcInfo.App.ViewModels;

public enum Page { Hardware, Sensors, Ports, Tests, Report }

/// <summary>Главное окно: страницы, тема, язык, права, отчёт.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private AppSettings _settings;

    public MainViewModel(AppServices services, AppSettings settings)
    {
        Services = services;
        _settings = settings;
        Loc.Instance.Lang = settings.Language;
        _theme = ThemeCatalog.Normalize(settings.Theme);
        Hardware = new HardwareViewModel(services);
        Sensors = new SensorsViewModel(services, () => _settings, SaveSettings);
        Ports = new PortsViewModel(services);
        Tests = new TestsViewModel(services, () => _settings, SaveSettings);
        try { _isAdmin = services.IsAdmin(); }
        catch { _isAdmin = false; }
        Hardware.Loaded += _ => RebuildReport();
        Loc.Instance.Changed += OnLangChanged;
    }

    public AppServices Services { get; }
    public HardwareViewModel Hardware { get; }
    public SensorsViewModel Sensors { get; }
    public PortsViewModel Ports { get; }
    public TestsViewModel Tests { get; }
    public AppSettings Settings => _settings;

    [ObservableProperty] private Page _page = Page.Hardware;
    [ObservableProperty] private string _theme;
    [ObservableProperty] private bool _isAdmin;
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _toast = "";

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

    partial void OnPageChanged(Page value)
    {
        if (value == Page.Ports && !Ports.Loaded) _ = Ports.RefreshAsync();
        if (value == Page.Report) RebuildReport();
    }

    [RelayCommand]
    public void SetTheme(string id)
    {
        Theme = ThemeService.Apply(id);
        SaveSettings(_settings with { Theme = Theme });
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
        RebuildReport();
    }

    public void RebuildReport()
    {
        if (Hardware.Snapshot is null) return;
        ReportText = ReportBuilder.Markdown(Hardware.Snapshot, Loc.Instance.Lang, Version, DateTime.Now, Privacy.LocalSecrets());
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        switch (Page)
        {
            case Page.Ports: await Ports.RefreshAsync(); break;
            default: await Hardware.LoadAsync(); break;
        }
    }

    /// <summary>Текст текущей страницы для буфера обмена.</summary>
    public string CurrentText() => Page switch
    {
        Page.Ports => Ports.ToText(),
        Page.Report => ReportText,
        _ => Privacy.Redact(Hardware.ToText(), Privacy.LocalSecrets()),
    };

    public void ShowToast(string text) => Toast = text;

    public void Dispose()
    {
        Loc.Instance.Changed -= OnLangChanged;
        Hardware.Detach();
        Ports.Detach();
        Sensors.Dispose();
    }
}
