using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Search;

namespace PcInfo.App.ViewModels;

/// <summary>Строка результата: имя с выделенным совпадением, папка, размер, даты, атрибуты.</summary>
public sealed partial class SearchRowVm : ObservableObject
{
    public int Id { get; init; }
    public string Path { get; init; } = "";
    public string Before { get; init; } = "";
    public string Match { get; init; } = "";
    public string After { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Size { get; init; } = "";
    public string Modified { get; init; } = "";
    public string Created { get; init; } = "";
    public string Attr { get; init; } = "";
    public bool IsDir { get; init; }
    public string Glyph => IsDir ? "" : "";
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// Список найденного для таблицы: хранит только номера записей, строки делает по требованию (видимые - виртуализация),
/// миллион результатов не создаёт миллиона объектов. Смена результата - одно событие Reset.
/// </summary>
public sealed class ResultList : IList, INotifyCollectionChanged
{
    private int[] _ids = Array.Empty<int>();
    private readonly Dictionary<int, SearchRowVm> _cache = new();
    private readonly Func<int, SearchRowVm> _make;

    public ResultList(Func<int, SearchRowVm> make) => _make = make;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public IReadOnlyList<int> Ids => _ids;

    public void Set(int[] ids)
    {
        _ids = ids;
        _cache.Clear();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Сколько строк уже сделано (законы: виртуализация не делает лишнего).</summary>
    public int Made => _cache.Count;

    public object? this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_ids.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if (!_cache.TryGetValue(index, out var vm))
            {
                if (_cache.Count > 4096) _cache.Clear();
                _cache[index] = vm = _make(_ids[index]);
            }
            return vm;
        }
        set => throw new NotSupportedException();
    }

    public int Count => _ids.Length;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public int IndexOf(object? value)
    {
        if (value is not SearchRowVm r) return -1;
        foreach (var kv in _cache) if (ReferenceEquals(kv.Value, r)) return kv.Key;
        return -1;
    }
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) { for (var k = 0; k < Count; k++) array.SetValue(this[k], index + k); }
    public IEnumerator GetEnumerator() { for (var k = 0; k < Count; k++) yield return this[k]; }
}

/// <summary>Заголовок колонки результатов: текст, сортировка, стрелка у текущей.</summary>
public sealed partial class SearchHeaderVm : ObservableObject
{
    public SearchSort? Sort { get; init; }
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _arrow = "";
    [ObservableProperty] private string? _hint;
}

/// <summary>
/// Этап 14 (Алексей 11.11): «Поиск файлов» - имена всех файлов всех дисков находятся, пока печатаешь. Индекс: MFT (от
/// администратора, общий код со сканом «Места на диске») или обход папок, сохраняется на диск и обновляется наблюдателем
/// в реальном времени. Запросы - язык <see cref="QueryParser"/>, быстрые фильтры, история, закладки, сортировка по колонке
/// без пересортировки (порядки готовы в индексе), предпросмотр, открыть, папка, копировать путь, Корзина, выгрузка.
/// </summary>
public sealed partial class SearchViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly SynchronizationContext? _ui;
    private FileIndex? _index;
    private IndexWatcher? _watcher;
    private CancellationTokenSource? _searchCts, _buildCts;
    private SearchSettings _settings;
    private bool _dirty;
    private int _denied;
    private double _buildSeconds;

    public SearchViewModel(AppServices services)
    {
        _services = services;
        _ui = SynchronizationContext.Current;
        _settings = LoadSettings();
        Results = new ResultList(MakeRow);
        var lang = Loc.Instance.Lang;
        foreach (var f in Enum.GetValues<QuickFilter>())
            FilterOptions.Add(new ChoiceOption(f.ToString(), Strings.T("Find.Filter." + f, lang)) { IsChecked = f == QuickFilter.All });
        foreach (var s in new SearchSort?[] { SearchSort.Name, SearchSort.Path, SearchSort.Size, SearchSort.Modified, SearchSort.Created, null })
            Headers.Add(new SearchHeaderVm { Sort = s });
        RelabelHeaders();
        Bookmarks = new ObservableCollection<SearchBookmark>(_settings.Bookmarks);
        Loc.Instance.Changed += Relabel;
    }

    public AppServices Services => _services;
    public ResultList Results { get; }
    public ObservableCollection<ChoiceOption> FilterOptions { get; } = new();
    public ObservableCollection<SearchHeaderVm> Headers { get; } = new();
    public ObservableCollection<SearchBookmark> Bookmarks { get; }
    public IReadOnlyList<string> History => _settings.History;
    public SearchSettings Settings => _settings;
    public FileIndex? Index => _index;

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private QuickFilter _filter = QuickFilter.All;
    [ObservableProperty] private SearchSort _sort = SearchSort.Name;
    [ObservableProperty] private bool _descending;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _indexInfo = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private SearchRowVm? _selected;
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private string _preview = "";
    [ObservableProperty] private bool _optionsOpen;
    [ObservableProperty] private bool _historyOpen;
    [ObservableProperty] private bool _compact;
    [ObservableProperty] private double _lastMs;

    /// <summary>Запускать ли сборку и наблюдение сами (проверка запуска --smoke - нет).</summary>
    public bool AutoIndex { get; set; } = true;

    /// <summary>«Сейчас» для dm:today и подобного (в законах - постоянное).</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;

    /// <summary>Подтверждение (Корзина): окно - MessageBox, законы - свой ответ.</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>Узкое окно: папка, дата создания и атрибуты прячутся (папка - в подсказке имени и в подробностях).</summary>
    public System.Windows.GridLength WFolder => Compact ? new(0) : new(1, System.Windows.GridUnitType.Star);
    public System.Windows.GridLength WCreated => new(Compact ? 0 : 150);
    public System.Windows.GridLength WAttr => new(Compact ? 0 : 84);
    partial void OnCompactChanged(bool value)
    {
        OnPropertyChanged(nameof(WFolder));
        OnPropertyChanged(nameof(WCreated));
        OnPropertyChanged(nameof(WAttr));
    }

    /// <summary>Индекс есть, а запрос ничего не нашёл - подсказка вместо пустой таблицы.</summary>
    public bool NoResults => _index is not null && Results.Count == 0;

    public bool HasIndex => _index is not null;
    public bool HasSelection => Selected is not null;
    public bool IsEmptyIndex => _index is null && !Busy;
    public bool Watching => _watcher is { Watching: > 0 };
    public IReadOnlyList<string> Roots => _settings.Roots.Count > 0 ? _settings.Roots : SafeDrives();
    public string RootsText => string.Join(", ", Roots.Select(r => r.TrimEnd('\\')));
    public string EmptyText => Strings.F("Find.EmptyIndex", Loc.Instance.Lang, RootsText);

    public bool ShowHidden
    {
        get => _settings.Hidden;
        set { if (value == _settings.Hidden) return; SaveSettings(_settings with { Hidden = value }); OnPropertyChanged(); Run(); }
    }

    public bool ShowSystem
    {
        get => _settings.System;
        set { if (value == _settings.System) return; SaveSettings(_settings with { System = value }); OnPropertyChanged(); Run(); }
    }

    public bool HotkeyOn
    {
        get => _settings.Hotkey;
        set { if (value == _settings.Hotkey) return; SaveSettings(_settings with { Hotkey = value }); OnPropertyChanged(); HotkeyChanged?.Invoke(value); }
    }

    /// <summary>Горячая клавиша включена или выключена (окно перерегистрирует).</summary>
    public event Action<bool>? HotkeyChanged;

    /// <summary>Корни и исключения строками (по одной на строку) для поля в настройках; применяются при переиндексации.</summary>
    public string RootsEdit
    {
        get => string.Join("\r\n", _settings.Roots);
        set => SaveSettings(_settings with { Roots = Lines(value) });
    }

    public string ExcludeEdit
    {
        get => string.Join("\r\n", _settings.Exclude);
        set => SaveSettings(_settings with { Exclude = Lines(value) });
    }

    private static List<string> Lines(string v) =>
        v.Split('\n').Select(l => l.Trim()).Where(l => l.Length is >= 3 and < 1024 && l.IndexOfAny(Path.GetInvalidPathChars()) < 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private IReadOnlyList<string> SafeDrives()
    {
        try { return _services.Drives(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private string? SettingsFile => _services.SearchDir is { } d ? Path.Combine(d, "search.ini") : null;
    private string? IndexFile => _services.SearchDir is { } d ? Path.Combine(d, "index.bin") : null;

    private SearchSettings LoadSettings()
    {
        try { return SettingsFile is { } f && File.Exists(f) ? SearchSettings.Parse(File.ReadAllText(f)) : SearchSettings.Default; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SearchSettings.Default; }
    }

    private void SaveSettings(SearchSettings s)
    {
        _settings = s;
        if (SettingsFile is not { } f) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, s.Format());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = e.Message; }
    }

    /// <summary>Страницу открыли: подставить готовый индекс (демо), сохранённый с диска или предложить построить.</summary>
    public void Activate()
    {
        if (_index is not null || Busy) return;
        if (_services.SearchIndex?.Invoke() is { } demo) { SetIndex(demo, watch: false); return; }
        if (IndexFile is { } f && IndexStore.Load(f) is { } saved)
        {
            SetIndex(saved, watch: AutoIndex && _services.SearchWatch);
            if (AutoIndex && _settings.RescanHours > 0 && DateTime.UtcNow - saved.UpdatedUtc > TimeSpan.FromHours(_settings.RescanHours)) _ = BuildAsync();
            return;
        }
        Refresh();
    }

    private void SetIndex(FileIndex idx, bool watch)
    {
        _watcher?.Dispose();
        _watcher = null;
        _index = idx;
        if (watch)
        {
            var roots = Enumerable.Range(0, idx.Capacity).Where(i => idx.Parent(i) < 0 && !idx.IsDeleted(i)).Select(idx.Name).ToList();
            _watcher = new IndexWatcher(idx, roots, _services.SearchWalker, _settings.ExcludeFor(roots));
            _watcher.Applied += _ => { _dirty = true; Post(() => { Run(); RefreshInfo(); }); };
            _watcher.Overflow += () => Post(() => { if (AutoIndex && !Busy) _ = BuildAsync(); });
        }
        Refresh();
        Run();
    }

    private void Post(Action a)
    {
        if (_ui is null) a();
        else _ui.Post(_ => a(), null);
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasIndex));
        OnPropertyChanged(nameof(IsEmptyIndex));
        OnPropertyChanged(nameof(Watching));
        OnPropertyChanged(nameof(RootsText));
        OnPropertyChanged(nameof(EmptyText));
        RefreshInfo();
    }

    /// <summary>Статистика индекса: файлов, папок, размер файла индекса, когда обновлён.</summary>
    public void RefreshInfo()
    {
        var lang = Loc.Instance.Lang;
        if (_index is not { } idx) { IndexInfo = ""; return; }
        long? size = null;
        try { if (IndexFile is { } f && File.Exists(f)) size = new FileInfo(f).Length; }
        catch (IOException) { }
        IndexInfo = Strings.F("Find.Info", lang, Units.Grouped(idx.Count - idx.Folders, lang), Units.Grouped(idx.Folders, lang),
            size is { } s ? Units.Bytes(s, lang) : "-", idx.UpdatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
            Strings.T(Watching ? "Find.Live" : "Find.NotLive", lang))
            + (_denied > 0 ? " · " + Strings.F("Find.Denied", lang, _denied) : "")
            + (_buildSeconds > 0 ? " · " + Strings.F("Find.BuildTime", lang, Units.Number(_buildSeconds, 1, lang)) : "");
    }

    /// <summary>Построить индекс заново (в фоне). Старый индекс ищет, пока строится новый; готовый - сохраняется на диск.</summary>
    [RelayCommand]
    public async Task BuildAsync()
    {
        if (Busy) return;
        Busy = true;
        OnPropertyChanged(nameof(IsEmptyIndex));
        _buildCts = new CancellationTokenSource();
        var ct = _buildCts.Token;
        var lang = Loc.Instance.Lang;
        var roots = Roots.ToList();
        var exclude = _settings.ExcludeFor(roots);
        var walker = _services.SearchWalker;
        var fast = _services.FastScan;
        var progress = new Progress<IndexProgress>(p => ProgressText = Strings.F("Find.Indexing", lang, Units.Grouped(p.Entries, lang), p.Current));
        var sw = Stopwatch.StartNew();
        try
        {
            var (idx, denied) = await Task.Run(() => IndexBuilder.Build(roots, walker,
                fast is null ? null : root => fast(root, null, ct)?.Root, exclude, progress, ct), ct);
            _denied = denied;
            _buildSeconds = sw.Elapsed.TotalSeconds;
            if (IndexFile is { } f)
            {
                try { await Task.Run(() => IndexStore.Save(idx, f)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = e.Message; }
            }
            Busy = false;
            ProgressText = "";
            SetIndex(idx, watch: AutoIndex && _services.SearchWatch);
        }
        catch (OperationCanceledException) { ProgressText = Strings.T("Find.Cancelled", lang); }
        finally
        {
            Busy = false;
            OnPropertyChanged(nameof(IsEmptyIndex));
        }
    }

    [RelayCommand]
    public void CancelBuild() => _buildCts?.Cancel();

    /// <summary>Собрать индекс сразу (законы): то же, что кнопка, без фона.</summary>
    public void BuildNow()
    {
        var roots = Roots.ToList();
        var fast = _services.FastScan;
        var (idx, denied) = IndexBuilder.Build(roots, _services.SearchWalker, fast is null ? null : root => fast(root, null, default)?.Root,
            _settings.ExcludeFor(roots), null, default);
        _denied = denied;
        if (IndexFile is { } f) IndexStore.Save(idx, f);
        SetIndex(idx, watch: AutoIndex && _services.SearchWatch);
    }

    /// <summary>Разобранный запрос с быстрым фильтром и скрытыми/системными по настройке.</summary>
    public QNode Compose()
    {
        var parts = new List<QNode> { QueryParser.Parse(Query) };
        if (QueryParser.FilterNode(Filter) is { } f) parts.Add(f);
        if (!_settings.Hidden) parts.Add(new QNot(new QTerm("attrib", "H")));
        if (!_settings.System) parts.Add(new QNot(new QTerm("attrib", "S")));
        return parts.Count == 1 ? parts[0] : new QAnd(parts);
    }

    private QNode _lastQuery = new QAnd(Array.Empty<QNode>());

    /// <summary>Искать сейчас (на этом потоке). content: - отдельно, в фоне (<see cref="RunContentAsync"/>).</summary>
    public void Run()
    {
        _searchCts?.Cancel();
        if (_index is not { } idx) { Results.Set(Array.Empty<int>()); Status = ""; return; }
        var q = _lastQuery = Compose();
        var sw = Stopwatch.StartNew();
        var ids = SearchEngine.Run(idx, q, Sort, Descending, Now()).ToArray();
        LastMs = sw.Elapsed.TotalMilliseconds;
        Apply(ids);
        if (SearchEngine.HasContent(q)) _ = RunContentAsync(idx, q, ids);
    }

    private void Apply(int[] ids)
    {
        var keep = Selected?.Id;
        Results.Set(ids);
        OnPropertyChanged(nameof(NoResults));
        var lang = Loc.Instance.Lang;
        Status = Strings.F("Find.Found", lang, Units.Grouped(ids.Length, lang), Units.Number(LastMs, LastMs < 10 ? 1 : 0, lang));
        if (keep is { } k && Array.IndexOf(ids, k) is var at && at >= 0) Selected = (SearchRowVm)Results[at]!;
        else Selected = null;
    }

    /// <summary>По содержимому: среди найденного по имени, с ходом и отменой при новом вводе.</summary>
    public async Task RunContentAsync(FileIndex idx, QNode q, int[] candidates)
    {
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;
        var lang = Loc.Instance.Lang;
        var read = _services.ReadFile;
        var progress = new Progress<int>(n => Status = Strings.F("Find.Content", lang, Units.Grouped(n, lang), Units.Grouped(candidates.Length, lang)));
        try
        {
            var res = await Task.Run(() => SearchEngine.ContentFilter(idx, q, candidates, read, progress, ct), ct);
            if (!ct.IsCancellationRequested) Apply(res.ToArray());
        }
        catch (OperationCanceledException) { }
    }

    partial void OnQueryChanged(string value) => Run();
    partial void OnFilterChanged(QuickFilter value) => Run();
    partial void OnSortChanged(SearchSort value) { RelabelHeaders(); Run(); }
    private bool _quiet;
    partial void OnDescendingChanged(bool value) { if (_quiet) return; RelabelHeaders(); Run(); }
    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(IsEmptyIndex));

    [RelayCommand]
    public void SelectFilter(ChoiceOption o)
    {
        foreach (var f in FilterOptions) f.IsChecked = f == o;
        Filter = Enum.Parse<QuickFilter>(o.Key);
    }

    /// <summary>Щелчок по заголовку: та же колонка - обратный порядок, другая - по возрастанию (размер и даты - сначала крупные и свежие).</summary>
    [RelayCommand]
    public void SortColumn(SearchSort? s)
    {
        if (s is not { } col) return;
        if (col == Sort) { Descending = !Descending; return; }
        _quiet = true;
        Descending = col is SearchSort.Size or SearchSort.Modified or SearchSort.Created;
        _quiet = false;
        Sort = col;
    }

    private void RelabelHeaders()
    {
        var lang = Loc.Instance.Lang;
        string[] keys = { "Find.Col.Name", "Find.Col.Folder", "Find.Col.Size", "Find.Col.Modified", "Find.Col.Created", "Find.Col.Attr" };
        for (var k = 0; k < Headers.Count; k++)
        {
            var h = Headers[k];
            h.Text = Strings.T(keys[k], lang);
            h.Arrow = h.Sort == Sort ? (Descending ? "" : "") : "";
            h.Hint = Strings.T(h.Sort is null ? "Find.Col.Attr.Hint" : "Find.Col.Sort.Hint", lang);
        }
    }

    private SearchRowVm MakeRow(int i)
    {
        var idx = _index!;
        var lang = Loc.Instance.Lang;
        lock (idx.Gate)
        {
            var name = idx.Name(i);
            var (at, len) = SearchEngine.Highlight(name, _lastQuery);
            return new SearchRowVm
            {
                Id = i, Path = idx.Path(i), IsDir = idx.IsDir(i),
                Before = at < 0 ? name : name[..at], Match = at < 0 ? "" : name.Substring(at, len), After = at < 0 ? "" : name[(at + len)..],
                Folder = SearchExport.Folder(idx, i),
                Size = idx.IsDir(i) ? "" : Units.Bytes(idx.Size(i), lang),
                Modified = Stamp(idx.Modified(i)), Created = Stamp(idx.Created(i)),
                Attr = SearchExport.Attr(idx.Attributes(i)),
            };
        }
    }

    private static string Stamp(DateTime utc) => utc.Year < 1981 ? "" : utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    partial void OnSelectedChanged(SearchRowVm? oldValue, SearchRowVm? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        OnPropertyChanged(nameof(HasSelection));
        ShowDetails();
    }

    [RelayCommand]
    public void Pick(SearchRowVm? row) => Selected = row;

    private static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".ini", ".cfg", ".json", ".xml", ".csv", ".cs", ".py", ".js", ".ts", ".html", ".css", ".bat", ".ps1", ".yml", ".yaml", ".sln", ".csproj", ".reg",
    };

    /// <summary>Подробности и предпросмотр текста (первые 3000 знаков файлов до 2 МБ; картинки показывает окно).</summary>
    private void ShowDetails()
    {
        var lang = Loc.Instance.Lang;
        if (Selected is not { } r || _index is not { } idx) { Details = ""; Preview = ""; return; }
        string T(DateTime d) => d.Year < 1981 ? Strings.T("Ov.NoData", lang) : d.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
        long size;
        DateTime mod, cre, acc;
        FileAttributes attr;
        lock (idx.Gate) { size = idx.Size(r.Id); mod = idx.Modified(r.Id); cre = idx.Created(r.Id); acc = idx.Accessed(r.Id); attr = idx.Attributes(r.Id); }
        var lines = new List<string>
        {
            Strings.T("Find.D.Path", lang) + ": " + r.Path,
            Strings.T("Find.D.Kind", lang) + ": " + (r.IsDir ? Strings.T("Find.D.Folder", lang) : Strings.T("Find.D.File", lang) + ", " + Units.Bytes(size, lang) + " (" + Units.Grouped(size, lang) + " B)"),
            Strings.T("Find.Col.Modified", lang) + ": " + T(mod),
            Strings.T("Find.Col.Created", lang) + ": " + T(cre),
            Strings.T("Find.D.Accessed", lang) + ": " + T(acc),
            Strings.T("Find.Col.Attr", lang) + ": " + (SearchExport.Attr(attr) is { Length: > 0 } a ? a : "-"),
        };
        Details = string.Join("\n", lines);
        Preview = "";
        if (r.IsDir || size > 2L << 20 || !TextExt.Contains(Path.GetExtension(r.Path))) return;
        try
        {
            using var s = _services.ReadFile(r.Path);
            if (s is null) return;
            using var rd = new StreamReader(s, System.Text.Encoding.UTF8, true);
            var buf = new char[3000];
            var n = rd.ReadBlock(buf, 0, buf.Length);
            Preview = new string(buf, 0, n).Replace("\0", "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Preview = e.Message; }
    }

    /// <summary>Открыть выбранное (Enter, двойной щелчок).</summary>
    [RelayCommand]
    public void Open() { if (Selected is { } r) Do(() => _services.ShellOpen(r.Path)); }

    /// <summary>Открыть папку с выделенным файлом (Ctrl+Enter).</summary>
    [RelayCommand]
    public void OpenFolder() { if (Selected is { } r) Do(() => _services.ShellSelect(r.Path)); }

    private void Do(Func<bool> act)
    {
        try { if (!act()) Status = Strings.T("Find.OpenFailed", Loc.Instance.Lang); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { Status = e.Message; }
    }

    /// <summary>Пути выбранного (копирование, перетаскивание).</summary>
    public string? SelectedPath => Selected?.Path;

    /// <summary>В Корзину - только после «Да»; запись уходит из индекса сразу.</summary>
    public bool Recycle()
    {
        if (Selected is not { } r || _services.Recycler is not { } bin || _index is not { } idx) return false;
        var lang = Loc.Instance.Lang;
        if (!Confirm(Strings.F("Find.RecycleAsk", lang, r.Path))) return false;
        var n = bin.Recycle(new[] { r.Path });
        if (n <= 0) { Status = Strings.T("Find.RecycleFailed", lang); return false; }
        idx.Remove(r.Id);
        _dirty = true;
        Run();
        Status = Strings.F("Find.Recycled", lang, r.Path);
        return true;
    }

    [RelayCommand]
    private void RecycleSelected() => _ = Recycle();

    public string ExportCsv() => _index is { } i ? SearchExport.Csv(i, Results.Ids) : "";
    public string ExportTxt() => _index is { } i ? SearchExport.Txt(i, Results.Ids) : "";
    public string ExportEfu() => _index is { } i ? SearchExport.Efu(i, Results.Ids) : "";

    /// <summary>Запомнить запрос в истории (Enter в поле, открытие найденного).</summary>
    public void Remember()
    {
        var next = _settings.Remember(Query);
        if (!ReferenceEquals(next, _settings)) { SaveSettings(next); OnPropertyChanged(nameof(History)); }
    }

    [RelayCommand]
    public void ApplyHistory(string q)
    {
        HistoryOpen = false;
        Query = q;
    }

    [RelayCommand]
    public void ClearHistory()
    {
        SaveSettings(_settings with { History = Array.Empty<string>() });
        OnPropertyChanged(nameof(History));
        HistoryOpen = false;
    }

    /// <summary>Закладка на текущий запрос (имя - сам запрос; с быстрым фильтром - через «ext:»).</summary>
    [RelayCommand]
    public void AddBookmark()
    {
        var q = Query.Trim();
        if (QueryParser.FilterNode(Filter) is QTerm t) q = (q + " " + t.Func + ":" + t.Value).Trim();
        if (q.Length == 0) return;
        SaveSettings(_settings.AddBookmark(q.Length > 40 ? q[..40] + "…" : q, q));
        SyncBookmarks();
    }

    [RelayCommand]
    public void ApplyBookmark(SearchBookmark b)
    {
        SelectFilter(FilterOptions[0]);
        Query = b.Query;
    }

    [RelayCommand]
    public void RemoveBookmark(SearchBookmark b)
    {
        SaveSettings(_settings.RemoveBookmark(b.Name));
        SyncBookmarks();
    }

    private void SyncBookmarks()
    {
        Bookmarks.Clear();
        foreach (var b in _settings.Bookmarks) Bookmarks.Add(b);
    }

    [RelayCommand]
    public void ToggleOptions() => OptionsOpen = !OptionsOpen;

    [RelayCommand]
    public void ToggleHistory() => HistoryOpen = !HistoryOpen && History.Count > 0;

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        foreach (var f in FilterOptions) f.Text = Strings.T("Find.Filter." + f.Key, lang);
        RelabelHeaders();
        OnPropertyChanged(nameof(EmptyText));
        RefreshInfo();
        if (_index is not null) Run();
    }

    /// <summary>Сохранить индекс, если менялся (закрытие программы).</summary>
    public void SaveIfDirty()
    {
        if (!_dirty || _index is not { } idx || IndexFile is not { } f) return;
        try { IndexStore.Save(idx, f); _dirty = false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        Loc.Instance.Changed -= Relabel;
        _buildCts?.Cancel();
        _searchCts?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
        SaveIfDirty();
    }
}
