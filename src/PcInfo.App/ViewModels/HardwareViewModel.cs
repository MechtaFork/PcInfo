using CommunityToolkit.Mvvm.ComponentModel;
using PcInfo.App.Services;
using PcInfo.Core.Hardware;

namespace PcInfo.App.ViewModels;

/// <summary>Блок «Железо»: сбор в фоне, разделы на текущем языке.</summary>
public sealed partial class HardwareViewModel : ObservableObject
{
    private readonly AppServices _services;

    public HardwareViewModel(AppServices services)
    {
        _services = services;
        Loc.Instance.Changed += Rebuild;
    }

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private IReadOnlyList<InfoSection> _sections = Array.Empty<InfoSection>();
    [ObservableProperty] private HardwareSnapshot? _snapshot;

    public event Action<HardwareSnapshot>? Loaded;

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var sources = _services.Hardware();
            var snap = await Task.Run(() => HardwareCollector.Collect(sources));
            SetSnapshot(snap);
            // драйверы (П-611) - вторым запросом: список длинный, сведения о железе не ждут его
            var drv = await Task.Run(() => Drivers.Collect(sources.Wmi));
            SetDrivers(drv.List, drv.Status);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Поставить готовый снимок (тесты и кадры - без фонового потока).</summary>
    public void SetSnapshot(HardwareSnapshot snap)
    {
        Snapshot = snap;
        Rebuild();
        Loaded?.Invoke(snap);
    }

    private IReadOnlyList<DriverInfo>? _drivers;
    private PcInfo.Core.Sources.SourceStatus _driversStatus;

    /// <summary>Драйверы устройств - раздел внизу страницы (тесты и кадры ставят свой список).</summary>
    public void SetDrivers(IReadOnlyList<DriverInfo> list, PcInfo.Core.Sources.SourceStatus status)
    {
        _drivers = list;
        _driversStatus = status;
        Rebuild();
    }

    private void Rebuild()
    {
        if (Snapshot is null) return;
        var list = InfoSections.Build(Snapshot, Loc.Instance.Lang);
        Sections = _drivers is null ? list : list.Append(Drivers.Section(_drivers, _driversStatus, Loc.Instance.Lang)).ToList();
    }

    public string ToText() => InfoSections.ToText(Sections);

    public void Detach() => Loc.Instance.Changed -= Rebuild;
}
