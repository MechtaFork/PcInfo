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
    private IReadOnlyList<FreeUsbPort> _free = Array.Empty<FreeUsbPort>();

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
            var (tree, free, listening) = await Task.Run(() =>
            {
                IReadOnlyList<TreeRow> t;
                try { t = DeviceTree.Usb(_services.Usb.Devices()); }
                catch { t = Array.Empty<TreeRow>(); }
                IReadOnlyList<FreeUsbPort> f;
                try { f = _services.Usb.FreePorts(); }
                catch { f = Array.Empty<FreeUsbPort>(); }
                return (t, f, PortList.Listening(_services.Ports, _services.Processes, lang));
            });
            SetData(tree, listening, free);
            if (ShowConnections) await LoadConnectionsAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Поставить готовые данные (тесты и кадры).</summary>
    public void SetData(IReadOnlyList<TreeRow> tree, IReadOnlyList<PortRow> listening, IReadOnlyList<FreeUsbPort>? free = null)
    {
        _tree = tree;
        _free = free ?? Array.Empty<FreeUsbPort>();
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
        UsbRows = _tree.Select(r => Row(r, lang, _free)).ToList();
        UsbEmpty = Loaded && _tree.Count == 0;
        UsbCount = Units.Plural(DeviceTree.DeviceCount(_tree), lang, "устройство", "устройства", "устройств", "device", "devices");
        ApplyFilter();
    }

    public static UsbRowVm Row(TreeRow r, Lang lang, IReadOnlyList<FreeUsbPort>? free = null)
    {
        var n = r.Node;
        var title = UsbNames.Title(n);
        var parts = new List<string>();
        if (UsbNames.PortLabel(n, lang) is { } port) parts.Add(port);
        if (UsbNames.Maker(n.Manufacturer) is { } m && !title.Contains(m, StringComparison.OrdinalIgnoreCase)) parts.Add(m);
        if (UsbNames.WindowsName(n) is { } w) parts.Add(Strings.F("Usb.WindowsName", lang, w));
        if (r.Functions is { } f) parts.Add(f);
        if (n.Speed is { } s) parts.Add(Strings.T(DeviceTree.SpeedKey(s), lang));
        if (n.MaxPowerMa is { } p) parts.Add((lang == Lang.Ru ? "до " : "up to ") + p + (lang == Lang.Ru ? " мА" : " mA"));
        if (!n.Present) parts.Add(Strings.T("Usb.Disconnected", lang));
        if (free is not null && UsbNames.FreeLine(free, n.InstanceId, lang) is { } freeLine) parts.Add(freeLine);
        if (n.ProblemCode is { } code and > 0) parts.Insert(0, "⚠ " + Strings.F("Usb.Problem", lang, code));
        return new UsbRowVm(r.Level, title, string.Join(" · ", parts), n.ProblemCode is > 0, r.Level == 0);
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
