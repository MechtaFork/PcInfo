using System.Collections.Concurrent;
using PcInfo.Core.DiskUsage;

namespace PcInfo.Core.Search;

/// <summary>
/// Содержимое папки для индекса поиска (в законах - свои временные папки или поддельная файловая система). Нет доступа -
/// <see cref="UnauthorizedAccessException"/> или <see cref="IOException"/>: папка пропускается, обход идёт дальше.
/// </summary>
public interface IEntryWalker
{
    IEnumerable<IndexEntry> List(string dir);

    /// <summary>Сведения об одном пути (живые изменения); нет такого - null.</summary>
    IndexEntry? Stat(string path);
}

/// <summary>Настоящая файловая система: скрытые и системные тоже, ссылки на папки не обходятся (петли, двойной счёт).</summary>
public sealed class RealEntryWalker : IEntryWalker
{
    private static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false,
    };

    public IEnumerable<IndexEntry> List(string dir)
    {
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Opts))
            yield return Of(e);
    }

    public IndexEntry? Stat(string path)
    {
        try
        {
            FileSystemInfo e = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return e.Exists ? Of(e) : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static IndexEntry Of(FileSystemInfo e)
    {
        var dir = e is DirectoryInfo;
        var reparse = (e.Attributes & FileAttributes.ReparsePoint) != 0;
        return new IndexEntry(e.Name, dir, dir || reparse ? 0 : ((FileInfo)e).Length, e.LastWriteTimeUtc, e.CreationTimeUtc, e.LastAccessTimeUtc, e.Attributes);
    }
}

/// <summary>Ход сборки индекса: сколько записей, текущая папка.</summary>
public sealed record IndexProgress(long Entries, string Current);

/// <summary>
/// Сборка индекса поиска: обход папок (несколько потоков читают папки, один добавляет - номера родителей всегда раньше
/// детей) или дерево быстрого скана MFT этапа 11 (общий код с «Местом на диске»). Исключённые папки не входят вместе
/// со всем внутри; ссылки на папки не обходятся.
/// </summary>
public static class IndexBuilder
{
    /// <summary>Входит ли путь в исключённые папки (сама папка или внутри неё; без регистра).</summary>
    public static bool Excluded(string path, IReadOnlyList<string> exclude)
    {
        foreach (var raw in exclude)
        {
            var x = raw.Trim().TrimEnd('\\');
            if (x.Length == 0) continue;
            if (path.Length >= x.Length && path.StartsWith(x, StringComparison.OrdinalIgnoreCase) && (path.Length == x.Length || path[x.Length] == '\\'))
                return true;
        }
        return false;
    }

    /// <summary>Корень в виде «C:\» или «D:\Папка» (без косой на конце, кроме корня диска).</summary>
    public static string NormalizeRoot(string root)
    {
        var r = root.Trim();
        if (r.Length == 2 && r[1] == ':') return r + "\\";
        return r.Length > 3 ? r.TrimEnd('\\') : r;
    }

    /// <summary>
    /// Собрать индекс по корням: для корня диска сначала <paramref name="fast"/> (MFT, администратор), не вышло - обход.
    /// Вернуть индекс с посчитанными порядками и число пропущенных папок (нет доступа).
    /// </summary>
    public static (FileIndex Index, int Denied) Build(IReadOnlyList<string> roots, IEntryWalker walker, Func<string, DirNode?>? fast,
        IReadOnlyList<string> exclude, IProgress<IndexProgress>? progress, CancellationToken ct, int threads = 4)
    {
        var idx = new FileIndex { BuiltUtc = DateTime.UtcNow };
        var denied = 0;
        foreach (var raw in roots.Select(NormalizeRoot).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (Excluded(raw, exclude)) continue;
            DirNode? tree = null;
            if (fast is not null && raw.Length == 3)
            {
                try { tree = fast(raw); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { tree = null; }
            }
            if (tree is not null) AddTree(idx, tree, exclude);
            else denied += AddRoot(idx, raw, walker, exclude, progress, ct, threads);
        }
        idx.UpdatedUtc = DateTime.UtcNow;
        idx.BuildOrders();
        progress?.Report(new IndexProgress(idx.Count, ""));
        return (idx, denied);
    }

    /// <summary>Дерево быстрого скана (MFT) в индекс: имена, размеры, время изменения; атрибутов, кроме «папка», MFT-скан не даёт.</summary>
    public static int AddTree(FileIndex idx, DirNode root, IReadOnlyList<string> exclude)
    {
        var t = root.LastWriteUtc == default ? DateTime.UnixEpoch : root.LastWriteUtc;
        var top = idx.Add(-1, new IndexEntry(NormalizeRoot(root.Path), true, 0, t, t, t, FileAttributes.Directory));
        var n = 0;
        var stack = new Stack<(DirNode Node, int At)>();
        stack.Push((root, top));
        while (stack.Count > 0)
        {
            var (node, at) = stack.Pop();
            foreach (var c in node.Children)
            {
                if (c.IsDir && Excluded(c.Path, exclude)) continue;
                var w = c.LastWriteUtc == default ? DateTime.UnixEpoch : c.LastWriteUtc;
                var i = idx.Add(at, new IndexEntry(c.Name, c.IsDir, c.IsDir ? 0 : c.Size, w, w, w, c.IsDir ? FileAttributes.Directory : FileAttributes.Normal));
                n++;
                if (c.IsDir) stack.Push((c, i));
            }
        }
        return n;
    }

    /// <summary>Обход папки в индекс. Вернуть, сколько папок пропущено (нет доступа).</summary>
    public static int AddRoot(FileIndex idx, string root, IEntryWalker walker, IReadOnlyList<string> exclude, IProgress<IndexProgress>? progress,
        CancellationToken ct, int threads = 4)
    {
        root = NormalizeRoot(root);
        var now = DateTime.UtcNow;
        var info = root.Length == 3 ? null : walker.Stat(root);
        if (root.Length != 3 && info is not { IsDir: true }) return 1;
        var top = idx.Add(-1, info is { } ri ? ri with { Name = root } : new IndexEntry(root, true, 0, now, now, now, FileAttributes.Directory));
        var denied = 0;
        var pending = 1;
        var work = new BlockingCollection<(int At, string Path)>();
        var done = new BlockingCollection<(int At, string Path, List<IndexEntry>? Items)>();
        work.Add((top, root));
        var workers = Enumerable.Range(0, Math.Max(1, threads)).Select(_ => Task.Run(() =>
        {
            foreach (var (at, path) in work.GetConsumingEnumerable())
            {
                List<IndexEntry>? items;
                try { items = ct.IsCancellationRequested ? null : walker.List(path).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { items = null; }
                done.Add((at, path, items));
            }
        })).ToArray();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var last = 0L;
        try
        {
            while (pending > 0)
            {
                var (at, path, items) = done.Take(ct);
                pending--;
                if (items is null) { denied++; continue; }
                foreach (var e in items)
                {
                    var sub = path.EndsWith('\\') ? path + e.Name : path + "\\" + e.Name;
                    if (e.IsDir && Excluded(sub, exclude)) continue; // исключённая папка не входит и сама
                    var i = idx.Add(at, e);
                    if (!e.IsDir || (e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    pending++;
                    work.Add((i, sub));
                }
                if (progress is not null && sw.ElapsedMilliseconds - last > 200)
                {
                    last = sw.ElapsedMilliseconds;
                    progress.Report(new IndexProgress(idx.Count, path));
                }
            }
        }
        finally
        {
            work.CompleteAdding();
            Task.WaitAll(workers);
        }
        return denied;
    }
}

/// <summary>Изменение файловой системы для живого индекса.</summary>
public enum ChangeKind { Created, Deleted, Changed, Renamed }

public sealed record FsChange(ChangeKind Kind, string Path, string? OldPath = null);

/// <summary>
/// Живые изменения в индексе: создание (папка - со всем содержимым: её могли перенести целиком), удаление (со всем
/// внутри), изменение (размер и даты - запись переставляется в порядках), переименование (внутри той же папки - на месте,
/// перенос в другую - удалить и добавить). Пути вне корней индекса и исключённые - мимо.
/// </summary>
public static class IndexUpdater
{
    public static bool Apply(FileIndex idx, FsChange c, IEntryWalker walker, IReadOnlyList<string> exclude)
    {
        if (Excluded(c.Path, exclude) && (c.OldPath is null || Excluded(c.OldPath, exclude))) return false;
        switch (c.Kind)
        {
            case ChangeKind.Deleted:
                return idx.Remove(idx.FindPath(c.Path)) > 0;
            case ChangeKind.Changed:
            {
                var at = idx.FindPath(c.Path);
                if (at < 0) return Create(idx, c.Path, walker, exclude);
                if (walker.Stat(c.Path) is not { } e) return idx.Remove(at) > 0;
                idx.Update(at, e);
                return true;
            }
            case ChangeKind.Renamed:
            {
                var old = c.OldPath is null ? -1 : idx.FindPath(c.OldPath);
                if (old < 0) return Create(idx, c.Path, walker, exclude);
                if (Excluded(c.Path, exclude)) return idx.Remove(old) > 0;
                var newParent = idx.FindPath(Parent(c.Path));
                if (newParent == idx.Parent(old) && newParent >= 0)
                {
                    var name = System.IO.Path.GetFileName(c.Path.TrimEnd('\\'));
                    var clash = idx.Find(newParent, name);
                    if (clash >= 0 && clash != old) idx.Remove(clash); // заменили существующий
                    idx.Rename(old, name);
                    return true;
                }
                idx.Remove(old);
                return Create(idx, c.Path, walker, exclude);
            }
            default:
                return Create(idx, c.Path, walker, exclude);
        }
    }

    private static bool Excluded(string p, IReadOnlyList<string> exclude) => IndexBuilder.Excluded(p, exclude);

    public static string Parent(string path)
    {
        var p = path.TrimEnd('\\');
        var cut = p.LastIndexOf('\\');
        if (cut < 0) return "";
        return cut == 2 && p[1] == ':' ? p[..3] : p[..cut];
    }

    private static bool Create(FileIndex idx, string path, IEntryWalker walker, IReadOnlyList<string> exclude)
    {
        var parent = idx.FindPath(Parent(path));
        if (parent < 0 || !idx.IsDir(parent) || walker.Stat(path) is not { } e) return false;
        var i = idx.Add(parent, e);
        if (e.IsDir && (e.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            // перенесли папку целиком - её содержимое тоже (без порядков: Add вставляет в них сам)
            var stack = new Stack<(int At, string Path)>();
            stack.Push((i, path));
            while (stack.Count > 0)
            {
                var (at, p) = stack.Pop();
                IEnumerable<IndexEntry> items;
                try { items = walker.List(p).ToList(); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { continue; }
                foreach (var it in items)
                {
                    var sub = p.TrimEnd('\\') + "\\" + it.Name;
                    if (it.IsDir && Excluded(sub, exclude)) continue;
                    var k = idx.Add(at, it);
                    if (it.IsDir && (it.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((k, sub));
                }
            }
        }
        return true;
    }
}

/// <summary>
/// Наблюдатель за корнями индекса (FileSystemWatcher): события копятся и применяются пачкой раз в 100 мс (повторы одного
/// пути склеиваются); переполнение буфера - событие <see cref="Overflow"/> (окно переиндексирует). Без прав администратора.
/// </summary>
public sealed class IndexWatcher : IDisposable
{
    private readonly FileIndex _idx;
    private readonly IEntryWalker _walker;
    private readonly IReadOnlyList<string> _exclude;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentQueue<FsChange> _queue = new();
    private readonly Timer _timer;
    private int _busy;

    public IndexWatcher(FileIndex idx, IEnumerable<string> roots, IEntryWalker walker, IReadOnlyList<string> exclude, int periodMs = 100)
    {
        _idx = idx;
        _walker = walker;
        _exclude = exclude;
        foreach (var r in roots)
        {
            try
            {
                var w = new FileSystemWatcher(r)
                {
                    IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes | NotifyFilters.CreationTime,
                };
                w.Created += (_, e) => _queue.Enqueue(new FsChange(ChangeKind.Created, e.FullPath));
                w.Deleted += (_, e) => _queue.Enqueue(new FsChange(ChangeKind.Deleted, e.FullPath));
                w.Changed += (_, e) => _queue.Enqueue(new FsChange(ChangeKind.Changed, e.FullPath));
                w.Renamed += (_, e) => _queue.Enqueue(new FsChange(ChangeKind.Renamed, e.FullPath, e.OldFullPath));
                w.Error += (_, _) => Overflow?.Invoke();
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        }
        _timer = new Timer(_ => Drain(), null, periodMs, periodMs);
    }

    /// <summary>Сколько корней правда наблюдается.</summary>
    public int Watching => _watchers.Count;

    /// <summary>Индекс изменился (после пачки; с потока таймера).</summary>
    public event Action<int>? Applied;

    /// <summary>Буфер событий переполнился - что-то пропущено, нужна переиндексация.</summary>
    public event Action? Overflow;

    /// <summary>Применить накопленное сейчас (законы зовут напрямую).</summary>
    public int Drain()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return 0;
        try
        {
            var batch = new List<FsChange>();
            while (_queue.TryDequeue(out var c)) batch.Add(c);
            if (batch.Count == 0) return 0;
            var n = 0;
            foreach (var c in Coalesce(batch))
                if (IndexUpdater.Apply(_idx, c, _walker, _exclude)) n++;
            if (n > 0)
            {
                _idx.UpdatedUtc = DateTime.UtcNow;
                Applied?.Invoke(n);
            }
            return n;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Склеить пачку: подряд идущие «изменён» одного пути - одно; порядок остального сохраняется.</summary>
    public static List<FsChange> Coalesce(IReadOnlyList<FsChange> batch)
    {
        var res = new List<FsChange>(batch.Count);
        var lastChanged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in batch)
        {
            if (c.Kind == ChangeKind.Changed && lastChanged.TryGetValue(c.Path, out var at) && at == res.Count - 1) continue;
            if (c.Kind == ChangeKind.Changed) lastChanged[c.Path] = res.Count;
            res.Add(c);
        }
        return res;
    }

    public void Dispose()
    {
        _timer.Dispose();
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }
}

/// <summary>Индекс на диске: запись через временный файл и замену (оборванная запись не портит прежний), чтение - битый файл = null.</summary>
public static class IndexStore
{
    public static void Save(FileIndex idx, string file)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            idx.Save(fs);
        File.Move(tmp, file, overwrite: true);
    }

    public static FileIndex? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var idx = FileIndex.Load(fs);
            idx?.BuildOrders();
            return idx;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
