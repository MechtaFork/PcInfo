using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Overview;
using PcInfo.Core.Sensors;

namespace PcInfo.App.ViewModels;

/// <summary>Строка слева в «Обзоре»: название, модель, текущее значение и маленький график.</summary>
public sealed partial class OverviewRowVm(string id, OverviewKind kind) : ObservableObject
{
    public string Id { get; } = id;
    public OverviewKind Kind { get; } = kind;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _subtitle = "";
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private IReadOnlyList<SensorPoint> _points = Array.Empty<SensorPoint>();
    [ObservableProperty] private bool _isSelected;
    public OverviewItem? Item { get; set; }
}

/// <summary>Маленький график движка видеокарты (3D, копирование, кодирование и декодирование видео).</summary>
public sealed partial class EngineChartVm(string id) : ObservableObject
{
    public string Id { get; } = id;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private IReadOnlyList<SensorPoint> _points = Array.Empty<SensorPoint>();
}

/// <summary>
/// «Обзор» как «Производительность» Диспетчера задач (Алексей 25.10): слева список (процессор, память, диски,
/// видеокарты, сеть) с маленьким графиком и %, справа у выбранного - большой график за 60 с / 5 мин и подробности,
/// у памяти, дисков и видеопамяти - полоса «занято из всего». Живёт по кадрам страницы «Датчики» (один опрос
/// библиотеки на обе страницы) и по счётчикам Windows. История ограничена, как у датчиков.
/// </summary>
public sealed partial class OverviewViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly SensorsViewModel _sensors;
    private readonly Dictionary<string, OverviewRowVm> _rows = new(StringComparer.Ordinal);
    private ISystemStatsSource? _stats;
    private bool _busy;
    private SystemStats? _lastStats;
    private IReadOnlyList<SensorReading> _lastSensors = Array.Empty<SensorReading>();

    public OverviewViewModel(AppServices services, SensorsViewModel sensors)
    {
        _services = services;
        _sensors = sensors;
        History = new SensorHistory(300, 600);
        _sensors.Applied += OnSensorsApplied;
        Loc.Instance.Changed += Relabel;
    }

    public SensorHistory History { get; }
    public ObservableCollection<OverviewRowVm> Rows { get; } = new();

    /// <summary>Движки выбранной видеокарты (этап 12, «как в оригинальном»).</summary>
    public ObservableCollection<EngineChartVm> Engines { get; } = new();

    /// <summary>Сведения «Железа» для базовой скорости, кэша, гнёзд памяти и драйвера.</summary>
    public Func<HardwareSnapshot?> Hardware { get; set; } = () => null;

    /// <summary>Структура памяти полосой: используется / изменено / ожидание / свободно (доли, сумма 1).</summary>
    [ObservableProperty] private MemoryParts? _parts;
    [ObservableProperty] private string _partsText = "";

    public bool HasParts => Parts is not null;
    public System.Windows.GridLength PartInUse => Star(Parts?.InUse);
    public System.Windows.GridLength PartModified => Star(Parts?.Modified);
    public System.Windows.GridLength PartStandby => Star(Parts?.Standby);
    public System.Windows.GridLength PartFree => Star(Parts?.Free);

    private System.Windows.GridLength Star(long? v) => Parts is { Total: > 0 } p && v is { } x ? new((double)x / p.Total, System.Windows.GridUnitType.Star) : new(0, System.Windows.GridUnitType.Star);

    partial void OnPartsChanged(MemoryParts? value)
    {
        foreach (var n in new[] { nameof(HasParts), nameof(PartInUse), nameof(PartModified), nameof(PartStandby), nameof(PartFree) }) OnPropertyChanged(n);
    }

    public bool HasEngines => Engines.Count > 0;

    [ObservableProperty] private OverviewRowVm? _selected;
    [ObservableProperty] private string _detailTitle = "";
    [ObservableProperty] private string _detailModel = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _detailRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<SensorPoint> _detailPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private double? _usedFraction;
    [ObservableProperty] private string _barText = "";
    [ObservableProperty] private double _now;
    [ObservableProperty] private DateTime _wallNow = DateTime.MinValue;
    [ObservableProperty] private double _window = 60;
    [ObservableProperty] private double _pickT = double.NaN;
    [ObservableProperty] private SensorKind _chartKind = SensorKind.Load;
    [ObservableProperty] private string _chartUnit = "%";

    /// <summary>У выбранного нет точек: над графиком - пометка «нет данных».</summary>
    public bool DetailEmpty => Selected is not null && DetailPoints.Count == 0;

    partial void OnDetailPointsChanged(IReadOnlyList<SensorPoint> value) => OnPropertyChanged(nameof(DetailEmpty));

    public bool HasBar => UsedFraction is not null;
    partial void OnUsedFractionChanged(double? value) => OnPropertyChanged(nameof(HasBar));

    private void OnSensorsApplied(double t, IReadOnlyList<SensorReading> readings)
    {
        _lastSensors = readings;
        if (!_services.LiveSensors)
        {
            // Кадры заданы руками (законы, кадры README): счётчики читаются сразу, без фонового потока.
            var src = _stats ??= Create();
            SystemStats stats;
            try { stats = src.Read(); }
            catch { stats = SystemStats.Empty; }
            Apply(t, readings, stats);
            return;
        }
        _ = ReadStatsAndApplyAsync(t, readings);
    }

    private async Task ReadStatsAndApplyAsync(double t, IReadOnlyList<SensorReading> readings)
    {
        if (_busy) { Apply(t, readings, _lastStats); return; }
        _busy = true;
        try
        {
            var src = _stats ??= Create();
            var stats = await Task.Run(() =>
            {
                try { return src.Read(); }
                catch { return SystemStats.Empty; }
            });
            Apply(t, readings, stats);
        }
        finally { _busy = false; }
    }

    private ISystemStatsSource Create()
    {
        try { return _services.Stats(); }
        catch { return new NoSystemStats(); }
    }

    /// <summary>Применить кадр (законы зовут напрямую).</summary>
    public void Apply(double t, IReadOnlyList<SensorReading> sensors, SystemStats? stats)
    {
        _lastStats = stats;
        _lastSensors = sensors;
        var lang = Loc.Instance.Lang;
        var items = OverviewBuilder.Build(stats, sensors, lang);
        var extra = stats?.Extra;
        var engines = new List<SensorReading>();
        if (extra is not null)
            foreach (var g in items.Where(i => i.Kind == OverviewKind.Gpu))
                if (PerfDetails.AdapterFor(g.Model, extra) is { } a)
                    foreach (var (type, pct) in PerfDetails.Engines(a, extra).Take(4))
                        engines.Add(new SensorReading(g.Id + "/eng/" + type, g.Model ?? "", DeviceKind.Other, type, SensorKind.Load, pct));
        History.Add(t, items.Select(i => new SensorReading(i.Id, i.Model ?? "", DeviceKind.Other, i.Title,
            i.Kind == OverviewKind.Network ? SensorKind.Data : SensorKind.Load, i.ChartValue)).Concat(engines));
        Now = History.Now;
        try { WallNow = _services.WallClock(); }
        catch { WallNow = DateTime.Now; }
        if (double.IsFinite(PickT) && PickT < Now - History.Window) PickT = double.NaN;
        Show(items, lang);
    }

    private void Show(IReadOnlyList<OverviewItem> items, Lang lang)
    {

        var alive = items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _rows.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            Rows.Remove(_rows[gone]);
            _rows.Remove(gone);
        }
        foreach (var item in items)
        {
            if (!_rows.TryGetValue(item.Id, out var row))
            {
                row = new OverviewRowVm(item.Id, item.Kind);
                _rows[item.Id] = row;
                Rows.Add(row);
            }
            row.Item = item;
            row.Title = item.Title;
            row.Subtitle = item.Model ?? "";
            row.ValueText = ShortValue(item, lang);
            row.Points = History.Points(item.Id);
        }
        if (Selected is null || !_rows.ContainsKey(Selected.Id)) Select(Rows.FirstOrDefault());
        else Detail();
    }

    public static string ShortValue(OverviewItem i, Lang lang)
    {
        if (i.Kind == OverviewKind.Network)
            return i.InBps is null && i.OutBps is null ? Strings.T("Ov.NoData", lang)
                : $"↓ {Units.Rate(i.InBps ?? 0, lang)}  ↑ {Units.Rate(i.OutBps ?? 0, lang)}";
        var parts = new List<string> { i.Percent is { } p ? Units.Number(p, 0, lang) + " %" : Strings.T("Ov.NoData", lang) };
        if (i.TempC is { } c) parts.Add(Units.Celsius(c, lang));
        if (i.Kind == OverviewKind.Memory && i.Used is { } u && i.Total is { } tot) parts.Add($"{Units.Bytes(u, lang)} / {Units.Bytes(tot, lang)}");
        return string.Join(" · ", parts);
    }

    /// <summary>Подробности выбранного: загрузка, температура, частота, занято / свободно / всего, скорости.</summary>
    public static IReadOnlyList<InfoRow> DetailRowsOf(OverviewItem i, Lang lang)
    {
        string T(string k) => Strings.T(k, lang);
        var none = T("Ov.NoData");
        var rows = new List<InfoRow>();
        if (i.Kind != OverviewKind.Network)
            rows.Add(new InfoRow(i.Kind == OverviewKind.Disk ? T("Ov.Active") : T("Ov.Load"), i.Percent is { } p ? Units.Number(p, 0, lang) + " %" : none));
        if (i.Kind is OverviewKind.Cpu or OverviewKind.Gpu)
        {
            rows.Add(new InfoRow(T("Ov.Temp"), i.TempC is { } c ? Units.Celsius(c, lang) : none));
            rows.Add(new InfoRow(T("Ov.Clock"), i.ClockMhz is { } m ? Units.Mhz((int)Math.Round(m), lang) : none));
        }
        if (i.Kind is OverviewKind.Memory or OverviewKind.Disk or OverviewKind.Gpu && i.Total is { } total)
        {
            var label = i.Kind == OverviewKind.Gpu ? T("Ov.Vram") + ": " : "";
            rows.Add(new InfoRow(label + T("Ov.Used"), i.Used is { } u ? Units.Bytes(u, lang) : none));
            rows.Add(new InfoRow(label + T("Ov.Free"), i.Used is { } u2 ? Units.Bytes(total - u2, lang) : none));
            rows.Add(new InfoRow(label + T("Ov.Total"), Units.Bytes(total, lang)));
        }
        if (i.Kind == OverviewKind.Disk)
        {
            rows.Add(new InfoRow(T("Ov.Read"), i.InBps is { } r ? Units.Rate(r, lang) : none));
            rows.Add(new InfoRow(T("Ov.Write"), i.OutBps is { } w ? Units.Rate(w, lang) : none));
        }
        if (i.Kind == OverviewKind.Network)
        {
            rows.Add(new InfoRow(T("Ov.In"), i.InBps is { } r ? Units.Rate(r, lang) : none));
            rows.Add(new InfoRow(T("Ov.Out"), i.OutBps is { } w ? Units.Rate(w, lang) : none));
            if (i.Percent is { } p) rows.Add(new InfoRow(T("Ov.Load"), Units.Number(p, 1, lang) + " %"));
        }
        return rows;
    }

    [RelayCommand]
    public void Select(OverviewRowVm? row)
    {
        if (Selected is not null) Selected.IsSelected = false;
        Selected = row;
        PickT = double.NaN;
        if (row is not null) row.IsSelected = true;
        Detail();
    }

    [RelayCommand]
    public void SetWindow(string seconds)
    {
        if (double.TryParse(seconds, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && s is >= 10 and <= 300)
            Window = s;
    }

    private void Detail()
    {
        var lang = Loc.Instance.Lang;
        var row = Selected;
        if (row?.Item is not { } i)
        {
            DetailTitle = "";
            DetailModel = "";
            DetailRows = Array.Empty<InfoRow>();
            DetailPoints = Array.Empty<SensorPoint>();
            Parts = null;
            Engines.Clear();
            UsedFraction = null;
            BarText = "";
            return;
        }
        DetailTitle = i.Title;
        DetailModel = i.Model ?? "";
        var extra = _lastStats?.Extra;
        HardwareSnapshot? hw;
        try { hw = Hardware(); }
        catch { hw = null; }
        var more = PerfDetails.Rows(i, extra, hw, lang);
        var basic = DetailRowsOf(i, lang);
        // у памяти «Используется» и «Доступно» подробнее, чем «Занято» и «Свободно» - вторых не повторяем
        if (i.Kind == OverviewKind.Memory && more.Any(r => r.Label == Strings.T("Ov.InUse", lang)))
            basic = basic.Where(r => r.Label != Strings.T("Ov.Used", lang) && r.Label != Strings.T("Ov.Free", lang)).ToList();
        DetailRows = basic.Concat(more).ToList();
        Parts = i.Kind == OverviewKind.Memory ? PerfDetails.Parts(extra?.Memory) : null;
        PartsText = Parts is { } mp ? string.Join("   ", new[] { ("Ov.Part.InUse", mp.InUse), ("Ov.Part.Modified", mp.Modified), ("Ov.Part.Standby", mp.Standby), ("Ov.Part.Free", mp.Free) }
            .Select(x => Strings.T(x.Item1, lang) + " " + Units.Bytes(x.Item2, lang))) : "";
        var prefix = i.Id + "/eng/";
        var ids = i.Kind == OverviewKind.Gpu ? History.Ids.Where(x => x.StartsWith(prefix, StringComparison.Ordinal)).ToList() : new List<string>();
        if (Engines.Select(e => e.Id).SequenceEqual(ids) is false)
        {
            Engines.Clear();
            foreach (var id in ids) Engines.Add(new EngineChartVm(id));
            OnPropertyChanged(nameof(HasEngines));
        }
        foreach (var e in Engines)
        {
            var type = e.Id[prefix.Length..];
            e.Title = PerfDetails.EngineName(type, lang);
            e.Points = History.Points(e.Id);
            e.ValueText = e.Points.Count > 0 ? Units.Number(e.Points[^1].Value, 0, lang) + " %" : Strings.T("Ov.NoData", lang);
        }
        DetailPoints = row.Points;
        ChartKind = i.Kind == OverviewKind.Network ? SensorKind.Other : SensorKind.Load;
        ChartUnit = i.Kind == OverviewKind.Network ? (lang == Lang.Ru ? "Б/с" : "B/s") : "%";
        UsedFraction = OverviewBuilder.UsedFraction(i);
        BarText = UsedFraction is { } f && i.Used is { } u && i.Total is { } t
            ? Strings.F("Ov.Bar", lang, Units.Bytes(u, lang), Units.Bytes(t, lang), Units.Number(f * 100, 0, lang) + " %")
            : "";
    }

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        Show(OverviewBuilder.Build(_lastStats, _lastSensors, lang), lang);
    }

    public void Dispose()
    {
        _sensors.Applied -= OnSensorsApplied;
        Loc.Instance.Changed -= Relabel;
        try { _stats?.Dispose(); }
        catch { /* закрытие счётчиков не должно ронять выход */ }
        _stats = null;
    }
}
