using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.ShellBags;

namespace PcInfo.App.ViewModels;

/// <summary>Строка истории папок: запись, отступ дерева, стрелка, подписи колонок.</summary>
public sealed partial class FolderRowVm : ObservableObject
{
    public FolderRowVm(BagEntry e) => Entry = e;
    public BagEntry Entry { get; }
    public int Depth { get; set; }
    public double Indent => Depth * 18;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string _type = "";
    [ObservableProperty] private string _when = "";
    [ObservableProperty] private string _mru = "";
    [ObservableProperty] private string _presence = "";
    [ObservableProperty] private bool _canExpand;
    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isGone;
}

/// <summary>Столбик временной шкалы: день, сколько открытий, высота 0..1.</summary>
public sealed record TimelineBar(DateTime Day, int Count, double Height, string Hint);

/// <summary>
/// Этап 13 (Алексей 11.11): «История папок» - что Windows помнит об открытых в Проводнике папках (ShellBags): живой реестр
/// текущего пользователя и офлайн-кусты, дерево как в Проводнике и таблица по времени, фильтры по пути, виду и сроку,
/// подробности с сырыми байтами, временная шкала, выгрузка CSV/HTML/JSON, очистка выбранного с копией .reg.
/// </summary>
public sealed partial class FoldersViewModel : ObservableObject
{
    public static readonly string[] Kinds = { "all", "folders", "drives", "network", "archives", "devices", "missing" };
    public static readonly string[] Periods = { "all", "day", "week", "month" };
    private readonly AppServices _services;
    private readonly List<BagRoot> _offline = new();
    private List<BagEntry> _all = new();
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FolderRowVm> _vms = new(StringComparer.OrdinalIgnoreCase);

    public FoldersViewModel(AppServices services)
    {
        _services = services;
        var lang = Loc.Instance.Lang;
        foreach (var k in Kinds) KindOptions.Add(new ChoiceOption(k, Strings.T("Bag.Kind." + k, lang)) { IsChecked = k == "all" });
        foreach (var p in Periods) PeriodOptions.Add(new ChoiceOption(p, Strings.T("Bag.Period." + p, lang)) { IsChecked = p == "all" });
        ModeOptions.Add(new ChoiceOption("tree", Strings.T("Bag.Mode.tree", lang)) { IsChecked = true });
        ModeOptions.Add(new ChoiceOption("table", Strings.T("Bag.Mode.table", lang)));
        Loc.Instance.Changed += Relabel;
    }

    public ObservableCollection<ChoiceOption> KindOptions { get; } = new();
    public ObservableCollection<ChoiceOption> PeriodOptions { get; } = new();
    public ObservableCollection<ChoiceOption> ModeOptions { get; } = new();
    public ObservableCollection<FolderRowVm> Rows { get; } = new();
    public ObservableCollection<TimelineBar> Timeline { get; } = new();
    public IReadOnlyList<BagEntry> All => _all;

    [ObservableProperty] private string _kind = "all";
    [ObservableProperty] private string _period = "all";
    [ObservableProperty] private string _mode = "tree";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private FolderRowVm? _selected;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private string _hex = "";
    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private bool _busy;

    /// <summary>Узкое окно: вид и место прячутся (остаются имя, время, MRU), шкала - тоже.</summary>
    [ObservableProperty] private bool _compact;
    public System.Windows.GridLength WType => new(HideType ? 0 : 130);

    /// <summary>Колонка «Вид» прячется в узком окне и когда справа открыты подробности (вид есть и там).</summary>
    public bool HideType => Compact || HasSelection;
    public System.Windows.GridLength WPresence => new(Compact ? 0 : 130);
    partial void OnCompactChanged(bool value)
    {
        OnPropertyChanged(nameof(WType));
        OnPropertyChanged(nameof(HideType));
        OnPropertyChanged(nameof(WPresence));
        OnPropertyChanged(nameof(ShowFilters));
    }

    /// <summary>Узкое окно: вид, срок и режим - под кнопкой «Фильтры», чтобы строки было видно.</summary>
    [ObservableProperty] private bool _filtersOpen;
    public bool ShowFilters => !Compact || FiltersOpen;
    partial void OnFiltersOpenChanged(bool value) => OnPropertyChanged(nameof(ShowFilters));

    /// <summary>Подтверждение очистки (окно: MessageBox; законы - свой ответ).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>«Сейчас» для сроков и шкалы (в законах - постоянное).</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;

    public bool HasSelection => Selected is not null;
    public bool CanClean => Selected is { Entry.Source: "NTUSER" or "UsrClass" } && _services.BagCleaner is not null;
    partial void OnSelectedChanged(FolderRowVm? oldValue, FolderRowVm? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanClean));
        OnPropertyChanged(nameof(HideType));
        OnPropertyChanged(nameof(WType));
        ShowDetails();
    }

    /// <summary>Прочитать живой реестр и офлайн-кусты, проверить, где папки сейчас. Законы зовут напрямую (без фона).</summary>
    public void Load()
    {
        var lang = Loc.Instance.Lang;
        var roots = new List<BagRoot>();
        try { roots.AddRange(_services.ShellBags?.Live() ?? Array.Empty<BagRoot>()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Status = e.Message; }
        roots.AddRange(_offline);
        var list = new List<BagEntry>();
        foreach (var r in roots) list.AddRange(BagTree.Walk(r.Node, r.Source, r.KeyPath, lang));
        _all = list.Select(e => e with { Presence = BagTree.Presence(e, SafeExists, SafeRemovable) }).ToList();
        Loaded = true;
        Status = Strings.F("Bag.Loaded", lang, _all.Count, roots.Count, _all.Count(e => e.Presence == FolderPresence.Missing), _all.Count(e => e.Item.Damaged));
        Build();
    }

    private bool SafeExists(string p)
    {
        try { return _services.FolderExists(p); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private bool SafeRemovable(string root)
    {
        try { return _services.IsRemovableRoot(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var src = _services.ShellBags;
            var offline = _offline.ToList();
            var lang = Loc.Instance.Lang;
            var res = await Task.Run(() =>
            {
                var roots = new List<BagRoot>();
                try { roots.AddRange(src?.Live() ?? Array.Empty<BagRoot>()); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                roots.AddRange(offline);
                var list = roots.SelectMany(r => BagTree.Walk(r.Node, r.Source, r.KeyPath, lang)).ToList();
                return (Roots: roots.Count, List: list.Select(e => e with { Presence = BagTree.Presence(e, SafeExists, SafeRemovable) }).ToList());
            });
            _all = res.List;
            Loaded = true;
            Status = Strings.F("Bag.Loaded", lang, _all.Count, res.Roots, _all.Count(e => e.Presence == FolderPresence.Missing), _all.Count(e => e.Item.Damaged));
            Build();
        }
        finally { Busy = false; }
    }

    /// <summary>Куст из файла (NTUSER.DAT, UsrClass.dat или копия). Не куст - понятная строка, ничего не падает.</summary>
    public bool AddHive(byte[] data, string fileName)
    {
        var problems = new List<string>();
        var roots = OfflineHives.Roots(data, fileName, problems);
        if (roots.Count == 0)
        {
            Status = Strings.F("Bag.NoHive", Loc.Instance.Lang, fileName) + (problems.Count > 0 ? " (" + problems[0] + ")" : "");
            return false;
        }
        _offline.AddRange(roots);
        Load();
        if (problems.Count > 0) Status += " " + Strings.F("Bag.HiveProblems", Loc.Instance.Lang, problems.Count);
        return true;
    }

    [RelayCommand]
    private void SelectKind(ChoiceOption o) { foreach (var k in KindOptions) k.IsChecked = k == o; Kind = o.Key; }

    [RelayCommand]
    private void SelectPeriod(ChoiceOption o) { foreach (var k in PeriodOptions) k.IsChecked = k == o; Period = o.Key; }

    [RelayCommand]
    private void SelectMode(ChoiceOption o) { foreach (var k in ModeOptions) k.IsChecked = k == o; Mode = o.Key; }

    partial void OnKindChanged(string value) => Build();
    partial void OnPeriodChanged(string value) => Build();
    partial void OnModeChanged(string value) => Build();
    partial void OnQueryChanged(string value) => Build();

    /// <summary>Подходит ли запись под фильтры вида, срока и поиска.</summary>
    public bool Matches(BagEntry e)
    {
        var ok = Kind switch
        {
            "folders" => e.Item.Kind is ShellItemKind.Folder or ShellItemKind.Delegate,
            "drives" => e.Item.Kind == ShellItemKind.Drive || e.Presence == FolderPresence.Removable,
            "network" => e.Presence == FolderPresence.Network || e.Item.Kind is ShellItemKind.Network or ShellItemKind.Uri,
            "archives" => e.Item.Kind == ShellItemKind.Archive || e.Path.Contains(".zip\\", StringComparison.OrdinalIgnoreCase),
            "devices" => e.Item.Kind is ShellItemKind.Device or ShellItemKind.ControlPanel or ShellItemKind.Root,
            "missing" => e.Presence == FolderPresence.Missing,
            _ => true,
        };
        if (!ok) return false;
        if (Period != "all")
        {
            var days = Period switch { "day" => 1, "week" => 7, _ => 30 };
            if (OfflineHives.When(e) is not { } w || w.ToLocalTime() < Now().AddDays(-days)) return false;
        }
        var q = Query?.Trim() ?? "";
        return q.Length == 0 || e.Path.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Строки: дерево (свёрнутые ветви прячут детей; при фильтре - найденные с родителями) или таблица по времени.</summary>
    public void Build()
    {
        var lang = Loc.Instance.Lang;
        var list = new List<FolderRowVm>();
        if (Mode == "table")
        {
            foreach (var e in _all.Where(Matches).OrderByDescending(OfflineHives.When).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
                list.Add(Fill(Vm(e), e, 0, lang, flat: true));
        }
        else
        {
            var filtered = Kind != "all" || Period != "all" || (Query?.Trim().Length ?? 0) > 0;
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (filtered)
                foreach (var e in _all.Where(Matches))
                    for (var k = e.KeyPath; k.Length > 0; k = k.Contains('\\') ? k[..k.LastIndexOf('\\')] : "") keep.Add(k); // с родителями
            var hiddenUnder = (string?)null;
            var hasKids = _all.Select(e => e.ParentKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _all)
            {
                if (hiddenUnder is not null && e.KeyPath.StartsWith(hiddenUnder + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                hiddenUnder = null;
                if (filtered && !keep.Contains(e.KeyPath)) continue;
                var vm = Fill(Vm(e), e, e.Depth, lang, flat: false);
                vm.CanExpand = hasKids.Contains(e.KeyPath);
                vm.IsExpanded = !_collapsed.Contains(e.KeyPath);
                list.Add(vm);
                if (vm.CanExpand && !vm.IsExpanded) hiddenUnder = e.KeyPath;
            }
        }
        Rows.Clear();
        foreach (var r in list) Rows.Add(r);
        if (Selected is not null && !list.Contains(Selected)) Selected = null;
        var bars = OfflineHives.Timeline(_all.Where(Matches), Now(), 30);
        var max = Math.Max(1, bars.Max(b => b.Count));
        Timeline.Clear();
        foreach (var (day, count) in bars) Timeline.Add(new TimelineBar(day, count, (double)count / max, Strings.F("Bag.TimelineHint", lang, day.ToString("dd.MM.yyyy"), count)));
    }

    private FolderRowVm Vm(BagEntry e)
    {
        var key = e.Source + "|" + e.KeyPath;
        if (!_vms.TryGetValue(key, out var vm) || !ReferenceEquals(vm.Entry, e)) _vms[key] = vm = new FolderRowVm(e);
        return vm;
    }

    private static FolderRowVm Fill(FolderRowVm vm, BagEntry e, int depth, Lang lang, bool flat)
    {
        vm.Depth = depth;
        vm.Name = flat ? e.Path : e.Item.Name;
        // короткое имя 8.3 - только если оно правда другое («PHOTOS~1»), а не то же имя заглавными
        vm.Note = e.Item.Damaged ? Strings.T("Bag.Damaged", lang) : flat || e.Item.ShortName?.Contains('~') != true ? null : e.Item.ShortName;
        vm.Type = Strings.T("Bag.Type." + e.Item.Kind, lang);
        vm.When = OfflineHives.When(e) is { } w ? w.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";
        vm.Mru = e.MruPosition >= 0 ? (e.MruPosition + 1).ToString() : "";
        vm.Presence = Strings.T("Bag.Presence." + e.Presence, lang);
        vm.IsGone = e.Presence == FolderPresence.Missing;
        return vm;
    }

    [RelayCommand]
    public void Toggle(FolderRowVm row)
    {
        if (!row.CanExpand) return;
        if (!_collapsed.Remove(row.Entry.KeyPath)) _collapsed.Add(row.Entry.KeyPath);
        Build();
    }

    [RelayCommand]
    public void Pick(FolderRowVm? row) => Selected = row;

    private void ShowDetails()
    {
        var lang = Loc.Instance.Lang;
        if (Selected?.Entry is not { } e) { Details = ""; Hex = ""; return; }
        string T(DateTime? d) => d is { } u ? u.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") + "  (UTC " + u.ToString("dd.MM.yyyy HH:mm:ss") + ")" : Strings.T("Ov.NoData", lang);
        var lines = new List<string>
        {
            Strings.T("Bag.D.Path", lang) + ": " + e.Path,
            Strings.T("Bag.D.Type", lang) + ": " + Strings.T("Bag.Type." + e.Item.Kind, lang) + (e.Item.Damaged ? " - " + Strings.T("Bag.Damaged", lang) : ""),
        };
        if (e.Item.ShortName is { } sn) lines.Add(Strings.T("Bag.D.Short", lang) + ": " + sn);
        lines.Add(Strings.T("Bag.D.LastOpen", lang) + ": " + T(e.LastOpenUtc));
        lines.Add(Strings.T("Bag.D.KeyWrite", lang) + ": " + T(e.KeyLastWriteUtc));
        lines.Add(Strings.T("Bag.D.Created", lang) + ": " + T(e.Item.CreatedUtc));
        lines.Add(Strings.T("Bag.D.Modified", lang) + ": " + T(e.Item.ModifiedUtc));
        lines.Add(Strings.T("Bag.D.Accessed", lang) + ": " + T(e.Item.AccessedUtc));
        if (e.Item.MftEntry is { } m) lines.Add($"MFT: {m}, {Strings.T("Bag.D.Seq", lang)} {e.Item.MftSequence}");
        if (e.Item.Guid is { } g) lines.Add("GUID: {" + g.ToString().ToUpperInvariant() + "}");
        lines.Add(Strings.T("Bag.D.Mru", lang) + ": " + (e.MruPosition >= 0 ? (e.MruPosition + 1).ToString() : "-"));
        lines.Add(Strings.T("Bag.D.Presence", lang) + ": " + Strings.T("Bag.Presence." + e.Presence, lang));
        lines.Add(Strings.T("Bag.D.Key", lang) + ": " + e.KeyPath);
        Details = string.Join("\n", lines);
        Hex = ShellItems.HexDump(e.Raw);
    }

    /// <summary>
    /// Очистить выбранную запись живого реестра: подтверждение со счётом (с вложенными), копия ключа в .reg, удаление. Вернуть
    /// путь копии (null - отказ или нельзя). Офлайн-кусты не меняются никогда.
    /// </summary>
    public string? Clean()
    {
        if (Selected?.Entry is not { } e || !CanClean || _services.BagCleaner is not { } cleaner) return null;
        var lang = Loc.Instance.Lang;
        var count = _all.Count(x => x.Source == e.Source && (x.KeyPath == e.KeyPath || x.KeyPath.StartsWith(e.KeyPath + "\\", StringComparison.OrdinalIgnoreCase)));
        if (!Confirm(Strings.F("Bag.CleanAsk", lang, e.Path, count))) return null;
        var file = Path.Combine(_services.BagBackupDir, $"shellbags-{Now():yyyyMMdd-HHmmss}.reg");
        try
        {
            cleaner.Backup(e.ParentKey, file);
            cleaner.Remove(e.ParentKey, e.ValueName);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Status = Strings.F("Bag.CleanFailed", lang, x.Message);
            return null;
        }
        Load();
        Status = Strings.F("Bag.Cleaned", lang, count, file);
        return file;
    }

    [RelayCommand]
    private void CleanSelected() => _ = Clean();

    public string ExportCsv() => BagExport.Csv(_all.Where(Matches));
    public string ExportJson() => BagExport.Json(_all.Where(Matches));
    public string ExportHtml() => BagExport.Html(_all.Where(Matches), Loc.Instance.Lang);

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        foreach (var k in KindOptions) k.Text = Strings.T("Bag.Kind." + k.Key, lang);
        foreach (var k in PeriodOptions) k.Text = Strings.T("Bag.Period." + k.Key, lang);
        foreach (var k in ModeOptions) k.Text = Strings.T("Bag.Mode." + k.Key, lang);
        Build();
        ShowDetails();
    }

    public void Detach() => Loc.Instance.Changed -= Relabel;
}
