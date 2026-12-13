using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.DiskUsage;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Строка дерева папок плоским списком (виртуализация, папка со 100 000 файлов не вешает окно): отступ по глубине,
/// стрелка раскрытия, имя, размер, доля от родителя полоской. Дети - не больше 200 крупнейших и строка «ещё N».
/// </summary>
public sealed partial class DirRow : ObservableObject
{
    public const int MaxChildren = 200;

    public DirRow(DirNode node, int depth, Lang lang, string? moreText = null)
    {
        Node = node;
        Depth = depth;
        Name = moreText ?? (node.Denied ? node.Name + " - " + Strings.T("Disk.DeniedShort", lang) : node.Name);
        SizeText = moreText is null ? Units.Bytes(node.Size, lang) : "";
        Share = moreText is null ? node.Share : 0;
        ShareText = moreText is null ? Units.Number(node.Share * 100, 1, lang) + " %" : "";
        IsMore = moreText is not null;
        CanExpand = moreText is null && node.IsDir && node.Children.Count > 0;
    }

    public DirNode Node { get; }
    public int Depth { get; }
    public double Indent => Depth * 16;
    public string Name { get; }
    public string SizeText { get; }
    public double Share { get; }
    public string ShareText { get; }
    public bool IsMore { get; }
    public bool CanExpand { get; }
    public string Category => Node.IsDir ? "dir" : ExtStats.Category(Node.Ext);
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    public List<DirRow> MakeChildren(Lang lang)
    {
        var list = Node.Children.Take(MaxChildren).Select(c => new DirRow(c, Depth + 1, lang)).ToList();
        if (Node.Children.Count > MaxChildren)
        {
            var rest = Node.Children.Skip(MaxChildren).ToList();
            list.Add(new DirRow(Node, Depth + 1, lang, Strings.F("Disk.More", lang, rest.Count, Units.Bytes(rest.Sum(r => r.Size), lang))));
        }
        return list;
    }
}

/// <summary>Строка таблицы (расширение, крупный файл или папка, место мусора, группа дубликатов).</summary>
public sealed partial class DiskListRow : ObservableObject
{
    public string A { get; init; } = "";
    public string B { get; init; } = "";
    public string C { get; init; } = "";
    public string? Note { get; init; }
    public string Category { get; init; } = "other";
    public double Share { get; init; }
    public string? Path { get; init; }
    public JunkHit? Junk { get; init; }
    public bool CanCheck { get; init; }
    [ObservableProperty] private bool _isChecked;
}

/// <summary>
/// Этап 11: анализ диска как WinDirStat. Скан в фоне (параллельно, отмена между папками), дерево, карта-плитки,
/// расширения, крупнейшие файлы и папки, кеш и мусор (удаление только в Корзину по подтверждению), дубликаты, экспорт.
/// </summary>
public sealed partial class DiskViewModel : ObservableObject, IDisposable
{
    public const string GateName = "disk.scan";
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;
    private ScanResult? _result;

    public DiskViewModel(AppServices services)
    {
        _services = services;
        foreach (var d in SafeDrives()) Targets.Add(new ChoiceOption(d, d.TrimEnd('\\')));
        if (Targets.Count > 0) { Targets[0].IsChecked = true; Target = Targets[0].Key; }
        Status = Strings.T("Disk.Empty", Loc.Instance.Lang);
    }

    private IReadOnlyList<string> SafeDrives()
    {
        try { return _services.Drives(); }
        catch (IOException) { return Array.Empty<string>(); }
    }

    public ObservableCollection<ChoiceOption> Targets { get; } = new();
    public ObservableCollection<DirRow> Tree { get; } = new();
    public ObservableCollection<DiskListRow> Exts { get; } = new();
    public ObservableCollection<DiskListRow> LargestFiles { get; } = new();
    public ObservableCollection<DiskListRow> LargestDirs { get; } = new();
    public ObservableCollection<DiskListRow> JunkRows { get; } = new();
    public ObservableCollection<DiskListRow> DupRows { get; } = new();

    [ObservableProperty] private string _target = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string? _deniedText;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private DirNode? _mapRoot;
    [ObservableProperty] private DirNode? _selected;
    [ObservableProperty] private string? _hoverText;
    [ObservableProperty] private string? _junkStatus;
    [ObservableProperty] private string? _dupStatus;
    [ObservableProperty] private bool _junkBusy;
    [ObservableProperty] private bool _dupBusy;
    [ObservableProperty] private string? _recycleText;

    /// <summary>Подтверждение удаления (окно: MessageBox с итогом; законы - свой ответ).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    /// <summary>Сколько потоков обхода (в законах - 2).</summary>
    public int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    public ScanResult? Result => _result;

    public bool IsBusy => IsScanning || JunkBusy || DupBusy;

    partial void OnIsScanningChanged(bool value) => OnPropertyChanged(nameof(IsBusy));
    partial void OnJunkBusyChanged(bool value) => OnPropertyChanged(nameof(IsBusy));
    partial void OnDupBusyChanged(bool value) => OnPropertyChanged(nameof(IsBusy));

    [RelayCommand]
    private void SelectTarget(ChoiceOption o)
    {
        foreach (var t in Targets) t.IsChecked = t == o;
        Target = o.Key;
        LoadCached();
    }

    /// <summary>Своя папка (кнопка «Папка...»): добавляется в выбор и выбирается.</summary>
    public void UseFolder(string path)
    {
        var o = Targets.FirstOrDefault(t => string.Equals(t.Key, path, StringComparison.OrdinalIgnoreCase));
        // в выборе - имя папки (полный путь длинный и с именем пользователя), путь - в строке хода и подсказке
        var name = Path.GetFileName(path.TrimEnd('\\'));
        if (o is null) Targets.Add(o = new ChoiceOption(path, string.IsNullOrEmpty(name) ? path : name));
        SelectTarget(o);
    }

    /// <summary>Прошлый скан этой папки из кеша - сразу, с датой (повторное открытие быстрее).</summary>
    public bool LoadCached()
    {
        if (_services.DiskCacheDir is not { } dir || string.IsNullOrEmpty(Target)) return false;
        var file = Path.Combine(dir, ScanCache.FileName(Target));
        if (!File.Exists(file)) return false;
        try
        {
            using var fs = File.OpenRead(file);
            if (ScanCache.Load(fs) is not { } c) return false;
            Show(c.Result);
            Status = Strings.F("Disk.Cached", Loc.Instance.Lang, c.WhenUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"));
            return true;
        }
        catch (IOException) { return false; }
    }

    [RelayCommand]
    public async Task<bool> ScanAsync()
    {
        if (IsScanning || string.IsNullOrEmpty(Target)) return false;
        _cts = new CancellationTokenSource();
        IsScanning = true;
        var lang = Loc.Instance.Lang;
        var target = Target;
        var progress = new Progress<ScanProgress>(p => Status = Strings.F("Disk.Progress", lang, p.Files.ToString("#,0"), Units.Bytes(p.Bytes, lang), p.Current));
        try
        {
            var ct = _cts.Token;
            var threads = Threads;
            var fast = _services.FastScan;
            var usedFast = false;
            var r = await Task.Run(() =>
            {
                if (fast is not null)
                {
                    try
                    {
                        if (fast(target, progress, ct) is { } f) { usedFast = true; return f; }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
                    {
                        // MFT не прочиталась - обычный обход, без падения
                    }
                }
                return DiskScanner.Scan(target, _services.DiskWalker, progress, ct, threads);
            }, ct);
            Show(r);
            Status = Strings.F("Disk.Done", lang, target, Units.Bytes(r.Root.Size, lang), r.Root.Files.ToString("#,0"), Units.Number(r.Seconds, 1, lang))
                + (usedFast ? " " + Strings.T("Disk.Fast", lang) : "");
            SaveCache(r);
            return true;
        }
        catch (OperationCanceledException)
        {
            Status = Strings.T("Disk.Cancelled", lang);
            return false;
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    private void SaveCache(ScanResult r)
    {
        if (_services.DiskCacheDir is not { } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, ScanCache.FileName(r.Root.Path));
            var tmp = file + ".tmp";
            using (var fs = File.Create(tmp)) ScanCache.Save(r, DateTime.UtcNow, fs);
            File.Move(tmp, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* кеш - удобство, не обязанность */ }
    }

    private void Show(ScanResult r)
    {
        var lang = Loc.Instance.Lang;
        _result = r;
        Tree.Clear();
        var top = new DirRow(r.Root, 0, lang);
        Tree.Add(top);
        Toggle(top);
        MapRoot = r.Root;
        Selected = null;
        DeniedText = r.DeniedDirs > 0 ? Strings.F("Disk.Denied", lang, r.DeniedDirs) : null;
        Exts.Clear();
        foreach (var e in ExtStats.Of(r.Root).Take(40))
            Exts.Add(new DiskListRow
            {
                A = e.Ext.Length == 0 ? Strings.T("Disk.NoExt", lang) : "." + e.Ext, B = Units.Bytes(e.Bytes, lang), C = e.Files.ToString("#,0"),
                Note = Strings.T("Disk.Cat." + e.Category, lang), Category = e.Category, Share = e.Share,
            });
        LargestFiles.Clear();
        foreach (var n in DiskScanner.Largest(r.Root, 30, false))
            LargestFiles.Add(new DiskListRow { A = n.Name, Note = n.Parent?.Path, B = Units.Bytes(n.Size, lang), C = n.LastWriteUtc.ToLocalTime().ToString("dd.MM.yyyy"), Category = ExtStats.Category(n.Ext), Path = n.Path, Share = n.Share });
        LargestDirs.Clear();
        foreach (var n in DiskScanner.Largest(r.Root, 30, true))
            LargestDirs.Add(new DiskListRow { A = n.Name, Note = n.Parent?.Path, B = Units.Bytes(n.Size, lang), C = n.Files.ToString("#,0"), Path = n.Path, Share = n.Share });
        DupRows.Clear();
        DupStatus = null;
        HasResult = true;
        OnPropertyChanged(nameof(Result));
    }

    /// <summary>Раскрыть или свернуть строку дерева: дети вставляются сразу под ней, свёртка убирает всё глубже.</summary>
    [RelayCommand]
    public void Toggle(DirRow row)
    {
        if (!row.CanExpand) return;
        var i = Tree.IndexOf(row);
        if (i < 0) return;
        if (row.IsExpanded)
        {
            while (i + 1 < Tree.Count && Tree[i + 1].Depth > row.Depth) Tree.RemoveAt(i + 1);
            row.IsExpanded = false;
        }
        else
        {
            var k = i + 1;
            foreach (var c in row.MakeChildren(Loc.Instance.Lang)) Tree.Insert(k++, c);
            row.IsExpanded = true;
        }
    }

    /// <summary>Выбор в дереве: карта подсвечивает узел.</summary>
    [RelayCommand]
    public void Pick(DirRow row)
    {
        foreach (var r in Tree) r.IsSelected = r == row;
        if (!row.IsMore) Selected = row.Node;
    }

    /// <summary>Карта: «Вверх» к родителю текущего корня карты.</summary>
    [RelayCommand]
    private void MapUp()
    {
        if (MapRoot?.Parent is { } p) MapRoot = p;
    }

    /// <summary>Двойной щелчок по папке на карте или в дереве - карта показывает её.</summary>
    public void Zoom(DirNode n)
    {
        if (n.IsDir) MapRoot = n;
        else if (n.Parent is { } p) MapRoot = p;
        Selected = n;
    }

    /// <summary>Подпись под картой при наведении: путь, размер, доля.</summary>
    public void Hover(DirNode? n)
    {
        var lang = Loc.Instance.Lang;
        HoverText = n is null ? null : $"{n.Path} - {Units.Bytes(n.Size, lang)} ({Units.Number(n.Share * 100, 1, lang)} %)";
    }

    [RelayCommand]
    public async Task ScanJunkAsync()
    {
        if (JunkBusy) return;
        JunkBusy = true;
        var lang = Loc.Instance.Lang;
        try
        {
            var env = _services.Env;
            var fs = _services.DiskWalker;
            var rb = _services.RecycleBinSize;
            var hits = await Task.Run(() => Junk.Scan(env, fs, d => Directory.EnumerateDirectories(d), p => Directory.Exists(p), DateTime.UtcNow, CancellationToken.None, rb));
            JunkRows.Clear();
            foreach (var h in hits)
            {
                var row = new DiskListRow
                {
                    A = Strings.T(h.Location.NameKey, lang), Note = (h.Path.Length > 0 ? h.Path + " - " : "") + Strings.T(h.Location.NoteKey, lang),
                    B = Units.Bytes(h.Bytes, lang), C = Strings.T("Junk.Safety." + h.Location.Safety, lang), Junk = h, Path = h.Path,
                    CanCheck = h.Location.Safety != JunkSafety.ShowOnly && _services.Recycler is not null,
                };
                row.IsChecked = row.CanCheck && h.Location.Safety == JunkSafety.Safe;
                row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DiskListRow.IsChecked)) UpdateRecycleText(); };
                JunkRows.Add(row);
            }
            JunkStatus = hits.Count == 0 ? Strings.T("Disk.JunkNone", lang) : null;
            UpdateRecycleText();
        }
        finally { JunkBusy = false; }
    }

    private void UpdateRecycleText()
    {
        var bytes = JunkRows.Where(r => r.IsChecked && r.CanCheck).Sum(r => r.Junk!.Bytes);
        RecycleText = JunkRows.Any(r => r.CanCheck) ? Strings.F("Disk.Recycle", Loc.Instance.Lang, Units.Bytes(bytes, Loc.Instance.Lang)) : null;
        RecycleCommand.NotifyCanExecuteChanged();
    }

    private bool CanRecycle() => _services.Recycler is not null && JunkRows.Any(r => r.IsChecked && r.CanCheck) && !JunkBusy;

    /// <summary>
    /// В Корзину - только отмеченное, только внутри мест белого списка, по подтверждению с итогом. Вернуть, сколько
    /// отправлено (0 - отказ или нечего).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRecycle))]
    public async Task<int> RecycleAsync()
    {
        var lang = Loc.Instance.Lang;
        var chosen = JunkRows.Where(r => r.IsChecked && r.CanCheck).Select(r => r.Junk!).ToList();
        if (chosen.Count == 0 || _services.Recycler is not { } bin) return 0;
        var fs = _services.DiskWalker;
        var now = DateTime.UtcNow;
        var targets = chosen.SelectMany(h => Junk.Targets(h, fs, now)).ToList();
        var allowed = chosen.Select(h => h.Path).ToList();
        targets = targets.Where(p => Junk.IsInside(p, allowed)).ToList(); // вторая проверка у самого удаления
        if (targets.Count == 0) return 0;
        var list = string.Join("\n", chosen.Select(h => $"{Strings.T(h.Location.NameKey, lang)}: {Units.Bytes(h.Bytes, lang)}"));
        var ask = Strings.F("Disk.RecycleAsk", lang, chosen.Count, Units.Bytes(chosen.Sum(h => h.Bytes), lang), chosen.Sum(h => h.Files).ToString("#,0"), list);
        if (!Confirm(ask)) return 0;
        JunkBusy = true;
        int sent;
        try { sent = await Task.Run(() => bin.Recycle(targets)); }
        finally { JunkBusy = false; }
        await ScanJunkAsync();
        JunkStatus = Strings.F("Disk.RecycleDone", lang, sent);
        return sent;
    }

    [RelayCommand]
    public async Task FindDuplicatesAsync()
    {
        if (_result is not { } r || DupBusy) return;
        DupBusy = true;
        var lang = Loc.Instance.Lang;
        try
        {
            var groups = await Task.Run(() => Duplicates.Find(r.Root, p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan), 1 << 20, CancellationToken.None));
            DupRows.Clear();
            foreach (var g in groups.Take(100))
                DupRows.Add(new DiskListRow { A = Path.GetFileName(g.Paths[0]), Note = string.Join("\n", g.Paths), B = Units.Bytes(g.Size, lang) + " × " + g.Paths.Count, C = Units.Bytes(g.Wasted, lang) });
            DupStatus = groups.Count == 0 ? Strings.T("Disk.DupsNone", lang) : Strings.F("Disk.DupsLine", lang, groups.Count, Units.Bytes(groups.Sum(g => g.Wasted), lang));
        }
        finally { DupBusy = false; }
    }

    public string? ExportCsv() => _result is { } r ? DiskExport.ToCsv(r.Root, 3) : null;

    public string? ExportHtml() => _result is { } r ? DiskExport.ToHtml(r, ExtStats.Of(r.Root), JunkRows.Select(j => j.Junk!).Where(j => j is not null).ToList(), Loc.Instance.Lang) : null;

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
