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

    private void Rebuild()
    {
        if (Snapshot is not null) Sections = InfoSections.Build(Snapshot, Loc.Instance.Lang);
    }

    public string ToText() => InfoSections.ToText(Sections);

    public void Detach() => Loc.Instance.Changed -= Rebuild;
}
