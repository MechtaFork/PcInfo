using System.Collections.Concurrent;

namespace PcInfo.Core.DiskUsage;

/// <summary>Запись каталога: имя, папка ли, размер (у папки 0 - считается по детям), время изменения.</summary>
public readonly record struct FsEntry(string Name, bool IsDir, long Size, DateTime LastWriteUtc);

/// <summary>
/// Источник содержимого папок (в законах - поддельная файловая система в памяти и временные папки). Нет доступа -
/// <see cref="UnauthorizedAccessException"/> или <see cref="IOException"/>: скан помечает папку и идёт дальше.
/// </summary>
public interface IFileWalker
{
    IEnumerable<FsEntry> List(string dir);
    string Combine(string dir, string name);
}

/// <summary>Узел дерева размеров: файл или папка; у папки размер = сумма детей (закон), число файлов внутри.</summary>
public sealed class DirNode
{
    public DirNode(string name, string path, bool isDir, DirNode? parent)
    {
        Name = name;
        Path = path;
        IsDir = isDir;
        Parent = parent;
    }

    public string Name { get; }
    public string Path { get; }
    public bool IsDir { get; }
    public DirNode? Parent { get; }
    public long Size { get; internal set; }
    public long Files { get; internal set; }
    public DateTime LastWriteUtc { get; internal set; }
    /// <summary>Папку не удалось прочитать (нет прав, исчезла) - размер без неё.</summary>
    public bool Denied { get; internal set; }
    public List<DirNode> Children { get; } = new();

    /// <summary>Расширение файла в нижнем регистре без точки («mp4»), у папок и файлов без расширения - пусто.</summary>
    public string Ext
    {
        get
        {
            if (IsDir) return "";
            var i = Name.LastIndexOf('.');
            return i <= 0 || i == Name.Length - 1 ? "" : Name[(i + 1)..].ToLowerInvariant();
        }
    }

    /// <summary>Доля от родителя (0..1).</summary>
    public double Share => Parent is { Size: > 0 } p ? (double)Size / p.Size : 1;

    public IEnumerable<DirNode> Descendants()
    {
        var stack = new Stack<DirNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            for (var i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }
}

/// <summary>Ход скана: сколько файлов и байт уже насчитано, какая папка сейчас.</summary>
public sealed record ScanProgress(long Files, long Bytes, string Current);

/// <summary>Итог скана: корень, сколько папок не прочитано, секунд.</summary>
public sealed record ScanResult(DirNode Root, int DeniedDirs, double Seconds);

/// <summary>
/// Скан дерева размеров как WinDirStat (этап 11): обход папок параллельно (несколько потоков на верхних уровнях),
/// недоступное пропускается с пометкой, отмена - быстро (проверка между папками), ссылки-петли не обходятся (обходчик
/// не отдаёт точки повторной обработки как папки). Размер папки - сумма детей, дети по убыванию размера.
/// </summary>
public static class DiskScanner
{
    public static ScanResult Scan(string root, IFileWalker fs, IProgress<ScanProgress>? progress, CancellationToken ct, int threads = 4)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var top = new DirNode(root, root, true, null);
        long files = 0, bytes = 0, denied = 0;
        var lastReport = 0L;
        void Walk(DirNode dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            List<FsEntry> entries;
            try { entries = fs.List(dir.Path).ToList(); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                dir.Denied = true;
                Interlocked.Increment(ref denied);
                return;
            }
            var subdirs = new List<DirNode>();
            foreach (var e in entries)
            {
                var n = new DirNode(e.Name, fs.Combine(dir.Path, e.Name), e.IsDir, dir) { LastWriteUtc = e.LastWriteUtc };
                if (!e.IsDir)
                {
                    n.Size = Math.Max(0, e.Size);
                    n.Files = 1;
                    Interlocked.Increment(ref files);
                    Interlocked.Add(ref bytes, n.Size);
                }
                else subdirs.Add(n);
                dir.Children.Add(n);
            }
            if (depth < 2 && threads > 1 && subdirs.Count > 1)
                Parallel.ForEach(subdirs, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, d => Walk(d, depth + 1));
            else
                foreach (var d in subdirs) Walk(d, depth + 1);
            var now = sw.ElapsedMilliseconds;
            if (progress is not null && now - Interlocked.Read(ref lastReport) > 200)
            {
                Interlocked.Exchange(ref lastReport, now);
                progress.Report(new ScanProgress(Interlocked.Read(ref files), Interlocked.Read(ref bytes), dir.Path));
            }
        }
        Walk(top, 0);
        Finish(top);
        progress?.Report(new ScanProgress(files, bytes, root));
        return new ScanResult(top, (int)denied, sw.Elapsed.TotalSeconds);
    }

    /// <summary>Размеры и число файлов папок снизу вверх, дети по убыванию размера (потом по имени - устойчиво).</summary>
    public static void Finish(DirNode root)
    {
        foreach (var n in PostOrder(root))
        {
            if (!n.IsDir) continue;
            long size = 0, count = 0;
            foreach (var c in n.Children) { size += c.Size; count += c.Files; }
            n.Size = size;
            n.Files = count;
            n.Children.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static IEnumerable<DirNode> PostOrder(DirNode root)
    {
        var stack = new Stack<(DirNode N, bool Done)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (n, done) = stack.Pop();
            if (done) { yield return n; continue; }
            stack.Push((n, true));
            foreach (var c in n.Children) stack.Push((c, false));
        }
    }

    /// <summary>Самые большие файлы (или папки) дерева, по убыванию.</summary>
    public static IReadOnlyList<DirNode> Largest(DirNode root, int count, bool dirs)
    {
        var heap = new PriorityQueue<DirNode, long>();
        foreach (var n in root.Descendants())
        {
            if (n == root || n.IsDir != dirs) continue;
            heap.Enqueue(n, n.Size);
            if (heap.Count > count) heap.Dequeue();
        }
        var list = new List<DirNode>();
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        return list;
    }
}

/// <summary>Статистика по расширению: сколько байт и файлов, доля.</summary>
public sealed record ExtStat(string Ext, long Bytes, long Files, double Share, string Category);

public static class ExtStats
{
    private static readonly Dictionary<string, string> Cat = new(StringComparer.OrdinalIgnoreCase);

    static ExtStats()
    {
        void Add(string cat, string list) { foreach (var e in list.Split(' ')) Cat[e] = cat; }
        Add("video", "mp4 mkv avi mov wmv webm m4v ts flv mpg mpeg");
        Add("image", "jpg jpeg png gif bmp tif tiff webp heic raw psd svg ico");
        Add("audio", "mp3 wav flac ogg m4a aac wma opus");
        Add("doc", "pdf doc docx xls xlsx ppt pptx txt md rtf odt csv epub");
        Add("archive", "zip rar 7z tar gz bz2 xz iso cab zst");
        Add("program", "exe dll sys msi msix appx bat cmd ps1 jar so");
        Add("code", "cs js ts py cpp c h hpp java go rs json xml xaml html css yml yaml");
        Add("data", "db sqlite bin dat pak vhd vhdx vmdk blend fbx obj glb uasset umap");
    }

    /// <summary>Категория расширения (видео, картинки, ... «другое») - цвет в карте и фильтры поиска.</summary>
    public static string Category(string ext) => Cat.TryGetValue(ext, out var c) ? c : "other";

    public static IReadOnlyList<ExtStat> Of(DirNode root)
    {
        var by = new Dictionary<string, (long B, long F)>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in root.Descendants())
        {
            if (n.IsDir) continue;
            var cur = by.GetValueOrDefault(n.Ext);
            by[n.Ext] = (cur.B + n.Size, cur.F + 1);
        }
        var total = Math.Max(1, by.Values.Sum(v => v.B));
        return by.Select(kv => new ExtStat(kv.Key, kv.Value.B, kv.Value.F, (double)kv.Value.B / total, Category(kv.Key)))
            .OrderByDescending(e => e.Bytes).ThenBy(e => e.Ext, StringComparer.Ordinal).ToList();
    }
}

/// <summary>Настоящая файловая система: без перехода по ссылкам и точкам повторной обработки (петли), скрытое тоже считается.</summary>
public sealed class RealFileWalker : IFileWalker
{
    private static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false,
    };

    public IEnumerable<FsEntry> List(string dir)
    {
        var info = new DirectoryInfo(dir);
        foreach (var e in info.EnumerateFileSystemInfos("*", Opts))
        {
            var reparse = (e.Attributes & FileAttributes.ReparsePoint) != 0;
            if (e is DirectoryInfo)
            {
                if (reparse) continue; // ссылка на папку - не обходить (петли, двойной счёт)
                yield return new FsEntry(e.Name, true, 0, e.LastWriteTimeUtc);
            }
            else if (e is FileInfo f) yield return new FsEntry(f.Name, false, reparse ? 0 : f.Length, f.LastWriteTimeUtc);
        }
    }

    public string Combine(string dir, string name) => System.IO.Path.Combine(dir, name);
}
