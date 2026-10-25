using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Ports;

namespace PcInfo.App.ViewModels;

/// <summary>Строка дерева USB для окна.</summary>
public sealed record UsbRowVm(int Level, string Name, string Details, bool Problem, bool IsController)
{
    public double Indent => Level * 20;
}

/// <summary>Порты и устройства: дерево USB, слушающие порты, подключения по кнопке. Только просмотр.</summary>
public sealed partial class PortsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private IReadOnlyList<PortRow> _listening = Array.Empty<PortRow>();
    private IReadOnlyList<PortRow> _connections = Array.Empty<PortRow>();
    private IReadOnlyList<TreeRow> _tree = Array.Empty<TreeRow>();

    public PortsViewModel(AppServices services)
    {
        _services = services;
        Loc.Instance.Changed += Rebuild;
    }

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private IReadOnlyList<UsbRowVm> _usbRows = Array.Empty<UsbRowVm>();
    [ObservableProperty] private IReadOnlyList<PortRow> _listeningRows = Array.Empty<PortRow>();
    [ObservableProperty] private IReadOnlyList<PortRow> _connectionRows = Array.Empty<PortRow>();
    [ObservableProperty] private bool _showConnections;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _usbCount = "";
    [ObservableProperty] private bool _usbEmpty;
    [ObservableProperty] private string _error = "";

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnShowConnectionsChanged(bool value)
    {
        if (value) _ = LoadConnectionsAsync();
        else ConnectionRows = Array.Empty<PortRow>();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var lang = Loc.Instance.Lang;
            var (tree, listening) = await Task.Run(() =>
            {
                IReadOnlyList<TreeRow> t;
                try { t = DeviceTree.Usb(_services.Usb.Devices()); }
                catch { t = Array.Empty<TreeRow>(); }
                return (t, PortList.Listening(_services.Ports, _services.Processes, lang));
            });
            SetData(tree, listening);
            if (ShowConnections) await LoadConnectionsAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Поставить готовые данные (тесты и кадры).</summary>
    public void SetData(IReadOnlyList<TreeRow> tree, IReadOnlyList<PortRow> listening)
    {
        _tree = tree;
        _listening = listening;
        Loaded = true;
        Rebuild();
    }

    private async Task LoadConnectionsAsync()
    {
        var lang = Loc.Instance.Lang;
        _connections = await Task.Run(() => PortList.Connections(_services.Ports, _services.Processes, lang));
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleConnections() => ShowConnections = !ShowConnections;

    private void Rebuild()
    {
        var lang = Loc.Instance.Lang;
        UsbRows = _tree.Select(r => Row(r, lang)).ToList();
        UsbEmpty = Loaded && _tree.Count == 0;
        UsbCount = Strings.F("Usb.Count", lang, _tree.Count(r => r.Level > 0 && r.Node.InstanceId.StartsWith("USB", StringComparison.OrdinalIgnoreCase)));
        ApplyFilter();
    }

    public static UsbRowVm Row(TreeRow r, Lang lang)
    {
        var n = r.Node;
        var parts = new List<string>();
        if (n.Manufacturer is { } m && !n.Name.Contains(m, StringComparison.OrdinalIgnoreCase)) parts.Add(m);
        if (r.Functions is { } f) parts.Add(f);
        if (n.Speed is { } s) parts.Add(Strings.T(DeviceTree.SpeedKey(s), lang));
        if (n.MaxPowerMa is { } p) parts.Add((lang == Lang.Ru ? "до " : "up to ") + p + (lang == Lang.Ru ? " мА" : " mA"));
        if (!n.Present) parts.Add(Strings.T("Usb.Disconnected", lang));
        if (n.ProblemCode is { } code and > 0) parts.Insert(0, "⚠ " + Strings.F("Usb.Problem", lang, code));
        return new UsbRowVm(r.Level, n.Name, string.Join(" · ", parts), n.ProblemCode is > 0, r.Level == 0);
    }

    private void ApplyFilter()
    {
        ListeningRows = PortList.Filter(_listening, Filter).ToList();
        ConnectionRows = ShowConnections ? PortList.Filter(_connections, Filter).ToList() : Array.Empty<PortRow>();
    }

    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var r in UsbRows) sb.Append(new string(' ', r.Level * 2)).Append(r.Name).Append(r.Details.Length > 0 ? " - " + r.Details : "").AppendLine();
        sb.AppendLine();
        foreach (var r in ListeningRows) sb.Append(r.ProtoText).Append('\t').Append(r.Local).Append('\t').Append(r.Entry.Pid).Append('\t').AppendLine(r.Program);
        return sb.ToString();
    }

    public void Detach() => Loc.Instance.Changed -= Rebuild;
}
