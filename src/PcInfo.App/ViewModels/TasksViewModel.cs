using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Tasks;

namespace PcInfo.App.ViewModels;

/// <summary>Строка таблиц диспетчера задач: ключ (группа, PID, имя службы...), отступ, колонки текстом и числа для заливки.</summary>
public sealed partial class TaskRowVm : ObservableObject
{
    public TaskRowVm(string key) => Key = key;
    public string Key { get; }
    public int Pid { get; set; }
    public int Depth { get; set; }
    public double Indent => Depth * 22;
    public ProcGroup? Header { get; set; }
    public bool IsHeader => Header is not null;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string _c1 = "";
    [ObservableProperty] private string _c2 = "";
    [ObservableProperty] private string _c3 = "";
    [ObservableProperty] private string _c4 = "";
    [ObservableProperty] private string _c5 = "";
    [ObservableProperty] private string _c6 = "";
    /// <summary>Нагрузка 0..1 у ЦП, памяти, диска, ГП - светлее/темнее заливка ячейки, как в Диспетчере задач.</summary>
    [ObservableProperty] private double _h1;
    [ObservableProperty] private double _h2;
    [ObservableProperty] private double _h3;
    [ObservableProperty] private double _h4;
    [ObservableProperty] private bool _canExpand;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isCritical;
    public object? Tag { get; set; }
}

/// <summary>Заголовок колонки: подпись, сортировка (null - колонка не сортируется), стрелка у текущей.</summary>
public sealed partial class TaskHeaderVm : ObservableObject
{
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private ProcSort? _sort;
    [ObservableProperty] private string _arrow = "";
    [ObservableProperty] private string? _hint;
}

/// <summary>
/// Этап 12 (Алексей 04.11): полноценный диспетчер задач внутри PcInfo. Вкладки Процессы (приложения, фоновые, Windows;
/// приложение и его процессы одной строкой), Подробности, Автозагрузка, Службы, Пользователи, Журнал приложений;
/// «Производительность» - страница «Обзор». Действия только над выбранным PID и только по нажатию: снять задачу,
/// завершить дерево, приоритет, сходство, эффективность, расположение, свойства, поиск, дамп, перезапуск Проводника,
/// новая задача. Системные процессы - с предупреждением; отказ в доступе - «Повторить от администратора» (UAC).
/// </summary>
public sealed partial class TasksViewModel : ObservableObject, IDisposable
{
    public static readonly string[] TabKeys = { "procs", "details", "startup", "services", "users", "history" };
    private readonly AppServices _services;
    private readonly Dictionary<string, TaskRowVm> _vms = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private DispatcherTimer? _timer;
    private ProcSnapshot? _prev;
    private ProcSnapshot? _cur;
    private List<ProcRow> _rows = new();
    private IReadOnlyList<StartupItem> _startup = Array.Empty<StartupItem>();
    private IReadOnlyList<ServiceItem> _svcs = Array.Empty<ServiceItem>();
    private IReadOnlyList<UserSession> _sessions = Array.Empty<UserSession>();
    private bool _busy;

    public TasksViewModel(AppServices services)
    {
        _services = services;
        var lang = Loc.Instance.Lang;
        foreach (var k in TabKeys) Tabs.Add(new ChoiceOption(k, Strings.T("Task.Tab." + k, lang)));
        Tabs[0].IsChecked = true;
        foreach (var s in Enum.GetValues<RefreshSpeed>()) Speeds.Add(new ChoiceOption(s.ToString(), Strings.T("Task.Speed." + s, lang)) { IsChecked = s == RefreshSpeed.Normal });
        Loc.Instance.Changed += OnLang;
        UpdateColumns();
    }

    public ObservableCollection<ChoiceOption> Tabs { get; } = new();
    public ObservableCollection<ChoiceOption> Speeds { get; } = new();
    public ObservableCollection<TaskRowVm> Rows { get; } = new();
    public ObservableCollection<ChoiceOption> Cpus { get; } = new();

    /// <summary>Семь заголовков: имя и шесть колонок (лишние у вкладки - пустые и нулевой ширины).</summary>
    public IReadOnlyList<TaskHeaderVm> Headers { get; } = Enumerable.Range(0, 7).Select(_ => new TaskHeaderVm()).ToList();

    /// <summary>Ширина колонки чисел; имя занимает остальное.</summary>
    public const double ColWidth = 104;
    private double _avail = 1000;
    [ObservableProperty] private System.Windows.GridLength _w1 = new(ColWidth);
    [ObservableProperty] private System.Windows.GridLength _w2 = new(ColWidth);
    [ObservableProperty] private System.Windows.GridLength _w3 = new(ColWidth);
    [ObservableProperty] private System.Windows.GridLength _w4 = new(ColWidth);
    [ObservableProperty] private System.Windows.GridLength _w5 = new(ColWidth);
    [ObservableProperty] private System.Windows.GridLength _w6 = new(ColWidth);

    /// <summary>Во сколько раз колонка шире обычной (длинные подписи: «Пользователь», «Автоматически», издатель).</summary>
    public double[] ColumnScale => Tab switch
    {
        "procs" => new[] { 0.9, 1, 1, 0.8, 1.45, 1.15 },
        "details" => new[] { 0.8, 1.3, 0.8, 1, 0.9, 1.25 },
        "startup" => new[] { 1.9, 1.1, 1.8, 1, 1, 1 },
        "services" => new[] { 0.8, 1.3, 1.35, 1.6, 1, 1 },
        "users" => new[] { 0.9, 1, 1, 1, 1, 1 },
        _ => new[] { 1, 1.1, 1, 1, 1, 1 },
    };

    /// <summary>Сколько колонок кроме имени видно: сколько есть у вкладки и сколько влезает (имя - не уже 200 px).</summary>
    public int VisibleColumns
    {
        get
        {
            var scale = ColumnScale;
            var n = 0;
            var used = 200.0;
            while (n < Columns.Count - 1 && used + scale[n] * ColWidth <= _avail) used += scale[n++] * ColWidth;
            return Math.Max(1, n);
        }
    }

    /// <summary>Ширина таблицы (окно зовёт при раскладке): в узком окне правые колонки прячутся, а не налезают.</summary>
    public void SetAvailableWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0 || Math.Abs(width - _avail) < 1) return;
        _avail = width;
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        var cols = Columns;
        var vis = VisibleColumns;
        var scale = ColumnScale;
        var w = Enumerable.Range(1, 6).Select(k => new System.Windows.GridLength(k <= vis ? Math.Round(ColWidth * scale[k - 1]) : 0)).ToArray();
        (W1, W2, W3, W4, W5, W6) = (w[0], w[1], w[2], w[3], w[4], w[5]);
        for (var i = 0; i < Headers.Count; i++)
        {
            var h = Headers[i];
            var has = i < cols.Count && (i == 0 || i <= vis);
            h.Text = has ? cols[i].Text : "";
            h.Sort = has ? cols[i].Sort : null;
            h.Arrow = has && cols[i].Sort is { } so && so == SortBy ? (SortDesc ? "\uE70D" : "\uE70E") : "";
            h.Hint = has && cols[i].Sort is not null ? Strings.F("Task.SortHint", Loc.Instance.Lang, cols[i].Text) : null;
        }
        OnPropertyChanged(nameof(VisibleColumns));
    }

    [ObservableProperty] private string _tab = "procs";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private ProcSort _sortBy = ProcSort.Cpu;
    [ObservableProperty] private bool _sortDesc = true;
    [ObservableProperty] private RefreshSpeed _speed = RefreshSpeed.Normal;
    [ObservableProperty] private TaskRowVm? _selected;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _alwaysOnTop;
    [ObservableProperty] private string _runText = "";
    [ObservableProperty] private bool _runAdmin;
    [ObservableProperty] private bool _runOpen;
    [ObservableProperty] private bool _affinityOpen;
    [ObservableProperty] private bool _priorityOpen;
    [ObservableProperty] private bool _active;

    /// <summary>Узкое окно: вторичные кнопки - под «Ещё», чтобы таблица была видна на первом экране.</summary>
    [ObservableProperty] private bool _compact;
    [ObservableProperty] private bool _moreOpen;

    public bool ShowSecondary => !Compact || MoreOpen;
    partial void OnCompactChanged(bool value) => OnPropertyChanged(nameof(ShowSecondary));
    partial void OnMoreOpenChanged(bool value) => OnPropertyChanged(nameof(ShowSecondary));

    /// <summary>Действие, которому отказали в доступе: кнопка «Повторить от администратора» (verb, аргумент, подпись).</summary>
    [ObservableProperty] private (string Verb, string Arg)? _pendingAdmin;

    public bool HasPendingAdmin => PendingAdmin is not null;
    partial void OnPendingAdminChanged((string Verb, string Arg)? value) => OnPropertyChanged(nameof(HasPendingAdmin));

    /// <summary>Подтверждение (окно: MessageBox; законы - свой ответ). Без подтверждения необратимое не делается.</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>Перейти на «Обзор» (вкладка «Производительность»).</summary>
    public Action? ShowPerformance { get; set; }

    /// <summary>Папка дампов (как у Диспетчера задач - временная папка пользователя).</summary>
    public string DumpFolder { get; set; } = Path.GetTempPath();

    public IReadOnlyList<ProcRow> ProcRows => _rows;
    public ProcSnapshot? Snapshot => _cur;

    public bool IsProcTab => Tab is "procs" or "details";
    public bool IsStartupTab => Tab == "startup";
    public bool IsServicesTab => Tab == "services";
    public bool HasProcSelection => Selected is { Pid: > 0 } && IsProcTab;
    public bool HasStartupSelection => Selected?.Tag is StartupItem && IsStartupTab;
    public bool HasServiceSelection => Selected?.Tag is ServiceItem && IsServicesTab;

    /// <summary>Заголовки колонок текущей вкладки (для шапки таблицы) и какая сортировка у каждой.</summary>
    public IReadOnlyList<(string Text, ProcSort? Sort)> Columns => Tab switch
    {
        "procs" => new (string, ProcSort?)[] { (T("Task.Col.Name"), ProcSort.Name), (T("Task.Col.Cpu"), ProcSort.Cpu), (T("Task.Col.Memory"), ProcSort.Memory), (T("Task.Col.Disk"), ProcSort.Disk), (T("Task.Col.Gpu"), ProcSort.Gpu), (T("Task.Col.GpuEngine"), null), (T("Task.Col.Power"), null) },
        "details" => new (string, ProcSort?)[] { (T("Task.Col.Name"), ProcSort.Name), (T("Task.Col.Pid"), ProcSort.Pid), (T("Task.Col.User"), null), (T("Task.Col.Cpu"), ProcSort.Cpu), (T("Task.Col.Memory"), ProcSort.Memory), (T("Task.Col.Threads"), ProcSort.Threads), (T("Task.Col.Arch"), null) },
        "startup" => new (string, ProcSort?)[] { (T("Task.Col.Name"), null), (T("Task.Col.Publisher"), null), (T("Task.Col.State"), null), (T("Task.Col.Where"), null) },
        "services" => new (string, ProcSort?)[] { (T("Task.Col.Name"), null), (T("Task.Col.Pid"), null), (T("Task.Col.State"), null), (T("Task.Col.StartType"), null), (T("Task.Col.Group"), null) },
        "users" => new (string, ProcSort?)[] { (T("Task.Col.User"), null), (T("Task.Col.Session"), null), (T("Task.Col.Procs"), null), (T("Task.Col.Cpu"), null), (T("Task.Col.Memory"), null), (T("Task.Col.Disk"), null) },
        _ => new (string, ProcSort?)[] { (T("Task.Col.Name"), null), (T("Task.Col.Procs"), null), (T("Task.Col.CpuTime"), null), (T("Task.Col.Read"), null), (T("Task.Col.Written"), null), (T("Task.Col.Since"), null) },
    };

    private static string T(string k) => Strings.T(k, Loc.Instance.Lang);

    /// <summary>Страница видна: обновление по таймеру с выбранной скоростью; скрыта - таймер стоит (ничего не крутится зря).</summary>
    partial void OnActiveChanged(bool value)
    {
        if (value) { Refresh(); StartTimer(); }
        else _timer?.Stop();
    }

    private void StartTimer()
    {
        if (!_services.LiveSensors || !Active) return;
        _timer?.Stop();
        if (TaskMath.Interval(Speed) is not { } sec) return;
        _timer ??= new DispatcherTimer();
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Interval = TimeSpan.FromSeconds(sec);
        _timer.Start();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var src = _services.Tasks;
            var needGpu = Tab == "procs";
            var data = await Task.Run(() => (Snap: Safe(src.Take), Win: Safe(src.WindowPids), Gpu: needGpu ? Safe(src.GpuEngines) : null));
            Apply(data.Snap, data.Win, data.Gpu);
        }
        finally { _busy = false; }
    }

    private static T2? Safe<T2>(Func<T2> f) where T2 : class
    {
        try { return f(); }
        catch { return null; }
    }

    [RelayCommand]
    private void SelectTab(ChoiceOption o)
    {
        foreach (var t in Tabs) t.IsChecked = t == o;
        Tab = o.Key;
    }

    partial void OnTabChanged(string value)
    {
        Selected = null;
        if (value == "startup") LoadStartup();
        if (value == "services") LoadServices();
        if (value == "users") _sessions = Safe(_services.Tasks.Sessions) ?? Array.Empty<UserSession>();
        foreach (var n in new[] { nameof(IsProcTab), nameof(IsStartupTab), nameof(IsServicesTab), nameof(Columns) }) OnPropertyChanged(n);
        UpdateColumns();
        Build();
    }

    [RelayCommand]
    private void SelectSpeed(ChoiceOption o)
    {
        foreach (var s in Speeds) s.IsChecked = s == o;
        Speed = Enum.Parse<RefreshSpeed>(o.Key);
    }

    partial void OnSpeedChanged(RefreshSpeed value)
    {
        if (TaskMath.Interval(value) is null) _timer?.Stop();
        else StartTimer();
    }

    partial void OnQueryChanged(string value) => Build();

    partial void OnSelectedChanged(TaskRowVm? oldValue, TaskRowVm? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        PendingAdmin = null;
        foreach (var n in new[] { nameof(HasProcSelection), nameof(HasStartupSelection), nameof(HasServiceSelection) }) OnPropertyChanged(n);
    }

    /// <summary>Сортировка по колонке: повторный щелчок - обратный порядок; у имени - по алфавиту сначала.</summary>
    [RelayCommand]
    public void SortColumn(ProcSort by)
    {
        if (SortBy == by) SortDesc = !SortDesc;
        else { SortBy = by; SortDesc = by is not (ProcSort.Name or ProcSort.Pid); }
        UpdateColumns();
        Build();
    }

    /// <summary>Снять новый снимок и показать (законы зовут напрямую; окно - по таймеру).</summary>
    public void Refresh()
    {
        var src = _services.Tasks;
        Apply(Safe(src.Take), Safe(src.WindowPids), Tab == "procs" ? Safe(src.GpuEngines) : null);
    }

    public void Apply(ProcSnapshot? snap, IReadOnlySet<int>? windows, IReadOnlyList<GpuEngineSample>? gpu)
    {
        if (snap is null) { Status = T("Task.NoData"); return; }
        _prev = _cur;
        _cur = snap;
        var win = windows ?? new HashSet<int>();
        var rows = ProcessMath.Rows(_prev, snap, win.Contains);
        if (gpu is not null) rows = TaskMath.WithGpu(rows, TaskMath.PerProcess(gpu));
        _rows = rows;
        var lang = Loc.Instance.Lang;
        var cpu = Math.Min(100, rows.Where(r => r.Pid != 0).Sum(r => r.CpuPercent));
        Summary = Strings.F("Task.Summary", lang, rows.Count, rows.Sum(r => r.S.Threads).ToString("#,0"), Units.Number(cpu, 0, lang) + " %",
            Units.Bytes(rows.Sum(r => r.S.PrivateBytes), lang));
        Build();
    }

    private void LoadStartup() => _startup = Safe(_services.Tasks.Startup) ?? Array.Empty<StartupItem>();

    private void LoadServices() => _svcs = Safe(_services.Tasks.Services) ?? Array.Empty<ServiceItem>();

    /// <summary>Перестроить строки вкладки (фильтр, сортировка, раскрытые группы); строки с тем же ключом переиспользуются - выбор не прыгает.</summary>
    public void Build()
    {
        var lang = Loc.Instance.Lang;
        var list = new List<TaskRowVm>();
        var q = Query?.Trim() ?? "";
        switch (Tab)
        {
            case "procs":
                var groups = TaskMath.SortGroups(TaskMath.Groups(_rows.Where(r => r.Pid != 0)), SortBy, SortDesc);
                foreach (var cat in Enum.GetValues<ProcGroup>())
                {
                    var inCat = groups.Where(g => g.Group == cat && (q.Length == 0 || g.Members.Any(m => ProcessMath.Matches(m, q)))).ToList();
                    if (inCat.Count == 0) continue;
                    var h = Vm("h/" + cat);
                    h.Header = cat;
                    h.Name = Strings.F("Task.Group." + cat, lang, inCat.Count);
                    list.Add(h);
                    foreach (var g in inCat)
                    {
                        var key = "g/" + cat + "/" + g.Name.ToLowerInvariant();
                        var vm = Vm(key);
                        vm.Pid = g.Members.Count == 1 ? g.Members[0].Pid : 0;
                        vm.Tag = g;
                        vm.CanExpand = g.Members.Count > 1;
                        vm.IsExpanded = vm.CanExpand && _expanded.Contains(key);
                        vm.IsCritical = g.Members.Any(m => ProcessMath.IsCritical(m.S));
                        FillGroup(vm, g, lang);
                        list.Add(vm);
                        if (!vm.IsExpanded) continue;
                        foreach (var m in ProcessMath.Sort(g.Members, SortBy, SortDesc))
                        {
                            var c = Vm("p/" + m.Pid);
                            c.Depth = 1;
                            c.Pid = m.Pid;
                            c.Tag = m;
                            c.IsCritical = ProcessMath.IsCritical(m.S);
                            FillGroup(c, new ProcAppGroup(m.Name, m.Group, new[] { m }), lang);
                            c.Name = m.Name + "  (" + m.Pid + ")";
                            list.Add(c);
                        }
                    }
                }
                break;
            case "details":
                foreach (var r in ProcessMath.Sort(_rows.Where(r => ProcessMath.Matches(r, q)), SortBy, SortDesc))
                {
                    var vm = Vm("d/" + r.Pid);
                    var x = r.Pid == 0 ? ProcExtra.None : SafeExtra(r.S);
                    vm.Pid = r.Pid;
                    vm.Tag = r;
                    vm.IsCritical = ProcessMath.IsCritical(r.S);
                    vm.Name = r.Name;
                    vm.Note = x.CommandLine;
                    vm.C1 = r.Pid.ToString();
                    vm.C2 = x.User ?? "";
                    vm.C3 = Units.Number(r.CpuPercent, 0, lang);
                    vm.C4 = Units.Bytes(r.S.PrivateBytes, lang);
                    vm.C5 = r.S.Threads.ToString();
                    vm.C6 = x.Arch ?? "";
                    vm.H3 = r.CpuPercent / 100;
                    list.Add(vm);
                }
                break;
            case "startup":
                foreach (var s in _startup.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Command.Contains(q, StringComparison.OrdinalIgnoreCase)))
                {
                    var vm = Vm("s/" + s.Scope + "/" + s.Name);
                    vm.Tag = s;
                    vm.Name = s.Name;
                    vm.Note = s.Command;
                    vm.C1 = s.Publisher ?? "";
                    vm.C2 = T(s.Enabled ? "Task.Enabled" : "Task.Disabled");
                    vm.C3 = T("Task.Scope." + s.Scope);
                    list.Add(vm);
                }
                break;
            case "services":
                foreach (var s in _svcs.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Display.Contains(q, StringComparison.OrdinalIgnoreCase)))
                {
                    var vm = Vm("v/" + s.Name);
                    vm.Tag = s;
                    vm.Name = s.Name;
                    vm.Note = s.Display;
                    vm.C1 = s.Pid > 0 ? s.Pid.ToString() : "";
                    vm.C2 = T("Task.Svc." + s.State);
                    vm.C3 = T("Task.Start." + s.Start);
                    vm.C4 = s.Group ?? "";
                    list.Add(vm);
                }
                break;
            case "users":
                foreach (var u in TaskMath.Users(_rows, _sessions))
                {
                    var vm = Vm("u/" + u.SessionId);
                    vm.Name = u.User;
                    vm.Note = T("Task.Session." + u.State);
                    vm.C1 = u.SessionId.ToString();
                    vm.C2 = u.Processes.ToString();
                    vm.C3 = Units.Number(u.CpuPercent, 0, lang) + " %";
                    vm.C4 = Units.Bytes(u.Memory, lang);
                    vm.C5 = Units.Rate(u.DiskBps, lang);
                    vm.H3 = u.CpuPercent / 100;
                    list.Add(vm);
                }
                break;
            default:
                foreach (var h in TaskMath.History(_cur?.Items ?? Array.Empty<ProcSample>()).Where(h => q.Length == 0 || h.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
                {
                    var vm = Vm("a/" + h.Name.ToLowerInvariant());
                    vm.Name = h.Name;
                    vm.C1 = h.Processes.ToString();
                    vm.C2 = CpuTime(h.CpuSeconds);
                    vm.C3 = Units.Bytes(h.ReadBytes, lang);
                    vm.C4 = Units.Bytes(h.WriteBytes, lang);
                    vm.C5 = h.FirstStartUtc > DateTime.MinValue ? h.FirstStartUtc.ToLocalTime().ToString("dd.MM HH:mm") : "";
                    list.Add(vm);
                }
                break;
        }
        Sync(list);
        if (Selected is not null && !list.Contains(Selected)) Selected = null;
    }

    private ProcExtra SafeExtra(ProcSample s)
    {
        try { return _services.Tasks.Extra(s); }
        catch { return ProcExtra.None; }
    }

    public static string CpuTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 1e9));
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private void FillGroup(TaskRowVm vm, ProcAppGroup g, Lang lang)
    {
        vm.Name = g.Members.Count > 1 ? $"{g.Name} ({g.Members.Count})" : g.Name;
        vm.C1 = Units.Number(g.CpuPercent, 1, lang) + " %";
        vm.C2 = Units.Bytes(g.Memory, lang);
        vm.C3 = Units.Rate(g.DiskBps, lang);
        vm.C4 = Units.Number(g.GpuPercent, 0, lang) + " %";
        vm.C5 = g.GpuEngine ?? "";
        vm.C6 = T("Task.Power." + g.Power);
        vm.H1 = g.CpuPercent / 100;
        vm.H2 = Math.Clamp(g.Memory / 4e9, 0, 1);
        vm.H3 = Math.Clamp(g.DiskBps / 100e6, 0, 1);
        vm.H4 = g.GpuPercent / 100;
    }

    private TaskRowVm Vm(string key)
    {
        if (!_vms.TryGetValue(key, out var vm)) _vms[key] = vm = new TaskRowVm(key);
        return vm;
    }

    private void Sync(List<TaskRowVm> list)
    {
        var same = Rows.Count == list.Count;
        for (var i = 0; same && i < list.Count; i++) same = ReferenceEquals(Rows[i], list[i]);
        if (!same)
        {
            Rows.Clear();
            foreach (var r in list) Rows.Add(r);
        }
        // строки ушедших процессов не копятся
        var alive = list.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        if (_vms.Count > list.Count * 2 + 64)
            foreach (var k in _vms.Keys.Where(k => !alive.Contains(k)).ToList()) _vms.Remove(k);
    }

    /// <summary>Раскрыть или свернуть группу приложения.</summary>
    [RelayCommand]
    public void Toggle(TaskRowVm row)
    {
        if (!row.CanExpand) return;
        if (!_expanded.Remove(row.Key)) _expanded.Add(row.Key);
        Build();
    }

    [RelayCommand]
    public void Pick(TaskRowVm? row) => Selected = row is { IsHeader: false } ? row : null;

    // ---- Действия ----

    private ProcSample? SelectedSample => Selected is { Pid: > 0 } s && _rows.FirstOrDefault(r => r.Pid == s.Pid) is { } r ? r.S : null;

    /// <summary>PID выбранного; у группы из нескольких процессов - все её процессы (снять задачу снимает приложение).</summary>
    private List<ProcSample> SelectedSamples() => Selected?.Tag switch
    {
        ProcAppGroup g => g.Members.Select(m => m.S).ToList(),
        ProcRow r => new List<ProcSample> { r.S },
        _ => new List<ProcSample>(),
    };

    private bool Act(string verb, string arg, Action action, string done)
    {
        try
        {
            action();
            Status = done;
            PendingAdmin = null;
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception { NativeErrorCode: 5 })
        {
            Status = T("Task.Denied");
            PendingAdmin = verb.Length > 0 ? (verb, arg) : null;
        }
        catch (OperationCanceledException) { Status = T("Task.Cancelled"); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Status = Strings.F("Task.Failed", Loc.Instance.Lang, e.Message);
        }
        return false;
    }

    /// <summary>Снять задачу: выбранный процесс (или все процессы приложения). Системный - только после предупреждения.</summary>
    [RelayCommand]
    private void EndTask() => _ = TryEndTask();

    public int TryEndTask()
    {
        var items = SelectedSamples();
        if (items.Count == 0 || _services.ProcControl is not { } ctl) return 0;
        var lang = Loc.Instance.Lang;
        if (items.Any(ProcessMath.IsCritical) && !Confirm(Strings.F("Task.CriticalAsk", lang, items[0].Name))) return 0;
        var n = 0;
        foreach (var s in items)
            if (Act("kill", s.Pid.ToString(), () => ctl.Kill(s.Pid), Strings.F("Task.Ended", lang, s.Name))) n++;
            else break;
        Refresh();
        return n;
    }

    /// <summary>Завершить дерево: процесс и все потомки (сначала дети), по подтверждению со счётом.</summary>
    [RelayCommand]
    private void EndTree() => _ = TryEndTree();

    public int TryEndTree()
    {
        if (SelectedSample is not { } s || _cur is null || _services.ProcControl is not { } ctl) return 0;
        var lang = Loc.Instance.Lang;
        var tree = ProcessMath.Tree(_cur.Items, s.Pid);
        var critical = tree.Select(p => _cur.Items.FirstOrDefault(i => i.Pid == p)).Any(i => i is not null && ProcessMath.IsCritical(i));
        if (!Confirm(Strings.F(critical ? "Task.TreeCriticalAsk" : "Task.TreeAsk", lang, s.Name, tree.Count))) return 0;
        var n = 0;
        foreach (var pid in tree)
            if (Act("kill", pid.ToString(), () => ctl.Kill(pid), Strings.F("Task.TreeEnded", lang, s.Name, tree.Count))) n++;
            else break;
        Refresh();
        return n;
    }

    [RelayCommand]
    private void SetPriority(ProcPriority p) => _ = TrySetPriority(p);

    public bool TrySetPriority(ProcPriority p)
    {
        PriorityOpen = false;
        if (SelectedSample is not { } s || _services.ProcControl is not { } ctl) return false;
        var lang = Loc.Instance.Lang;
        if (p == ProcPriority.Realtime && !Confirm(Strings.F("Task.RealtimeAsk", lang, s.Name))) return false;
        return Act("priority", $"{s.Pid} {p}", () => ctl.SetPriority(s.Pid, p), Strings.F("Task.PrioritySet", lang, s.Name, T("Task.Prio." + p)));
    }

    /// <summary>Сходство: открыть список ЦП с текущими галочками выбранного процесса.</summary>
    [RelayCommand]
    public void OpenAffinity()
    {
        if (SelectedSample is not { } s || _services.ProcControl is not { } ctl) return;
        var count = Math.Min(64, _cur?.LogicalCpus ?? Environment.ProcessorCount);
        ulong mask;
        try { mask = ctl.GetAffinity(s.Pid); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { mask = ulong.MaxValue; }
        Cpus.Clear();
        for (var i = 0; i < count; i++) Cpus.Add(new ChoiceOption(i.ToString(), Strings.F("Task.CpuN", Loc.Instance.Lang, i)) { IsChecked = (mask >> i & 1) != 0 });
        AffinityOpen = true;
    }

    [RelayCommand]
    private void ApplyAffinity() => _ = TryApplyAffinity();

    public bool TryApplyAffinity()
    {
        AffinityOpen = false;
        if (SelectedSample is not { } s || _services.ProcControl is not { } ctl) return false;
        var mask = TaskMath.AffinityMask(Cpus.Where(c => c.IsChecked).Select(c => int.Parse(c.Key)), Cpus.Count);
        if (mask == 0) { Status = T("Task.AffinityNone"); return false; }
        return Act("affinity", $"{s.Pid} {mask}", () => ctl.SetAffinity(s.Pid, mask), Strings.F("Task.AffinitySet", Loc.Instance.Lang, s.Name, TaskMath.AffinityCpus(mask, Cpus.Count).Count));
    }

    [RelayCommand]
    private void Efficiency() => _ = TryEfficiency();

    public bool TryEfficiency()
    {
        if (SelectedSample is not { } s || _services.TaskActions is not { } a) return false;
        return Act("efficiency", $"{s.Pid} 1", () => a.SetEfficiency(s.Pid, true), Strings.F("Task.EfficiencySet", Loc.Instance.Lang, s.Name));
    }

    [RelayCommand]
    public void OpenLocation()
    {
        if (SelectedSample?.Path is { } p && _services.TaskActions is { } a) Act("", "", () => a.OpenLocation(p), "");
        else Status = T("Task.NoPath");
    }

    [RelayCommand]
    public void Properties()
    {
        if (SelectedSample?.Path is { } p && _services.TaskActions is { } a) Act("", "", () => a.Properties(p), "");
        else Status = T("Task.NoPath");
    }

    [RelayCommand]
    public void SearchOnline()
    {
        if (SelectedSample is { } s && _services.TaskActions is { } a) Act("", "", () => a.SearchOnline(s.Name), "");
    }

    [RelayCommand]
    private void Dump() => _ = TryDump();

    public string? TryDump()
    {
        if (SelectedSample is not { } s || _services.TaskActions is not { } a) return null;
        string? file = null;
        Act("dump", $"{s.Pid} {DumpFolder}", () => file = a.Dump(s.Pid, DumpFolder), "");
        if (file is not null) Status = Strings.F("Task.Dumped", Loc.Instance.Lang, file);
        return file;
    }

    [RelayCommand]
    private void RestartExplorer() => _ = TryRestartExplorer();

    public bool TryRestartExplorer()
    {
        if (_services.TaskActions is not { } a || !Confirm(T("Task.ExplorerAsk"))) return false;
        return Act("", "", a.RestartExplorer, T("Task.ExplorerDone"));
    }

    [RelayCommand]
    private void RunTask() => _ = TryRunTask();

    public bool TryRunTask()
    {
        var cmd = RunText?.Trim() ?? "";
        if (cmd.Length == 0 || _services.TaskActions is not { } a) return false;
        var ok = Act("", "", () => a.Run(cmd, RunAdmin), Strings.F("Task.Started", Loc.Instance.Lang, cmd));
        if (ok) { RunOpen = false; RunText = ""; }
        return ok;
    }

    [RelayCommand]
    private void ToggleStartup() => _ = TryToggleStartup();

    public bool TryToggleStartup()
    {
        if (Selected?.Tag is not StartupItem s || _services.TaskActions is not { } a) return false;
        var on = !s.Enabled;
        var arg = $"{s.Scope}|{s.Name}|{s.Command}|{(on ? 1 : 0)}";
        var ok = Act("startup", arg, () => a.SetStartup(s, on), Strings.F(on ? "Task.StartupOn" : "Task.StartupOff", Loc.Instance.Lang, s.Name));
        if (ok) { LoadStartup(); Build(); }
        return ok;
    }

    [RelayCommand]
    private void StartService() => _ = TryStartService();

    public bool TryStartService() => Svc(true);

    [RelayCommand]
    private void StopService() => _ = TryStopService();

    public bool TryStopService() => Svc(false);

    private bool Svc(bool start)
    {
        if (Selected?.Tag is not ServiceItem s || _services.TaskActions is not { } a) return false;
        if (!start && !Confirm(Strings.F("Task.StopAsk", Loc.Instance.Lang, s.Display))) return false;
        var ok = Act("", "", () => { if (start) a.StartService(s.Name); else a.StopService(s.Name); }, Strings.F(start ? "Task.SvcStarted" : "Task.SvcStopped", Loc.Instance.Lang, s.Display));
        LoadServices();
        Build();
        return ok;
    }

    [RelayCommand]
    private void Performance() => ShowPerformance?.Invoke();

    [RelayCommand]
    private void ToggleRun() => RunOpen = !RunOpen;

    [RelayCommand]
    private void TogglePriority() => PriorityOpen = !PriorityOpen;

    [RelayCommand]
    private void ReloadLists()
    {
        if (Tab == "startup") LoadStartup();
        if (Tab == "services") LoadServices();
        if (Tab == "users") _sessions = Safe(_services.Tasks.Sessions) ?? Array.Empty<UserSession>();
        Refresh();
    }

    /// <summary>«Повторить от администратора»: то же действие процессом PcInfo через UAC; отказ в UAC - ничего не меняется.</summary>
    [RelayCommand]
    private void RetryAsAdmin() => _ = TryRetryAsAdmin();

    public bool TryRetryAsAdmin()
    {
        if (PendingAdmin is not { } p || _services.TaskActions is not { } a) return false;
        PendingAdmin = null;
        var ok = a.Elevate(p.Verb, p.Arg);
        Status = T(ok ? "Task.AdminDone" : "Task.Cancelled");
        if (Tab == "startup") LoadStartup();
        Refresh();
        return ok;
    }

    private void OnLang()
    {
        var lang = Loc.Instance.Lang;
        foreach (var t in Tabs) t.Text = Strings.T("Task.Tab." + t.Key, lang);
        foreach (var s in Speeds) s.Text = Strings.T("Task.Speed." + s.Key, lang);
        OnPropertyChanged(nameof(Columns));
        UpdateColumns();
        Build();
    }

    public void Dispose()
    {
        Loc.Instance.Changed -= OnLang;
        _timer?.Stop();
        if (_timer is not null) _timer.Tick -= OnTick;
        _timer = null;
    }
}
