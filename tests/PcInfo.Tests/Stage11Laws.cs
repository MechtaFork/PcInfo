using System.Text;
using System.Windows;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.DiskUsage;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Поддельная файловая система в памяти: папки, файлы, недоступные папки, медленный обход.</summary>
internal sealed class MemFs : IFileWalker
{
    public readonly Dictionary<string, List<FsEntry>> Dirs = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Denied = new(StringComparer.OrdinalIgnoreCase);
    public int DelayMs { get; set; }
    public int Listed;

    public IEnumerable<FsEntry> List(string dir)
    {
        Interlocked.Increment(ref Listed);
        if (DelayMs > 0) Thread.Sleep(DelayMs);
        if (Denied.Contains(dir)) throw new UnauthorizedAccessException(dir);
        return Dirs.TryGetValue(dir, out var l) ? l : throw new DirectoryNotFoundException(dir);
    }

    public string Combine(string dir, string name) => dir.TrimEnd('\\') + "\\" + name;

    public void AddDir(string path) { if (!Dirs.ContainsKey(path)) Dirs[path] = new(); }

    /// <summary>Случайное дерево: до <paramref name="depth"/> уровней, файлы случайного размера и расширения.</summary>
    public static MemFs Random(int seed, int depth = 4, int width = 5, string root = "R:")
    {
        var r = new Random(seed);
        var fs = new MemFs();
        string[] ext = { "mp4", "jpg", "txt", "zip", "exe", "cs", "bin", "", "PNG", "tar.gz" };
        void Fill(string dir, int d)
        {
            fs.AddDir(dir);
            var n = r.Next(0, width + 1);
            for (var i = 0; i < n; i++)
            {
                if (d < depth && r.NextDouble() < 0.4)
                {
                    var name = "d" + i;
                    fs.Dirs[dir].Add(new FsEntry(name, true, 0, new DateTime(2026, 1, 1)));
                    Fill(fs.Combine(dir, name), d + 1);
                }
                else
                {
                    var e = ext[r.Next(ext.Length)];
                    var size = r.NextDouble() < 0.1 ? 0 : (long)Math.Pow(10, r.NextDouble() * 9);
                    fs.Dirs[dir].Add(new FsEntry("f" + i + (e.Length > 0 ? "." + e : ""), false, size, new DateTime(2026, 1, 1).AddDays(-r.Next(400))));
                }
            }
        }
        Fill(root, 0);
        return fs;
    }
}

internal sealed class FakeRecycler : IRecycler
{
    public readonly List<string> Asked = new();
    public int Recycle(IReadOnlyList<string> paths) { Asked.AddRange(paths); return paths.Count; }
}

/// <summary>Этап 11: место на диске как WinDirStat, кеш и мусор, дубликаты, экспорт. Файлы - только временные.</summary>
[Collection("wpf")]
public class Stage11Laws
{
    private static string TempDir(string tag)
    {
        var d = Path.Combine(Path.GetTempPath(), $"PcInfo-s11-{tag}-{Guid.NewGuid():N}"[..40]);
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Drop(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } // своя временная папка закона
    }

    [Fact]
    public void Размер_папки_сумма_детей_и_дети_по_убыванию()
    {
        for (var seed = 0; seed < 150; seed++)
        {
            var fs = MemFs.Random(seed);
            var r = DiskScanner.Scan("R:", fs, null, CancellationToken.None, threads: seed % 3 + 1);
            foreach (var n in r.Root.Descendants().Where(n => n.IsDir))
            {
                Assert.Equal(n.Children.Sum(c => c.Size), n.Size);
                Assert.Equal(n.Children.Sum(c => c.Files), n.Files);
                Assert.True(n.Children.Zip(n.Children.Skip(1)).All(p => p.First.Size >= p.Second.Size), $"сид {seed}: порядок в {n.Path}");
                Assert.All(n.Children, c => Assert.Same(n, c.Parent));
            }
            var files = fs.Dirs.Values.SelectMany(l => l).Where(e => !e.IsDir).ToList();
            Assert.Equal(files.Sum(f => f.Size), r.Root.Size);
            Assert.Equal(files.Count, r.Root.Files);
            Assert.Equal(0, r.DeniedDirs);
            var largest = DiskScanner.Largest(r.Root, 5, false);
            Assert.Equal(files.Select(f => f.Size).OrderByDescending(x => x).Take(5), largest.Select(n => n.Size));
        }
    }

    [Fact]
    public void Карта_площади_пропорциональны_без_наложений_и_внутри()
    {
        var rnd = new Random(1101);
        for (var k = 0; k < 400; k++)
        {
            var n = rnd.Next(0, 40);
            var w = Enumerable.Range(0, n).Select(_ => rnd.NextDouble() < 0.1 ? 0 : Math.Pow(10, rnd.NextDouble() * 6)).ToList();
            var box = new TRect(rnd.Next(0, 50), rnd.Next(0, 50), rnd.Next(1, 900), rnd.Next(1, 600));
            var rects = Treemap.Squarify(w, box);
            Assert.Equal(n, rects.Length);
            var total = w.Sum();
            for (var i = 0; i < n; i++)
            {
                var want = total > 0 ? w[i] / total * box.Area : 0;
                Assert.True(Math.Abs(rects[i].Area - want) <= 1e-6 * box.Area + 1e-9, $"{k}/{i}: {rects[i].Area} против {want}");
                if (w[i] <= 0) continue;
                Assert.True(rects[i].X >= box.X - 1e-6 && rects[i].Y >= box.Y - 1e-6 && rects[i].X + rects[i].W <= box.X + box.W + 1e-6 && rects[i].Y + rects[i].H <= box.Y + box.H + 1e-6, $"{k}/{i} за рамкой");
                for (var j = i + 1; j < n; j++)
                {
                    var ox = Math.Min(rects[i].X + rects[i].W, rects[j].X + rects[j].W) - Math.Max(rects[i].X, rects[j].X);
                    var oy = Math.Min(rects[i].Y + rects[i].H, rects[j].Y + rects[j].H) - Math.Max(rects[i].Y, rects[j].Y);
                    Assert.False(ox > 1e-6 && oy > 1e-6 && ox * oy > 1e-6 * box.Area, $"{k}: {i} и {j} наложены");
                }
            }
        }
        // квадратичная раскладка: плитки близки к квадратам (у 10 равных в квадрате - не полоски)
        var sq = Treemap.Squarify(Enumerable.Repeat(1.0, 16).ToList(), new TRect(0, 0, 400, 400));
        Assert.All(sq, r => Assert.InRange(Math.Max(r.W / r.H, r.H / r.W), 1, 2.5));
        // дерево: дети внутри родителя, попадание - самый глубокий
        var tree = DiskScanner.Scan("R:", MemFs.Random(7, 5, 6), null, CancellationToken.None).Root;
        var tiles = Treemap.Layout(tree, new TRect(0, 0, 800, 500));
        var byNode = tiles.ToDictionary(t => t.Node);
        foreach (var t in tiles.Where(t => t.Node.Parent is not null && byNode.ContainsKey(t.Node.Parent)))
        {
            var p = byNode[t.Node.Parent!].Rect;
            Assert.True(t.Rect.X >= p.X - 1e-6 && t.Rect.Y >= p.Y - 1e-6 && t.Rect.X + t.Rect.W <= p.X + p.W + 1e-6 && t.Rect.Y + t.Rect.H <= p.Y + p.H + 1e-6);
        }
        var leaf = tiles.Where(t => !t.Node.IsDir && t.Rect.Area > 50).OrderByDescending(t => t.Depth).First();
        Assert.Same(leaf.Node, Treemap.Hit(tiles, leaf.Rect.X + leaf.Rect.W / 2, leaf.Rect.Y + leaf.Rect.H / 2)!.Value.Node);
        Assert.Null(Treemap.Hit(tiles, -5, -5));
    }

    [Fact]
    public void Можно_удалить_только_внутри_белого_списка()
    {
        var roots = new[] { @"C:\Users\u\AppData\Local\Temp", @"C:\Windows\Temp" };
        Assert.True(Junk.IsInside(@"C:\Users\u\AppData\Local\Temp\a.tmp", roots));
        Assert.True(Junk.IsInside(@"c:/users/U/appdata/local/temp/x/y", roots));
        Assert.False(Junk.IsInside(@"C:\Users\u\AppData\Local\Temp", roots));       // сама папка - нет
        Assert.False(Junk.IsInside(@"C:\Users\u\AppData\Local\TempX\a", roots));     // похожее имя - нет
        Assert.False(Junk.IsInside(@"C:\Users\u\AppData\Local\Temp\..\..\Roaming\a", roots));
        Assert.False(Junk.IsInside(@"C:\Windows\System32\a.dll", roots));
        // шаблоны: только из переменных окружения, нет переменной - места нет; «*» - только существующие профили
        string? Env(string k) => k switch { "LOCALAPPDATA" => @"C:\L", "TEMP" => @"C:\T\", _ => null };
        Assert.Equal(@"C:\T", Junk.Expand("%TEMP%", Env));
        Assert.Null(Junk.Expand(@"%WINDIR%\Temp", Env));
        Assert.Null(Junk.Expand("%BROKEN", Env));
        var exist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { @"C:\L\Google\Chrome\User Data", @"C:\L\Google\Chrome\User Data\Default", @"C:\L\Google\Chrome\User Data\Default\Cache", @"C:\L\Google\Chrome\User Data\Profile 1" };
        var chrome = Junk.Known.Single(k => k.Id == "chrome");
        var paths = Junk.Resolve(chrome, Env, d => exist.Where(e => Path.GetDirectoryName(e) == d), exist.Contains);
        Assert.Equal(new[] { @"C:\L\Google\Chrome\User Data\Default\Cache" }, paths);
        // каждое место белого списка - от переменной окружения, без личных путей в коде
        Assert.All(Junk.Known.SelectMany(k => k.Templates), t => Assert.StartsWith("%", t));
        Assert.Equal(Junk.Known.Count, Junk.Known.Select(k => k.Id).Distinct().Count());
        Assert.All(Junk.Known, k => { Assert.NotEqual(k.NameKey, Strings.T(k.NameKey, Lang.Ru)); Assert.NotEqual(k.NoteKey, Strings.T(k.NoteKey, Lang.En)); });
        // маски: как у Проводника
        var rnd = new Random(1102);
        string[] names = { "setup.exe", "Setup_2.ZIP", "a.msi", "my-portable-v2.zip", "readme.txt", "exe", "x.exe.txt", "app.msix", "portable.zip" };
        foreach (var n in names)
            foreach (var m in Junk.Known.Single(k => k.Id == "installers").FileMasks!)
            {
                var re = "^" + System.Text.RegularExpressions.Regex.Escape(m.ToLowerInvariant()).Replace("\\*", ".*") + "$";
                Assert.Equal(System.Text.RegularExpressions.Regex.IsMatch(n.ToLowerInvariant(), re), Junk.Match(n, m));
            }
        _ = rnd;
    }

    [Fact]
    public void Мусор_цели_удаления_только_подходящие_и_внутри_места()
    {
        var fs = new MemFs();
        fs.AddDir(@"C:\D");
        var now = new DateTime(2026, 12, 12);
        fs.Dirs[@"C:\D"].AddRange(new[]
        {
            new FsEntry("old-setup.exe", false, 100, now.AddDays(-60)), new FsEntry("new-setup.exe", false, 100, now.AddDays(-2)),
            new FsEntry("photo.jpg", false, 100, now.AddDays(-90)), new FsEntry("tool-portable.zip", false, 100, now.AddDays(-31)),
            new FsEntry("sub", true, 0, now.AddDays(-90)),
        });
        var inst = Junk.Known.Single(k => k.Id == "installers");
        var t = Junk.Targets(new JunkHit(inst, @"C:\D", 200, 2), fs, now.ToUniversalTime());
        Assert.Equal(new[] { @"C:\D\old-setup.exe", @"C:\D\tool-portable.zip" }, t);
        var temp = Junk.Known.Single(k => k.Id == "temp");
        var all = Junk.Targets(new JunkHit(temp, @"C:\D", 400, 4), fs, now);
        Assert.Equal(5, all.Count); // кеш - всё содержимое, сама папка остаётся
        Assert.All(all, p => Assert.True(Junk.IsInside(p, new[] { @"C:\D" })));
        fs.Denied.Add(@"C:\D");
        Assert.Empty(Junk.Targets(new JunkHit(temp, @"C:\D", 1, 1), fs, now));
    }

    [Fact]
    public void Удаление_только_в_Корзину_только_отмеченное_и_по_подтверждению()
    {
        var root = TempDir("junk");
        try
        {
            var temp = Path.Combine(root, "Temp");
            var down = Path.Combine(root, "Downloads");
            var keep = Path.Combine(root, "Keep");
            foreach (var d in new[] { temp, down, keep }) Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(temp, "a.tmp"), new byte[5000]);
            Directory.CreateDirectory(Path.Combine(temp, "cache"));
            File.WriteAllBytes(Path.Combine(temp, "cache", "b.bin"), new byte[3000]);
            var inst = Path.Combine(down, "old-setup.exe");
            File.WriteAllBytes(inst, new byte[7000]);
            File.SetLastWriteTimeUtc(inst, DateTime.UtcNow.AddDays(-90));
            File.WriteAllBytes(Path.Combine(keep, "mine.docx"), new byte[9000]);
            var bin = new FakeRecycler();
            var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with
            {
                Env = k => k switch { "TEMP" => temp, "USERPROFILE" => root, _ => null }, Recycler = bin, RecycleBinSize = () => (12345, 3),
            };
            var vm = WpfRunner.Invoke(() => new MainViewModel(services, PcInfo.Core.Settings.AppSettings.Default));
            try
            {
                var disk = vm.Disk;
                var s = WpfRunner.Invoke(() => disk.ScanJunkAsync());
                Assert.True(WpfRunner.WaitFor(() => s.IsCompleted));
                WpfRunner.Run(() =>
                {
                    Assert.Equal(3, disk.JunkRows.Count); // Temp, установщики, Корзина
                    var t = disk.JunkRows.Single(r => r.Junk!.Location.Id == "temp");
                    Assert.Equal(8000, t.Junk!.Bytes);
                    Assert.True(t.IsChecked && t.CanCheck);
                    var i = disk.JunkRows.Single(r => r.Junk!.Location.Id == "installers");
                    Assert.False(i.IsChecked); // «проверьте сами» - галочки нет
                    Assert.Equal(7000, i.Junk!.Bytes);
                    var rb = disk.JunkRows.Single(r => r.Junk!.Location.Id == "recycle");
                    Assert.False(rb.CanCheck); // Корзину не очищаем
                    Assert.Contains(Units.Bytes(8000, Loc.Instance.Lang), disk.RecycleText);
                });
                // отказ в подтверждении - ничего
                string? asked = null;
                disk.Confirm = q => { asked = q; return false; };
                var r0 = WpfRunner.Invoke(() => disk.RecycleAsync());
                Assert.True(WpfRunner.WaitFor(() => r0.IsCompleted));
                Assert.Equal(0, r0.Result);
                Assert.Empty(bin.Asked);
                Assert.Contains(Units.Bytes(8000, Loc.Instance.Lang), asked);
                // согласие - только содержимое Temp, в Корзину, установщик без галочки и чужая папка не трогаются
                disk.Confirm = _ => true;
                var r1 = WpfRunner.Invoke(() => disk.RecycleAsync());
                Assert.True(WpfRunner.WaitFor(() => r1.IsCompleted));
                Assert.Equal(2, r1.Result);
                Assert.Equal(new[] { Path.Combine(temp, "a.tmp"), Path.Combine(temp, "cache") }.OrderBy(x => x), bin.Asked.OrderBy(x => x));
                Assert.True(File.Exists(inst) && File.Exists(Path.Combine(keep, "mine.docx")));
                // отметили установщик - уходит только он (маска и возраст), папка Загрузок остаётся
                bin.Asked.Clear();
                WpfRunner.Run(() =>
                {
                    foreach (var row in disk.JunkRows) row.IsChecked = row.Junk!.Location.Id == "installers";
                });
                var r2 = WpfRunner.Invoke(() => disk.RecycleAsync());
                Assert.True(WpfRunner.WaitFor(() => r2.IsCompleted));
                Assert.Equal(new[] { inst }, bin.Asked);
            }
            finally { WpfRunner.Run(vm.Dispose); }
        }
        finally { Drop(root); }
    }

    [Fact]
    public void Недоступная_папка_не_роняет_скан_и_отмена_быстрая()
    {
        var fs = MemFs.Random(11, 4, 6);
        var deny = fs.Dirs.Keys.Where(k => k.Count(ch => ch == '\\') == 1).Take(3).ToList(); // не вложенные друг в друга
        Assert.NotEmpty(deny);
        foreach (var d in deny) fs.Denied.Add(d);
        var r = DiskScanner.Scan("R:", fs, null, CancellationToken.None, 3);
        Assert.Equal(deny.Count, r.DeniedDirs);
        Assert.All(r.Root.Descendants().Where(n => deny.Contains(n.Path)), n => { Assert.True(n.Denied); Assert.Equal(0, n.Size); });
        fs.Denied.Add("R:");
        var whole = DiskScanner.Scan("R:", fs, null, CancellationToken.None);
        Assert.True(whole.Root.Denied);
        Assert.Equal(1, whole.DeniedDirs);
        var missing = DiskScanner.Scan("Q:", fs, null, CancellationToken.None);
        Assert.True(missing.Root.Denied);
        // отмена: медленный обход (5 мс на папку, сотни папок) останавливается быстро
        var big = MemFs.Random(12, 6, 8);
        big.DelayMs = 5;
        using var cts = new CancellationTokenSource(80);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => DiskScanner.Scan("R:", big, null, cts.Token, 4));
        Assert.True(sw.ElapsedMilliseconds < 600, $"отмена шла {sw.ElapsedMilliseconds} мс");
        Assert.True(big.Listed < big.Dirs.Count, "обошёл всё, несмотря на отмену");
    }

    [Fact]
    public void Двадцать_сканов_без_роста_памяти_и_ход_скана()
    {
        var dir = TempDir("mem");
        try
        {
            for (var i = 0; i < 40; i++)
            {
                var sub = Path.Combine(dir, "s" + i % 8, "t" + i);
                Directory.CreateDirectory(sub);
                for (var j = 0; j < 25; j++) File.WriteAllBytes(Path.Combine(sub, $"f{j}.{(j % 3 == 0 ? "jpg" : "txt")}"), new byte[j * 13]);
            }
            var walker = new RealFileWalker();
            var reports = new List<ScanProgress>();
            var first = DiskScanner.Scan(dir, walker, new SyncProgress<ScanProgress>(reports.Add), CancellationToken.None);
            Assert.Equal(1000, first.Root.Files);
            Assert.Equal(Enumerable.Range(0, 1000).Sum(k => (long)(k % 25) * 13), first.Root.Size);
            Assert.Equal(first.Root.Files, reports[^1].Files); // последний отчёт - итог
            long Mem() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true); }
            for (var i = 0; i < 3; i++) DiskScanner.Scan(dir, walker, null, CancellationToken.None);
            var before = Mem();
            for (var i = 0; i < 20; i++) Assert.Equal(1000, DiskScanner.Scan(dir, walker, null, CancellationToken.None, 4).Root.Files);
            var grow = Mem() - before;
            Assert.True(grow < 1_000_000, $"память выросла на {grow} байт за 20 сканов");
        }
        finally { Drop(dir); }
    }

    private sealed class SyncProgress<T>(Action<T> a) : IProgress<T>
    {
        public void Report(T value) => a(value);
    }

    [Fact]
    public void Кеш_скана_туда_и_обратно_а_битый_не_роняет()
    {
        var r = DiskScanner.Scan("R:", MemFs.Random(21, 5, 6), null, CancellationToken.None);
        var when = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var ms = new MemoryStream();
        ScanCache.Save(r, when, ms);
        var bytes = ms.ToArray();
        var back = ScanCache.Load(new MemoryStream(bytes))!.Value;
        Assert.Equal(when, back.WhenUtc);
        Assert.Equal(r.Root.Path, back.Result.Root.Path);
        var a = r.Root.Descendants().Select(n => (n.Path, n.Size, n.Files, n.IsDir, n.Denied, n.LastWriteUtc)).ToList();
        var b = back.Result.Root.Descendants().Select(n => (n.Path, n.Size, n.Files, n.IsDir, n.Denied, n.LastWriteUtc)).ToList();
        Assert.Equal(a, b);
        var rnd = new Random(1103);
        for (var i = 0; i < 300; i++)
        {
            var cut = bytes.Take(rnd.Next(0, bytes.Length)).ToArray();
            if (rnd.NextDouble() < 0.5 && cut.Length > 8) cut[rnd.Next(4, cut.Length)] ^= (byte)rnd.Next(1, 256);
            var x = ScanCache.Load(new MemoryStream(cut)); // не падает: null или дерево
            if (x is { } ok) Assert.All(ok.Result.Root.Descendants().Where(n => n.IsDir), n => Assert.Equal(n.Children.Sum(c => c.Size), n.Size));
        }
        Assert.Null(ScanCache.Load(new MemoryStream(new byte[] { 9, 0, 0, 0 })));
        Assert.Matches("^scan-[0-9A-F]{16}\\.bin$", ScanCache.FileName(@"C:\Users\Somebody"));
        Assert.Equal(ScanCache.FileName(@"C:\X\"), ScanCache.FileName(@"c:\x"));
    }

    [Fact]
    public void Дубликаты_по_содержимому_а_не_по_имени_и_размеру()
    {
        var dir = TempDir("dup");
        try
        {
            var rnd = new Random(1104);
            byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }
            var big = Bytes(200_000, 1);
            var bigOtherTail = (byte[])big.Clone();
            bigOtherTail[^1] ^= 0xFF; // те же первые 64 КБ, другой конец
            Directory.CreateDirectory(Path.Combine(dir, "a"));
            Directory.CreateDirectory(Path.Combine(dir, "b"));
            File.WriteAllBytes(Path.Combine(dir, "a", "one.bin"), big);
            File.WriteAllBytes(Path.Combine(dir, "b", "copy.dat"), big);
            File.WriteAllBytes(Path.Combine(dir, "b", "copy2.dat"), big);
            File.WriteAllBytes(Path.Combine(dir, "a", "tail.bin"), bigOtherTail);
            File.WriteAllBytes(Path.Combine(dir, "a", "small1.txt"), Bytes(100, 2));
            File.WriteAllBytes(Path.Combine(dir, "b", "small2.txt"), Bytes(100, 2));
            File.WriteAllBytes(Path.Combine(dir, "a", "same-size.bin"), Bytes(200_000, 3));
            var tree = DiskScanner.Scan(dir, new RealFileWalker(), null, CancellationToken.None).Root;
            var groups = Duplicates.Find(tree, File.OpenRead, 1000, CancellationToken.None);
            var g = Assert.Single(groups);
            Assert.Equal(3, g.Paths.Count);
            Assert.Equal(400_000, g.Wasted);
            Assert.DoesNotContain(g.Paths, p => p.EndsWith("tail.bin") || p.EndsWith("same-size.bin"));
            var withSmall = Duplicates.Find(tree, File.OpenRead, 1, CancellationToken.None);
            Assert.Equal(2, withSmall.Count);
            Assert.True(withSmall[0].Wasted >= withSmall[1].Wasted);
            // занятый или пропавший файл - не дубликат, а не падение
            var gone = Duplicates.Find(tree, p => p.EndsWith("copy2.dat") ? throw new IOException("занят") : File.OpenRead(p), 1000, CancellationToken.None);
            Assert.Equal(2, Assert.Single(gone).Paths.Count);
            _ = rnd;
        }
        finally { Drop(dir); }
    }

    [Fact]
    public void Расширения_доли_и_экспорт()
    {
        var r = DiskScanner.Scan("R:", MemFs.Random(31, 4, 7), null, CancellationToken.None);
        var exts = ExtStats.Of(r.Root);
        Assert.Equal(1, exts.Sum(e => e.Share), 9);
        Assert.Equal(r.Root.Size, exts.Sum(e => e.Bytes));
        Assert.Equal(r.Root.Files, exts.Sum(e => e.Files));
        Assert.Equal(exts.Count, exts.Select(e => e.Ext).Distinct().Count()); // PNG и png - одно
        Assert.Equal("video", ExtStats.Category("MP4"));
        Assert.Equal("other", ExtStats.Category("weird"));
        Assert.Equal("gz", new DirNode("a.tar.gz", "x", false, null).Ext);
        Assert.Equal("", new DirNode(".gitignore", "x", false, null).Ext);
        Assert.Equal("", new DirNode("file.", "x", false, null).Ext);
        var csv = DiskExport.ToCsv(r.Root, 2);
        Assert.StartsWith("path,type,bytes,files,share\n", csv);
        var odd = new DirNode("R:", "R:", true, null);
        odd.Children.Add(new DirNode("a,\"b\".txt", "R:\\a,\"b\".txt", false, odd) { });
        Assert.Contains("\"R:\\a,\"\"b\"\".txt\"", DiskExport.ToCsv(odd, 1));
        var user = Environment.UserName;
        var root = new DirNode(@"C:\Users\" + user, @"C:\Users\" + user, true, null);
        var f = new DirNode("big.mp4", @"C:\Users\" + user + @"\big.mp4", false, root);
        root.Children.Add(f);
        typeof(DirNode).GetProperty("Size")!.SetValue(f, 5_000_000L);
        DiskScanner.Finish(root);
        var html = DiskExport.ToHtml(new ScanResult(root, 0, 1), ExtStats.Of(root), Array.Empty<JunkHit>(), Lang.Ru);
        Assert.Contains("big.mp4", html);
        if (user.Length >= 4) Assert.DoesNotContain(@"\Users\" + user, html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Страница_диска_скан_дерево_карта_и_читаемость()
    {
        var dir = TempDir("ui");
        try
        {
            foreach (var (sub, n, ext, size) in new[] { ("Video", 6, "mp4", 400_000), ("Photos", 30, "jpg", 40_000), ("Docs", 20, "pdf", 20_000), ("Code", 60, "cs", 3_000), ("Music", 12, "mp3", 90_000) })
            {
                Directory.CreateDirectory(Path.Combine(dir, sub));
                for (var i = 0; i < n; i++) File.WriteAllBytes(Path.Combine(dir, sub, $"{sub.ToLowerInvariant()}{i}.{ext}"), new byte[size + i * 97]);
            }
            var ui = WpfRunner.Invoke(() => new UiHarness());
            var problems = new List<string>();
            try
            {
                var disk = ui.Vm.Disk;
                WpfRunner.Run(() => { disk.UseFolder(dir); disk.Threads = 2; });
                var t = WpfRunner.Invoke(() => disk.ScanAsync());
                Assert.True(WpfRunner.WaitFor(() => t.IsCompleted) && t.Result);
                WpfRunner.Run(() =>
                {
                    Assert.True(disk.HasResult);
                    Assert.Equal(128, disk.Result!.Root.Files);
                    Assert.Equal(6, disk.Tree.Count); // корень раскрыт: он и 5 папок
                    var video = disk.Tree[1];
                    Assert.Equal("Video", video.Name); // крупнейшая первой
                    disk.Toggle(video);
                    Assert.Equal(12, disk.Tree.Count);
                    Assert.All(disk.Tree.Skip(2).Take(6), r => Assert.Equal(2, r.Depth));
                    disk.Toggle(video);
                    Assert.Equal(6, disk.Tree.Count);
                    disk.Pick(video);
                    Assert.Same(video.Node, disk.Selected);
                    disk.Zoom(video.Node);
                    Assert.Same(video.Node, disk.MapRoot);
                    disk.MapUpCommand.Execute(null);
                    Assert.Same(disk.Result.Root, disk.MapRoot);
                    Assert.Equal("video", disk.Exts[0].Category);
                    Assert.Equal(5, disk.Exts.Count);
                    Assert.Equal(30, disk.LargestFiles.Count);
                    Assert.StartsWith("video", disk.LargestFiles[0].A);
                    foreach (var theme in new[] { "EmeraldGlass", "Cotton", "Retro95", "TermAmber" })
                    {
                        ui.Vm.SetTheme(theme);
                        ui.RefreshResources();
                        foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                        {
                            var bmp = ui.Render(AppPage.Disk, w, h);
                            var map = (PcInfo.App.Controls.TreemapView)((FrameworkElement)ui.Window.FindName("DiskPage")).FindName("Map");
                            Assert.True(map.Tiles.Count > 100, $"плиток {map.Tiles.Count}");
                            problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"disk-{theme}-{w}x{h}"));
                            ViewChecks.Save(bmp, $"disk-{theme}-{w}x{h}");
                        }
                    }
                });
            }
            finally
            {
                WpfRunner.Run(() => { ui.Close(); ThemeService.Apply("EmeraldGlass"); });
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        }
        finally { Drop(dir); }
    }

    [Fact]
    public void Папка_больше_200_детей_строка_ещё_N()
    {
        var fs = new MemFs();
        fs.AddDir("R:");
        for (var i = 0; i < 250; i++) fs.Dirs["R:"].Add(new FsEntry($"f{i}.txt", false, 1000 + i, default));
        var r = DiskScanner.Scan("R:", fs, null, CancellationToken.None);
        var row = new DirRow(r.Root, 0, Lang.Ru);
        var kids = row.MakeChildren(Lang.Ru);
        Assert.Equal(DirRow.MaxChildren + 1, kids.Count);
        Assert.True(kids[^1].IsMore);
        Assert.Contains("50", kids[^1].Name);
        Assert.Equal(Enumerable.Range(0, 50).Sum(i => 1000L + i), r.Root.Children.Skip(200).Sum(c => c.Size));
        Assert.Contains(Units.Bytes(Enumerable.Range(0, 50).Sum(i => 1000L + i), Lang.Ru), kids[^1].Name);
    }
}

/// <summary>Этап 11, быстрый скан: разбор записей MFT на собранных байтах (настоящий том - только от администратора).</summary>
public class MftLaws
{
    private const int Rec = 1024, Sector = 512;

    private static byte[] Attr(uint type, byte[] value, string name = "")
    {
        var nameBytes = System.Text.Encoding.Unicode.GetBytes(name);
        var head = 24 + nameBytes.Length;
        var len = (head + value.Length + 7) & ~7;
        var a = new byte[len];
        BitConverter.GetBytes(type).CopyTo(a, 0);
        BitConverter.GetBytes(len).CopyTo(a, 4);
        a[9] = (byte)name.Length;
        BitConverter.GetBytes((ushort)24).CopyTo(a, 10);
        BitConverter.GetBytes(value.Length).CopyTo(a, 16);
        BitConverter.GetBytes((ushort)head).CopyTo(a, 20);
        nameBytes.CopyTo(a, 24);
        value.CopyTo(a, head);
        return a;
    }

    private static byte[] NonResidentData(long realSize, byte[] runs, long startVcn = 0)
    {
        var len = (64 + runs.Length + 7) & ~7;
        var a = new byte[len];
        BitConverter.GetBytes(0x80u).CopyTo(a, 0);
        BitConverter.GetBytes(len).CopyTo(a, 4);
        a[8] = 1;
        BitConverter.GetBytes(startVcn).CopyTo(a, 16);
        BitConverter.GetBytes((ushort)64).CopyTo(a, 32);
        BitConverter.GetBytes(realSize).CopyTo(a, 48);
        runs.CopyTo(a, 64);
        return a;
    }

    private static byte[] FileName(long parent, string name, byte ns)
    {
        var v = new byte[66 + name.Length * 2];
        BitConverter.GetBytes((ulong)parent | (1UL << 48)).CopyTo(v, 0); // номер последовательности в старших байтах - отбрасывается
        v[64] = (byte)name.Length;
        v[65] = ns;
        System.Text.Encoding.Unicode.GetBytes(name).CopyTo(v, 66);
        return Attr(0x30, v);
    }

    private static byte[] StdInfo(DateTime when)
    {
        var v = new byte[72];
        BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(v, 8);
        return Attr(0x10, v);
    }

    /// <summary>Собрать запись FILE с исправлениями секторов (как на диске).</summary>
    public static byte[] Record(bool inUse, bool dir, long baseRef, params byte[][] attrs)
    {
        var r = new byte[Rec];
        "FILE"u8.CopyTo(r);
        BitConverter.GetBytes((ushort)48).CopyTo(r, 4);
        BitConverter.GetBytes((ushort)(Rec / Sector + 1)).CopyTo(r, 6);
        BitConverter.GetBytes((ushort)56).CopyTo(r, 20);
        BitConverter.GetBytes((ushort)((inUse ? 1 : 0) | (dir ? 2 : 0))).CopyTo(r, 22);
        BitConverter.GetBytes((ulong)baseRef).CopyTo(r, 32);
        var off = 56;
        foreach (var a in attrs) { a.CopyTo(r, off); off += a.Length; }
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(r, off);
        const ushort usn = 0x4A2B;
        BitConverter.GetBytes(usn).CopyTo(r, 48);
        for (var i = 1; i <= Rec / Sector; i++)
        {
            var end = i * Sector - 2;
            r[48 + i * 2] = r[end];
            r[49 + i * 2] = r[end + 1];
            BitConverter.GetBytes(usn).CopyTo(r, end);
        }
        return r;
    }

    private static MftRecord ParseOk(byte[] r, long idx)
    {
        Assert.True(MftParser.ApplyFixups(r, Sector));
        return MftParser.Parse(r, idx)!;
    }

    private static byte[] EncodeRuns(IEnumerable<(long Len, long? Lcn)> runs)
    {
        var o = new List<byte>();
        long prev = 0;
        static byte[] Bytes(long v, bool signed)
        {
            var b = BitConverter.GetBytes(v).ToList();
            while (b.Count > 1 && (signed ? (b[^1] == 0 && (b[^2] & 0x80) == 0) || (b[^1] == 0xFF && (b[^2] & 0x80) != 0) : b[^1] == 0)) b.RemoveAt(b.Count - 1);
            return b.ToArray();
        }
        foreach (var (len, lcn) in runs)
        {
            var l = Bytes(len, false);
            var d = lcn is { } x ? Bytes(x - prev, true) : Array.Empty<byte>();
            if (lcn is { } y) prev = y;
            o.Add((byte)(l.Length | (d.Length << 4)));
            o.AddRange(l);
            o.AddRange(d);
        }
        o.Add(0);
        return o.ToArray();
    }

    [Fact]
    public void Запись_MFT_имя_родитель_размер_и_исправления_секторов()
    {
        var when = new DateTime(2026, 11, 3, 9, 30, 0, DateTimeKind.Utc);
        var raw = Record(true, false, 0, StdInfo(when), FileName(5, "PROGRA~1.MP4", 2), FileName(5, "Отпуск 2026.mp4", 1), NonResidentData(5_000_000_123, EncodeRuns(new (long, long?)[] { (10, 1000) })));
        var r = ParseOk(raw, 42);
        Assert.True(r.InUse);
        Assert.False(r.IsDir);
        Assert.Equal(5_000_000_123, r.DataSize);
        Assert.Equal(when, r.LastWriteUtc);
        Assert.Equal(new[] { 5L, 5L }, r.Names.Select(n => n.Parent));
        Assert.Equal("Отпуск 2026.mp4", r.Names[1].Name);
        var small = ParseOk(Record(true, false, 0, FileName(5, "a.txt", 3), Attr(0x80, new byte[123])), 43);
        Assert.Equal(123, small.DataSize);
        var stream = ParseOk(Record(true, false, 0, FileName(5, "b.txt", 3), Attr(0x80, new byte[9], "Zone.Identifier")), 44);
        Assert.Null(stream.DataSize); // именованный поток - не размер файла
        // сектор недописан - исправления не сходятся
        var torn = Record(true, false, 0, FileName(5, "c.txt", 3));
        torn[Sector - 1] ^= 0x55;
        Assert.False(MftParser.ApplyFixups(torn, Sector));
        Assert.Null(MftParser.Parse(new byte[Rec], 1));
        // битые записи не роняют разбор
        var rnd = new Random(1105);
        for (var i = 0; i < 2000; i++)
        {
            var b = Record(true, rnd.Next(2) == 0, 0, StdInfo(when), FileName(rnd.Next(100), "x" + i, 1), Attr(0x80, new byte[rnd.Next(200)]));
            for (var k = 0; k < rnd.Next(1, 8); k++) b[rnd.Next(56, Rec)] = (byte)rnd.Next(256);
            if (MftParser.ApplyFixups(b, Sector)) _ = MftParser.Parse(b, i);
        }
    }

    [Fact]
    public void Отрезки_данных_туда_и_обратно()
    {
        var rnd = new Random(1106);
        for (var k = 0; k < 500; k++)
        {
            var runs = new List<(long, long?)>();
            long lcn = rnd.Next(1, 1 << 20);
            for (var i = 0; i < rnd.Next(1, 12); i++)
            {
                var len = (long)rnd.Next(1, int.MaxValue) >> rnd.Next(0, 30);
                if (rnd.NextDouble() < 0.15) { runs.Add((Math.Max(1, len), null)); continue; }
                lcn = Math.Max(0, lcn + (long)(rnd.NextDouble() * 2e9 - 1e9));
                runs.Add((Math.Max(1, len), lcn));
            }
            var back = MftParser.Runs(EncodeRuns(runs));
            Assert.Equal(runs.Select(r => new DataRun(r.Item1, r.Item2)), back);
        }
        var rec = Record(true, false, 0, FileName(5, "$MFT", 3), NonResidentData(1 << 20, EncodeRuns(new (long, long?)[] { (256, 786432), (64, 10) })));
        Assert.True(MftParser.ApplyFixups(rec, Sector));
        Assert.Equal(new[] { new DataRun(256, 786432), new DataRun(64, 10) }, MftParser.DataRuns(rec));
    }

    [Fact]
    public void Дерево_из_MFT_ссылки_один_раз_удалённые_и_сироты_не_входят()
    {
        var when = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var recs = new List<MftRecord>
        {
            new(5, true, true, 0, new[] { new MftName(5, ".", 3) }, null, when),
            new(30, true, true, 0, new[] { new MftName(5, "Games", 1), new MftName(5, "GAMES~1", 2) }, null, when),
            new(31, true, false, 0, new[] { new MftName(30, "big.pak", 3) }, 7_000_000, when),
            new(32, true, false, 0, new[] { new MftName(30, "link-a.dll", 1), new MftName(5, "link-b.dll", 1) }, 1000, when), // жёсткая ссылка
            new(33, false, false, 0, new[] { new MftName(30, "deleted.tmp", 1) }, 999_999, when),
            new(34, true, false, 0, new[] { new MftName(777, "orphan.bin", 1) }, 5, when),
            new(35, true, false, 0, new[] { new MftName(5, "huge.vhdx", 1) }, null, when),
            new(36, true, false, 35, Array.Empty<MftName>(), 2_000_000_000, when), // продолжение записи 35: размер там
            new(37, true, false, 0, new[] { new MftName(37, "self.bin", 1) }, 3, when),
            new(38, true, false, 0, new[] { new MftName(31, "inside-file.bin", 1) }, 3, when), // родитель - файл
        };
        var root = MftParser.Build(recs, @"X:\");
        Assert.Equal(new[] { "huge.vhdx", "Games" }, root.Children.Select(c => c.Name));
        var games = root.Children[1];
        Assert.Equal(new[] { "big.pak", "link-a.dll" }, games.Children.Select(c => c.Name));
        Assert.Equal(2_007_001_000, root.Size);
        Assert.Equal(3, root.Files);
        Assert.Equal(@"X:\Games\big.pak", games.Children[0].Path);
        Assert.All(root.Descendants().Where(n => n.IsDir), n => Assert.Equal(n.Children.Sum(c => c.Size), n.Size));
    }
}
