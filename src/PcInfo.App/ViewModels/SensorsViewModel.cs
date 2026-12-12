using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;

namespace PcInfo.App.ViewModels;

/// <summary>Строка датчика: значение, мин/макс за окно, точки графика.</summary>
public sealed partial class SensorRowVm : ObservableObject
{
    public SensorRowVm(SensorReading r)
    {
        Id = r.Id;
        Reading = r;
    }

    public string Id { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Name))] private SensorReading _reading;
    [ObservableProperty] private string _valueText = "-";
    [ObservableProperty] private string _rangeText = "";
    [ObservableProperty] private IReadOnlyList<SensorPoint> _points = Array.Empty<SensorPoint>();
    [ObservableProperty] private bool _isHot;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _kindText = "";

    public string Name => SensorRules.DisplayName(Reading, Loc.Instance.Lang);

    public void Relabel() => OnPropertyChanged(nameof(Name));
}

/// <summary>Устройство и его датчики.</summary>
public sealed class SensorGroupVm(string device, DeviceKind kind)
{
    public string Device { get; } = device;
    public DeviceKind Kind { get; } = kind;
    public ObservableCollection<SensorRowVm> Rows { get; } = new();
}

/// <summary>
/// Датчики: опрос раз в секунду в фоне, история за 5 минут, перегрев один раз на эпизод.
/// Строки не пересоздаются на каждом кадре - обновляются на месте (урок ленты истории
/// Paint: пересоздание сотни строк на кадр вешало окно).
/// </summary>
public sealed partial class SensorsViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private readonly Dictionary<string, SensorRowVm> _rows = new(StringComparer.Ordinal);
    private ISensorSource? _source;
    private DispatcherTimer? _timer;
    private bool _busy;
    private bool _userPicked;

    public SensorsViewModel(AppServices services, Func<AppSettings> settings, Action<AppSettings> save)
    {
        _services = services;
        _settings = settings;
        _save = save;
        History = new SensorHistory(300, 600);
        Monitor = new OverheatMonitor(settings().Limits);
        var l = settings().Limits;
        _cpuLimit = Fmt(l.Cpu);
        _gpuLimit = Fmt(l.Gpu);
        _storageLimit = Fmt(l.Storage);
        _boardLimit = Fmt(l.Board);
        Loc.Instance.Changed += Relabel;
    }

    public SensorHistory History { get; }
    public OverheatMonitor Monitor { get; }
    public ObservableCollection<SensorGroupVm> Groups { get; } = new();

    [ObservableProperty] private SensorStatus? _status;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _driverText = "";
    [ObservableProperty] private bool _driverMissing;
    [ObservableProperty] private string? _alertText;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedEmpty))] private SensorRowVm? _selected;

    /// <summary>Датчик выбран, но точек у него нет: над пустым графиком - пометка, почему (ревью 30.10, Б1).</summary>
    public bool SelectedEmpty => Selected is not null && SelectedPoints.Count == 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedEmpty))] private IReadOnlyList<SensorPoint> _selectedPoints = Array.Empty<SensorPoint>();
    [ObservableProperty] private string _selectedTitle = "";
    [ObservableProperty] private string _selectedUnit = "";
    [ObservableProperty] private double _now;
    [ObservableProperty] private DateTime _wallNow = DateTime.MinValue;

    /// <summary>Выбранная щелчком точка большого графика (время на оси; NaN - нет).</summary>
    [ObservableProperty] private double _pickT = double.NaN;
    [ObservableProperty] private string _cpuLimit;
    [ObservableProperty] private string _gpuLimit;
    [ObservableProperty] private string _storageLimit;
    [ObservableProperty] private string _boardLimit;

    /// <summary>Всего предупреждений с запуска (для законов и для звука).</summary>
    public int AlertCount { get; private set; }

    public event Action<OverheatAlert>? Alert;

    /// <summary>Кадр применён (по нему живёт «Обзор»: один опрос датчиков на оба окна).</summary>
    public event Action<double, IReadOnlyList<SensorReading>>? Applied;

    private static string Fmt(double v) => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    public void Start()
    {
        if (_source is not null) return;
        try { _source = _services.Sensors(); }
        catch (Exception e)
        {
            Status = new SensorStatus(false, e.Message, false, _services.IsAdmin());
            UpdateStatus();
            return;
        }
        Status = _source.Status;
        UpdateStatus();
        if (_services.LiveSensors)
        {
            _timer = new DispatcherTimer { Interval = _services.SensorInterval };
            _timer.Tick += async (_, _) => await TickAsync();
            _timer.Start();
            _ = TickAsync();
        }
    }

    /// <summary>Один опрос: чтение в фоне, применение на потоке окна.</summary>
    public async Task TickAsync()
    {
        if (_busy || IsPaused || _source is null) return;
        _busy = true;
        try
        {
            var src = _source;
            var readings = await Task.Run(() =>
            {
                try { return src.Read(); }
                catch { return (IReadOnlyList<SensorReading>)Array.Empty<SensorReading>(); }
            });
            Apply(_services.Clock(), readings);
        }
        finally { _busy = false; }
    }

    /// <summary>Применить кадр показаний (тесты зовут напрямую с ускоренным временем).</summary>
    public void Apply(double t, IReadOnlyList<SensorReading> readings)
    {
        History.Add(t, readings);
        Now = History.Now;
        try { WallNow = _services.WallClock(); }
        catch { WallNow = DateTime.Now; }
        if (Log.Recording)
        {
            Log.Add(WallNow, readings);
            LogStatus = Strings.F("Sensors.Log.Rows", Loc.Instance.Lang, Units.Grouped(Log.Rows, Loc.Instance.Lang), Log.Columns);
        }
        if (double.IsFinite(PickT) && PickT < Now - History.Window) PickT = double.NaN; // точка ушла за край
        foreach (var a in Monitor.Check(readings))
        {
            AlertCount++;
            AlertText = Strings.F("Sensors.Overheat", Loc.Instance.Lang, $"{a.Sensor.Device} / {a.Sensor.Name}",
                Units.Celsius(a.Sensor.Value, Loc.Instance.Lang), Units.Celsius(a.Limit, Loc.Instance.Lang));
            Alert?.Invoke(a);
        }
        if (Monitor.Hot.Count == 0) AlertText = null;

        // Пропавшие из истории датчики - убрать из окна.
        var alive = History.Ids.ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _rows.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            var row = _rows[gone];
            _rows.Remove(gone);
            foreach (var g in Groups) g.Rows.Remove(row);
        }
        foreach (var g in Groups.Where(g => g.Rows.Count == 0).ToList()) Groups.Remove(g);

        foreach (var id in History.Ids)
        {
            var last = History.Last(id)!;
            if (!_rows.TryGetValue(id, out var row))
            {
                row = new SensorRowVm(last);
                _rows[id] = row;
                var group = Groups.FirstOrDefault(g => g.Device == last.Device);
                if (group is null)
                {
                    group = new SensorGroupVm(last.Device, last.DeviceKind);
                    Groups.Add(group);
                }
                group.Rows.Add(row);
            }
            row.Reading = last;
            row.ValueText = Format(last.Value, last.Kind);
            var range = History.Range(id);
            row.RangeText = range is { } r ? $"{Format(r.Min, last.Kind)} … {Format(r.Max, last.Kind)}" : "";
            row.Points = History.Points(id);
            row.IsHot = Monitor.Hot.Contains(id);
            row.KindText = Strings.T("Kind." + last.Kind, Loc.Instance.Lang);
        }
        if (Selected is null || !_rows.ContainsKey(Selected.Id))
        {
            _userPicked = false;
            Choose(DefaultRow());
        }
        else if (!_userPicked && Selected.Points.Count == 0 && DefaultRow() is { Points.Count: > 0 } better)
            Choose(better); // сам выбранный по умолчанию датчик молчит (без прав) - берём тот, у которого есть данные
        else
            SelectedPoints = Selected.Points;
        Applied?.Invoke(t, readings);
    }

    /// <summary>
    /// Датчик по умолчанию для большого графика: температура процессора, любая температура, нагрузка процессора,
    /// любой - но в каждой ступени сперва тот, у кого есть точки.
    /// </summary>
    public SensorRowVm? DefaultRow()
    {
        var rows = Groups.SelectMany(g => g.Rows).ToList();
        Func<SensorRowVm, bool>[] steps =
        {
            r => r.Reading.Kind == SensorKind.Temperature && r.Reading.DeviceKind == DeviceKind.Cpu,
            r => r.Reading.Kind == SensorKind.Temperature,
            r => r.Reading.Kind == SensorKind.Load && r.Reading.DeviceKind == DeviceKind.Cpu,
            _ => true,
        };
        foreach (var step in steps)
            if (rows.FirstOrDefault(r => step(r) && r.Points.Count > 0) is { } withData) return withData;
        return rows.FirstOrDefault(r => steps[0](r)) ?? rows.FirstOrDefault(r => steps[1](r)) ?? rows.FirstOrDefault();
    }

    /// <summary>Выбор человеком (щелчок по строке): больше не подменяем его датчиком по умолчанию.</summary>
    [RelayCommand]
    public void Select(SensorRowVm? row)
    {
        _userPicked = row is not null;
        Choose(row);
    }

    private void Choose(SensorRowVm? row)
    {
        PickT = double.NaN;
        if (Selected is not null) Selected.IsSelected = false;
        Selected = row;
        if (row is null)
        {
            SelectedPoints = Array.Empty<SensorPoint>();
            SelectedTitle = "";
            return;
        }
        row.IsSelected = true;
        SelectedPoints = row.Points;
        SelectedTitle = TitleOf(row);
        SelectedUnit = Unit(row.Reading.Kind, Loc.Instance.Lang);
    }

    private static string TitleOf(SensorRowVm row) =>
        $"{SensorRules.DeviceTitle(row.Reading.DeviceKind, row.Reading.Device, Loc.Instance.Lang)} / {row.Name}";

    /// <summary>Опрос раз в 0,5 с, пока идёт стресс (решение 25.10: датчики раз в 0,5 с); иначе - обычный интервал.</summary>
    public void SetFastPolling(bool fast)
    {
        FastPolling = fast;
        if (_timer is not null) _timer.Interval = fast ? TimeSpan.FromMilliseconds(500) : _services.SensorInterval;
    }

    public bool FastPolling { get; private set; }

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    /// <summary>Журнал датчиков (П-611): запись каждого опроса до суток, выгрузка CSV.</summary>
    public PcInfo.Core.Report.SensorLog Log { get; } = new();

    [ObservableProperty] private bool _logging;
    [ObservableProperty] private string _logStatus = "";

    [RelayCommand]
    public void ToggleLog()
    {
        Logging = !Logging;
        if (Logging) Log.Clear();
        Log.Recording = Logging;
    }

    /// <summary>П-611 (В-23, «Вариант 2»): значок в трее только для оповещений о перегреве; запоминается, по умолчанию выключен.</summary>
    public bool TrayAlerts
    {
        get => _settings().TrayAlerts;
        set
        {
            if (value == _settings().TrayAlerts) return;
            _save(_settings() with { TrayAlerts = value });
            OnPropertyChanged();
            TrayAlertsChanged?.Invoke(value);
        }
    }

    public event Action<bool>? TrayAlertsChanged;

    /// <summary>Строки мини-окна поверх игр по последнему кадру датчиков (MiniSensors.Pick).</summary>
    public IReadOnlyList<MiniRow> MiniRows(IReadOnlyList<SensorReading> frame) => MiniSensors.Pick(frame, _settings().Limits, Loc.Instance.Lang);

    /// <summary>Кнопка «Мини-окно поверх игр»: окно открывает главное окно (одно на программу).</summary>
    public event Action? MiniRequested;

    [RelayCommand]
    public void OpenMini() => MiniRequested?.Invoke();

    /// <summary>Пороги из полей: мусор - прежнее значение, вне 30..120 - к краю.</summary>
    [RelayCommand]
    public void ApplyLimits()
    {
        var old = _settings().Limits;
        double P(string s, double fallback) =>
            double.TryParse(s.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? Thresholds.Clamp(v, fallback) : fallback;
        var limits = new Thresholds(P(CpuLimit, old.Cpu), P(GpuLimit, old.Gpu), P(StorageLimit, old.Storage), P(BoardLimit, old.Board));
        Monitor.Limits = limits;
        CpuLimit = Fmt(limits.Cpu);
        GpuLimit = Fmt(limits.Gpu);
        StorageLimit = Fmt(limits.Storage);
        BoardLimit = Fmt(limits.Board);
        _save(_settings() with { Limits = limits });
    }

    public static string Unit(SensorKind k, Lang lang) => k switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Load => "%",
        SensorKind.Clock => lang == Lang.Ru ? "МГц" : "MHz",
        SensorKind.Fan => lang == Lang.Ru ? "об/мин" : "RPM",
        SensorKind.Power => lang == Lang.Ru ? "Вт" : "W",
        SensorKind.Data => lang == Lang.Ru ? "МБ" : "MB",
        _ => "",
    };

    public static string Format(double? v, SensorKind k)
    {
        if (v is not { } x || !double.IsFinite(x)) return "-";
        var lang = Loc.Instance.Lang;
        if (k == SensorKind.Data) return Units.Bytes((long)Math.Round(Math.Max(0, x) * 1024 * 1024), lang);
        var digits = k is SensorKind.Power or SensorKind.Other ? 1 : 0;
        var u = Unit(k, lang);
        return Units.Number(x, digits, lang) + (u.Length > 0 ? (k == SensorKind.Load ? " %" : " " + u) : "");
    }

    private void UpdateStatus()
    {
        var lang = Loc.Instance.Lang;
        var s = Status;
        if (s is null) return;
        StatusText = !s.Started ? Strings.F("Sensors.Unavailable", lang, s.Error ?? "?")
                   : !s.IsAdmin ? Strings.T("Sensors.NoAdmin", lang)
                   : "";
        DriverMissing = s.Started && !s.DriverInstalled;
        DriverText = s.DriverInstalled ? Strings.T("Sensors.Driver.Ok", lang) : Strings.T("Sensors.NoDriver", lang);
    }

    private void Relabel()
    {
        UpdateStatus();
        foreach (var r in _rows.Values)
        {
            r.Relabel();
            r.ValueText = Format(r.Reading.Value, r.Reading.Kind);
            r.KindText = Strings.T("Kind." + r.Reading.Kind, Loc.Instance.Lang);
        }
        if (Selected is not null)
        {
            SelectedUnit = Unit(Selected.Reading.Kind, Loc.Instance.Lang);
            SelectedTitle = TitleOf(Selected);
        }
    }

    public void Dispose()
    {
        Loc.Instance.Changed -= Relabel;
        _timer?.Stop();
        _timer = null;
        try { _source?.Dispose(); }
        catch { /* библиотека датчиков при закрытии иногда бросает - закрытию это не мешает */ }
        _source = null;
    }
}
