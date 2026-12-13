using System.Diagnostics;
using System.Windows;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.DiskUsage;
using PcInfo.Core.Search;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 14, живой источник и страница «Поиск файлов»: индекс своей временной папки совпадает с простым обходом (исключения
/// не входят), живые изменения (наблюдатель) видны за &lt;= 1 с, случайные изменения через IndexUpdater не расходятся с
/// пересборкой, индекс и настройки переживают перезапуск, выгрузка, миллион записей - замер, страница и её вид.
/// Только свои временные папки; диски человека не трогаются.
/// </summary>
[Collection("wpf")]
public class Stage14bLaws
{
    private static readonly DateTime Now = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Local);

    private sealed class Temp : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "pcinfo-find-" + Guid.NewGuid().ToString("N")[..8]);
        public Temp() => Directory.CreateDirectory(Dir);
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>Случайное дерево на диске: папки, файлы разных размеров, скрытые.</summary>
    private static void Grow(string root, int seed, int n)
    {
        var rnd = new Random(seed);
        var dirs = new List<string> { root };
        string[] words = { "report", "photo", "отчёт", "data", "Café", "main" };
        string[] exts = { ".txt", ".jpg", ".mp3", ".zip", "", ".pdf" };
        for (var i = 0; i < n; i++)
        {
            var parent = dirs[rnd.Next(dirs.Count)];
            var name = words[rnd.Next(words.Length)] + "-" + i;
            if (rnd.Next(5) == 0)
            {
                var d = Path.Combine(parent, name);
                Directory.CreateDirectory(d);
                dirs.Add(d);
            }
            else
            {
                var f = Path.Combine(parent, name + exts[rnd.Next(exts.Length)]);
                File.WriteAllBytes(f, new byte[rnd.Next(0, 3000)]);
                if (rnd.Next(7) == 0) File.SetAttributes(f, FileAttributes.Hidden);
            }
        }
    }

    private static HashSet<string> Paths(FileIndex idx) =>
        Enumerable.Range(0, idx.Capacity).Where(i => !idx.IsDeleted(i)).Select(idx.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Индекс_папки_совпадает_с_простым_обходом_и_исключения_не_входят()
    {
        using var t = new Temp();
        Grow(t.Dir, 1411, 400);
        var skip = Directory.GetDirectories(t.Dir).First();
        var (idx, denied) = IndexBuilder.Build(new[] { t.Dir }, new RealEntryWalker(), null, new[] { skip }, null, default, threads: 3);
        Assert.Equal(0, denied);
        var expect = Directory.EnumerateFileSystemEntries(t.Dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Where(p => !IndexBuilder.Excluded(p, new[] { skip })).Append(t.Dir).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(expect.SetEquals(Paths(idx)), $"лишние: {string.Join(", ", Paths(idx).Except(expect).Take(3))}; нет: {string.Join(", ", expect.Except(Paths(idx)).Take(3))}");
        Assert.DoesNotContain(Paths(idx), p => p.StartsWith(skip, StringComparison.OrdinalIgnoreCase));
        // размеры, папки и скрытые - как на диске
        foreach (var f in Directory.EnumerateFiles(t.Dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Where(p => !IndexBuilder.Excluded(p, new[] { skip })).Take(60))
        {
            var i = idx.FindPath(f);
            Assert.True(i >= 0, f);
            Assert.Equal(new FileInfo(f).Length, idx.Size(i));
            Assert.Equal((File.GetAttributes(f) & FileAttributes.Hidden) != 0, (idx.Attributes(i) & FileAttributes.Hidden) != 0);
        }
        Assert.Equal(expect.Count(Directory.Exists), idx.Folders);
        // нет такой папки - пропуск, а не падение; корень диска с MFT-деревом - через fast
        var (none, d2) = IndexBuilder.Build(new[] { Path.Combine(t.Dir, "нет такой") }, new RealEntryWalker(), null, Array.Empty<string>(), null, default);
        Assert.Equal(1, d2);
        Assert.Equal(0, none.Count);
        var tree = new DirNode(@"Q:\", @"Q:\", true, null);
        var sub = new DirNode("Docs", @"Q:\Docs", true, tree);
        tree.Children.Add(sub);
        sub.Children.Add(new DirNode("a.txt", @"Q:\Docs\a.txt", false, sub));
        var skipDir = new DirNode("$Recycle.Bin", @"Q:\$Recycle.Bin", true, tree);
        tree.Children.Add(skipDir);
        skipDir.Children.Add(new DirNode("x.txt", @"Q:\$Recycle.Bin\x.txt", false, skipDir));
        var (q, _) = IndexBuilder.Build(new[] { "Q:" }, new RealEntryWalker(), r => r == @"Q:\" ? tree : null, SearchSettings.Default.ExcludeFor(new[] { @"Q:\" }), null, default);
        Assert.Equal(new[] { @"Q:\", @"Q:\Docs", @"Q:\Docs\a.txt" }.ToHashSet(), Paths(q));
    }

    /// <summary>Поддельная файловая система в памяти: пути -> записи (для случайных изменений против пересборки).</summary>
    private sealed class MemWalker : IEntryWalker
    {
        public readonly Dictionary<string, IndexEntry> Items = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<IndexEntry> List(string dir)
        {
            var d = dir.TrimEnd('\\');
            if (!Items.TryGetValue(d, out var me) && d.Length > 2) throw new DirectoryNotFoundException(d);
            return Items.Where(kv => IndexUpdater.Parent(kv.Key).TrimEnd('\\').Equals(d, StringComparison.OrdinalIgnoreCase) && kv.Key.Length > d.Length).Select(kv => kv.Value).ToList();
        }

        public IndexEntry? Stat(string path) => Items.TryGetValue(path.TrimEnd('\\'), out var e) ? e : null;
    }

    [Fact]
    public void Случайные_живые_изменения_не_расходятся_с_пересборкой()
    {
        var rnd = new Random(1412);
        var fs = new MemWalker();
        var t = Now.ToUniversalTime();
        IndexEntry E(string name, bool dir, long size = 0) => new(name, dir, size, t.AddMinutes(rnd.Next(1000)), t, t, dir ? FileAttributes.Directory : FileAttributes.Archive);
        const string root = @"M:\root";
        fs.Items[root] = E("root", true);
        var exclude = new[] { @"M:\root\skip" };
        for (var i = 0; i < 150; i++)
        {
            var dirs = fs.Items.Where(kv => kv.Value.IsDir).Select(kv => kv.Key).ToList();
            var p = dirs[rnd.Next(dirs.Count)];
            var dir = rnd.Next(4) == 0;
            var name = (dir ? "d" : "f") + i + (dir ? "" : ".txt");
            fs.Items[p + "\\" + name] = E(name, dir, rnd.Next(5000));
        }
        fs.Items[@"M:\root\skip"] = E("skip", true);
        var (idx, _) = IndexBuilder.Build(new[] { root }, fs, null, exclude, null, default);
        for (var step = 0; step < 400; step++)
        {
            var keys = fs.Items.Keys.Where(k => k != root).ToList();
            var dirs = fs.Items.Where(kv => kv.Value.IsDir).Select(kv => kv.Key).ToList();
            FsChange c;
            switch (rnd.Next(5))
            {
                case 0: // создать файл или папку
                {
                    var p = dirs[rnd.Next(dirs.Count)];
                    var dir = rnd.Next(3) == 0;
                    var name = "n" + step + (dir ? "" : ".dat");
                    fs.Items[p + "\\" + name] = E(name, dir, step);
                    c = new FsChange(ChangeKind.Created, p + "\\" + name);
                    break;
                }
                case 1 when keys.Count > 5: // удалить (папку - со всем внутри)
                {
                    var k = keys[rnd.Next(keys.Count)];
                    foreach (var x in fs.Items.Keys.Where(x => x.Equals(k, StringComparison.OrdinalIgnoreCase) || x.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)).ToList()) fs.Items.Remove(x);
                    c = new FsChange(ChangeKind.Deleted, k);
                    break;
                }
                case 2 when keys.Count > 0: // изменить размер
                {
                    var k = keys[rnd.Next(keys.Count)];
                    fs.Items[k] = fs.Items[k] with { Size = rnd.Next(100000), ModifiedUtc = t.AddMinutes(rnd.Next(5000)) };
                    c = new FsChange(ChangeKind.Changed, k);
                    break;
                }
                case 3 when keys.Count > 0: // переименовать или перенести (папку - вместе с содержимым)
                {
                    var k = keys[rnd.Next(keys.Count)];
                    var target = rnd.Next(2) == 0 ? IndexUpdater.Parent(k) : dirs[rnd.Next(dirs.Count)];
                    if (target.Equals(k, StringComparison.OrdinalIgnoreCase) || target.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = "r" + step + (fs.Items[k].IsDir ? "" : ".bin");
                    var nk = target.TrimEnd('\\') + "\\" + name;
                    foreach (var x in fs.Items.Keys.Where(x => x.Equals(k, StringComparison.OrdinalIgnoreCase) || x.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        var v = fs.Items[x];
                        fs.Items.Remove(x);
                        fs.Items[nk + x[k.Length..]] = x.Length == k.Length ? v with { Name = name } : v;
                    }
                    c = new FsChange(ChangeKind.Renamed, nk, k);
                    break;
                }
                default: // событие о чужом пути - мимо
                    c = new FsChange(ChangeKind.Created, @"Z:\other\x.txt");
                    break;
            }
            IndexUpdater.Apply(idx, c, fs, exclude);
            if (step % 40 == 39)
            {
                var (fresh, _) = IndexBuilder.Build(new[] { root }, fs, null, exclude, null, default);
                Assert.True(Paths(fresh).SetEquals(Paths(idx)), $"шаг {step}: лишние {string.Join(", ", Paths(idx).Except(Paths(fresh)).Take(3))}; нет {string.Join(", ", Paths(fresh).Except(Paths(idx)).Take(3))}");
                foreach (var p in Paths(fresh)) Assert.Equal(fresh.Size(fresh.FindPath(p)), idx.Size(idx.FindPath(p)));
                // порядки после изменений совпадают с сортировкой заново
                foreach (var s in Enum.GetValues<SearchSort>())
                {
                    var got = SearchEngine.Run(idx, new QAnd(Array.Empty<QNode>()), s, false, Now);
                    var expect = got.OrderBy(i => i, Comparer<int>.Create((a, b) => Cmp(idx, s, a, b))).ToList();
                    Assert.Equal(expect, got);
                }
            }
        }
    }

    private static int Cmp(FileIndex idx, SearchSort s, int a, int b)
    {
        var c = s switch
        {
            SearchSort.Name => string.CompareOrdinal(idx.Lower(a), idx.Lower(b)),
            SearchSort.Size => idx.Size(a).CompareTo(idx.Size(b)),
            SearchSort.Modified => idx.Modified(a).CompareTo(idx.Modified(b)),
            SearchSort.Created => idx.Created(a).CompareTo(idx.Created(b)),
            _ => string.Compare(idx.Path(a), idx.Path(b), StringComparison.OrdinalIgnoreCase),
        };
        return c != 0 ? c : a.CompareTo(b);
    }

    [Fact]
    [Trait("Kind", "Perf")]
    public void Изменения_файлов_видны_в_поиске_за_секунду()
    {
        using var t = new Temp();
        Grow(t.Dir, 1413, 60);
        var (idx, _) = IndexBuilder.Build(new[] { t.Dir }, new RealEntryWalker(), null, Array.Empty<string>(), null, default);
        using var w = new IndexWatcher(idx, new[] { t.Dir }, new RealEntryWalker(), Array.Empty<string>(), periodMs: 50);
        Assert.Equal(1, w.Watching);
        bool Seen(string q, int expect, out long ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1000)
            {
                if (SearchEngine.Run(idx, QueryParser.Parse(q), SearchSort.Name, false, Now).Count == expect) { ms = sw.ElapsedMilliseconds; return true; }
                Thread.Sleep(20);
            }
            ms = sw.ElapsedMilliseconds;
            return false;
        }
        var f = Path.Combine(t.Dir, "zzfresh-file.txt");
        File.WriteAllText(f, "x");
        Assert.True(Seen("zzfresh-file", 1, out var ms1), $"создание не видно за {ms1} мс");
        File.Move(f, Path.Combine(t.Dir, "zzrenamed.txt"));
        Assert.True(Seen("zzrenamed", 1, out var ms2) && Seen("zzfresh-file", 0, out _), $"переименование не видно за {ms2} мс");
        var sub = Path.Combine(t.Dir, "zzdir");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "zzinner.txt"), "y");
        Assert.True(Seen("zzinner", 1, out var ms3), $"файл в новой папке не виден за {ms3} мс");
        File.WriteAllBytes(Path.Combine(sub, "zzinner.txt"), new byte[777]);
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1000 && idx.Size(idx.FindPath(Path.Combine(sub, "zzinner.txt"))) != 777) Thread.Sleep(20);
        Assert.Equal(777, idx.Size(idx.FindPath(Path.Combine(sub, "zzinner.txt"))));
        File.Delete(Path.Combine(t.Dir, "zzrenamed.txt"));
        Directory.Delete(sub, true);
        Assert.True(Seen("zz", 0, out var ms4), $"удаление не видно за {ms4} мс");
        // склейка пачки: подряд «изменён» одного пути - одно событие
        var batch = new[] { new FsChange(ChangeKind.Changed, "a"), new FsChange(ChangeKind.Changed, "A"), new FsChange(ChangeKind.Created, "b"), new FsChange(ChangeKind.Changed, "a") };
        Assert.Equal(3, IndexWatcher.Coalesce(batch).Count);
    }

    [Fact]
    public void Индекс_и_настройки_переживают_перезапуск_битое_не_роняет()
    {
        using var t = new Temp();
        var idx = DemoSearch.Index();
        var file = Path.Combine(t.Dir, "idx", "index.bin");
        IndexStore.Save(idx, file);
        Assert.False(File.Exists(file + ".tmp"));
        var back = IndexStore.Load(file)!;
        Assert.True(Paths(idx).SetEquals(Paths(back)));
        Assert.Equal(idx.BuiltUtc, back.BuiltUtc);
        foreach (var s in Enum.GetValues<SearchSort>())
            Assert.Equal(SearchEngine.Run(idx, QueryParser.Parse("report"), s, true, Now).Select(idx.Path), SearchEngine.Run(back, QueryParser.Parse("report"), s, true, Now).Select(back.Path));
        File.WriteAllBytes(file, new byte[] { 0x50, 0x49, 0x44, 0x58, 9, 9 });
        Assert.Null(IndexStore.Load(file));
        Assert.Null(IndexStore.Load(Path.Combine(t.Dir, "нет.bin")));
        // настройки: туда и обратно на случайных, история и закладки по правилам, мусор - по умолчанию
        var rnd = new Random(1414);
        for (var k = 0; k < 200; k++)
        {
            var s = new SearchSettings(new[] { @"C:\", @"D:\Data" }.Take(rnd.Next(3)).ToList(), new[] { @"?:\$Recycle.Bin", @"C:\Temp" }.Take(rnd.Next(3)).ToList(),
                rnd.Next(2) == 0, rnd.Next(2) == 0, rnd.Next(2) == 0, SearchSettings.RescanChoices[rnd.Next(4)]);
            for (var h = 0; h < rnd.Next(40); h++) s = s.Remember("q" + rnd.Next(50));
            s = s.AddBookmark("b" + rnd.Next(3), "ext:pdf size:>1mb");
            var r = SearchSettings.Parse(s.Format());
            Assert.Equal(s.Format(), r.Format());
            Assert.True(r.History.Count <= SearchSettings.HistoryMax);
            Assert.Equal(r.History.Count, r.History.Distinct().Count());
        }
        var hist = SearchSettings.Default.Remember("a").Remember("b").Remember("a").Remember("  ");
        Assert.Equal(new[] { "a", "b" }, hist.History);
        Assert.Equal(new[] { @"C:\$Recycle.Bin", @"D:\$Recycle.Bin", @"C:\System Volume Information", @"D:\System Volume Information" },
            SearchSettings.Default.ExcludeFor(new[] { @"C:\", @"d:\x" }));
        Assert.Equal(SearchSettings.Default.Format(), SearchSettings.Parse("мусор\n=\nroot=zz\nrescan=7\n\0").Format());
        Assert.Single(SearchSettings.Default.AddBookmark("x", "1").AddBookmark("X", "2").Bookmarks);
        Assert.Empty(SearchSettings.Default.AddBookmark("x", "1").RemoveBookmark("X").Bookmarks);
    }

    [Fact]
    public void Выгрузка_CSV_TXT_EFU()
    {
        var idx = DemoSearch.Index();
        var rows = SearchEngine.Run(idx, QueryParser.Parse("report"), SearchSort.Path, false, Now);
        var csv = SearchExport.Csv(idx, rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(rows.Count + 1, csv.Length);
        Assert.StartsWith("Name,Path,Size", csv[0]);
        var txt = SearchExport.Txt(idx, rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(rows.Select(idx.Path), txt);
        var efu = SearchExport.Efu(idx, rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(rows.Count + 1, efu.Length);
        var first = efu[1].Split(',');
        Assert.Equal(idx.Modified(rows[0]).ToFileTimeUtc().ToString(), first[2]);
        // запятая и кавычка в имени - в кавычках
        var odd = new FileIndex();
        var r = odd.Add(-1, new IndexEntry(@"C:\", true, 0, DemoSearch.T0, DemoSearch.T0, DemoSearch.T0, FileAttributes.Directory));
        var i = odd.Add(r, new IndexEntry("a,\"b\".txt", false, 5, DemoSearch.T0, DemoSearch.T0, DemoSearch.T0, FileAttributes.ReadOnly | FileAttributes.Hidden));
        Assert.StartsWith("\"a,\"\"b\"\".txt\",C:\\,5,", SearchExport.Csv(odd, new[] { i }).Split("\r\n")[1]);
        Assert.Equal("RH", SearchExport.Attr(odd.Attributes(i)));
        Assert.Equal("", SearchExport.Folder(odd, r));
    }

    [Fact]
    [Trait("Kind", "Perf")]
    public void Миллион_записей_поиск_на_каждую_букву_быстро()
    {
        var idx = new FileIndex();
        var t = DemoSearch.T0;
        var rnd = new Random(1415);
        var root = idx.Add(-1, new IndexEntry(@"C:\", true, 0, t, t, t, FileAttributes.Directory));
        var dirs = new List<int> { root };
        string[] w = { "report", "photo", "data", "readme", "setup", "music", "video", "invoice", "backup", "notes" };
        for (var k = 0; k < 1_000_000; k++)
        {
            var dir = k % 20 == 0;
            var name = w[rnd.Next(w.Length)] + "_" + k.ToString("x") + (dir ? "" : ".dat");
            var i = idx.Add(dirs[rnd.Next(dirs.Count)], new IndexEntry(name, dir, rnd.Next(1 << 20), t.AddMinutes(-k), t, t, dir ? FileAttributes.Directory : 0));
            if (dir) dirs.Add(i);
        }
        idx.BuildOrders();
        var times = new List<double>();
        foreach (var typed in new[] { "r", "re", "rep", "repo", "repor", "report", "report_1", "ext:dat", "size:>500kb", "!photo" })
        {
            var sw = Stopwatch.StartNew();
            var res = SearchEngine.Run(idx, QueryParser.Parse(typed), SearchSort.Name, false, Now);
            times.Add(sw.Elapsed.TotalMilliseconds);
            Assert.NotEmpty(res);
        }
        // первый замер на этом ПК (Ryzen 7 5700X, 12.12): медиана ~20 мс; порог задания - 50 мс на ввод, худший ввод - 150 мс
        var med = times.OrderBy(x => x).ElementAt(times.Count / 2);
        Assert.True(med < 50, $"медиана {med:0} мс: {string.Join(", ", times.Select(x => x.ToString("0")))}");
        Assert.True(times.Max() < 150, $"худший {times.Max():0} мс");
    }

    // ---- страница ----

    private static (SearchViewModel Vm, FakeRecycler Bin, List<string> Opened) Vm(string dir, string searchDir)
    {
        var bin = new FakeRecycler();
        var opened = new List<string>();
        var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with
        {
            SearchDir = searchDir, Recycler = bin, Drives = () => new[] { dir },
            ShellOpen = p => { opened.Add("open " + p); return true; }, ShellSelect = p => { opened.Add("select " + p); return true; },
        };
        return (new SearchViewModel(services) { Now = () => Now }, bin, opened);
    }

    [Fact]
    public void Страница_строит_ищет_сортирует_открывает_и_помнит()
    {
        using var t = new Temp();
        var data = Path.Combine(t.Dir, "data");
        Directory.CreateDirectory(data);
        Grow(data, 1416, 120);
        File.WriteAllText(Path.Combine(data, "zz-notes.txt"), "первая строка\nвторая");
        var hidden = Path.Combine(data, "zz-hidden.txt");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var store = Path.Combine(t.Dir, "store");
        var (vm, bin, opened) = Vm(data, store);
        vm.Activate();
        Assert.False(vm.HasIndex);
        Assert.Contains(data.TrimEnd('\\'), vm.EmptyText);
        vm.BuildNow();
        Assert.True(vm.HasIndex);
        Assert.Contains((vm.Index!.Count - vm.Index.Folders).ToString(), vm.IndexInfo);
        // поиск по вводу и быстрые фильтры
        vm.Query = "zz-";
        Assert.Equal(2, vm.Results.Count);
        vm.ShowHidden = false;
        Assert.Equal(1, vm.Results.Count);
        vm.ShowHidden = true;
        vm.SelectFilter(vm.FilterOptions.Single(f => f.Key == "Folders"));
        Assert.Equal(0, vm.Results.Count);
        Assert.True(vm.NoResults);
        vm.SelectFilter(vm.FilterOptions.Single(f => f.Key == "All"));
        vm.Query = "";
        var all = vm.Results.Count;
        Assert.Equal(Directory.EnumerateFileSystemEntries(data, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Count() + 1, all);
        Assert.Contains("мс", vm.Status + " ms");
        // сортировка по колонке: размер - сначала крупные, повторно - наоборот
        vm.SortColumn(SearchSort.Size);
        Assert.True(vm.Descending);
        var sizes = vm.Results.Ids.Select(vm.Index!.Size).ToList();
        Assert.Equal(sizes.OrderByDescending(x => x), sizes);
        Assert.Equal("\uE70D", vm.Headers[2].Arrow);
        vm.SortColumn(SearchSort.Size);
        Assert.False(vm.Descending);
        vm.SortColumn(SearchSort.Name);
        // выбор - подробности и начало текста; открыть, папка
        vm.Query = "zz-notes";
        vm.Pick((SearchRowVm)vm.Results[0]!);
        Assert.Contains("zz-notes.txt", vm.Details);
        Assert.StartsWith("первая строка", vm.Preview);
        Assert.Equal("zz-notes", ((SearchRowVm)vm.Results[0]!).Match);
        vm.Open();
        vm.OpenFolder();
        Assert.Equal(new[] { "open " + Path.Combine(data, "zz-notes.txt"), "select " + Path.Combine(data, "zz-notes.txt") }, opened);
        // Корзина: только после «Да», запись уходит из результатов
        vm.Confirm = _ => false;
        Assert.False(vm.Recycle());
        Assert.Empty(bin.Asked);
        vm.Confirm = _ => true;
        Assert.True(vm.Recycle());
        Assert.Equal(new[] { Path.Combine(data, "zz-notes.txt") }, bin.Asked);
        Assert.Equal(0, vm.Results.Count);
        // история, закладки, выгрузка
        vm.Query = "report";
        vm.Remember();
        vm.Query = "photo";
        vm.Remember();
        Assert.Equal(new[] { "photo", "report" }, vm.History);
        vm.SelectFilter(vm.FilterOptions.Single(f => f.Key == "Images"));
        vm.AddBookmark();
        Assert.Contains(vm.Bookmarks, b => b.Query.StartsWith("photo ext:jpg", StringComparison.Ordinal));
        vm.ApplyBookmark(vm.Bookmarks[0]);
        Assert.Equal(QuickFilter.All, vm.Filter);
        Assert.All(vm.Results.Ids, i => Assert.EndsWith(".jpg", vm.Index!.Name(i), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(vm.Results.Count + 1, vm.ExportCsv().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(vm.Results.Count, vm.ExportTxt().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.StartsWith("Filename", vm.ExportEfu());
        var built = vm.Index!.BuiltUtc;
        vm.Dispose();
        // перезапуск: индекс с диска (тот же, без пересборки), настройки и история на месте
        var (vm2, _, _) = Vm(data, store);
        vm2.AutoIndex = false;
        vm2.Activate();
        Assert.True(vm2.HasIndex);
        Assert.Equal(built, vm2.Index!.BuiltUtc);
        Assert.Equal(new[] { "photo", "report" }, vm2.History);
        Assert.Single(vm2.Bookmarks);
        vm2.Query = "zz-notes";
        Assert.Equal(0, vm2.Results.Count); // ушло в Корзину до сохранения - индекс сохранён без него
        vm2.Dispose();
    }

    [Fact]
    public void Страница_ловит_изменения_и_не_течёт_за_20_открытий()
    {
        using var t = new Temp();
        var data = Path.Combine(t.Dir, "d");
        Directory.CreateDirectory(data);
        Grow(data, 1417, 30);
        var store = Path.Combine(t.Dir, "s");
        long Handles() { using var p = Process.GetCurrentProcess(); p.Refresh(); return p.HandleCount; }
        var (first, _, _) = Vm(data, store);
        var services = first.Services with { SearchWatch = true };
        first.Dispose();
        var vm = new SearchViewModel(services) { Now = () => Now };
        vm.BuildNow();
        Assert.True(vm.Watching);
        vm.Query = "zz-live";
        File.WriteAllText(Path.Combine(data, "zz-live.txt"), "1");
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1500 && vm.Results.Count == 0) Thread.Sleep(20);
        Assert.Equal(1, vm.Results.Count);
        vm.Dispose();
        Assert.False(vm.Watching); // наблюдатель закрыт вместе с моделью (выживший q5 «наблюдатель живёт после закрытия»)
        var h0 = Handles();
        for (var k = 0; k < 20; k++)
        {
            var v = new SearchViewModel(services) { Now = () => Now };
            v.Activate();
            Assert.True(v.HasIndex);
            v.Query = "data";
            v.Dispose();
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.True(Handles() - h0 < 40, $"хэндлов +{Handles() - h0} за 20 открытий");
    }

    [Fact]
    public void Вид_страницы_во_всех_темах_и_узком_окне_и_виртуализация()
    {
        WpfRunner.Run(() =>
        {
            var problems = new List<string>();
            var ui = new UiHarness();
            try
            {
                var vm = ui.Vm.Search;
                // пустое состояние: одна главная кнопка
                foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                {
                    var bmp = ui.Render(AppPage.Search, w, h);
                    problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"search-empty-{w}x{h}"));
                    ViewChecks.Save(bmp, $"search-empty-{w}x{h}");
                }
                var page = (FrameworkElement)ui.Window.FindName("SearchPage");
                var build = (FrameworkElement)page.FindName("BuildButton");
                Assert.True(ViewChecks.Shown(build, ui.Root), "кнопки «Построить индекс» не видно");
                // в узком окне главная кнопка видна целиком: внутри карточки и окна
                var card = (FrameworkElement)page.FindName("TableCard");
                var bb = build.TransformToAncestor(ui.Root).TransformBounds(new Rect(0, 0, build.ActualWidth, build.ActualHeight));
                var cb = card.TransformToAncestor(ui.Root).TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
                Assert.True(bb.Bottom <= cb.Bottom - 4 && bb.Bottom <= ui.Root.ActualHeight, $"«Построить индекс» обрезана: низ {bb.Bottom:0}, карточка до {cb.Bottom:0}");
                // демо-индекс (готовый, без диска): найдено и выбрано
                var demo = DemoSearch.Index();
                var services = vm.Services with { SearchIndex = () => demo };
                var vm2 = new SearchViewModel(services) { Now = () => DemoSearch.T0.ToLocalTime() };
                page.DataContext = vm2;
                vm2.Activate();
                vm2.Query = "report";
                vm2.Pick((SearchRowVm)vm2.Results[0]!);
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                    {
                        var bmp = ui.Render(AppPage.Search, w, h);
                        problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"search-{theme}-{w}x{h}"));
                        ViewChecks.Save(bmp, $"search-{theme}-{w}x{h}");
                    }
                }
                var table = (FrameworkElement)page.FindName("Table");
                ui.Render(AppPage.Search, 640, 520);
                Assert.True(table.ActualHeight >= 60, $"таблицы почти не видно ({table.ActualHeight})");
                // виртуализация: 100 тысяч найденных - строк сделано столько, сколько видно
                var big = new FileIndex();
                var r = big.Add(-1, new IndexEntry(@"C:\", true, 0, DemoSearch.T0, DemoSearch.T0, DemoSearch.T0, FileAttributes.Directory));
                for (var k = 0; k < 100_000; k++) big.Add(r, new IndexEntry("file" + k + ".txt", false, k, DemoSearch.T0, DemoSearch.T0, DemoSearch.T0, 0));
                big.BuildOrders();
                var vm3 = new SearchViewModel(vm.Services with { SearchIndex = () => big });
                page.DataContext = vm3;
                vm3.Activate();
                Assert.Equal(100_001, vm3.Results.Count);
                ui.Render(AppPage.Search, 1280, 800);
                Assert.InRange(vm3.Results.Made, 1, 400);
                page.DataContext = vm;
                vm2.Dispose();
                vm3.Dispose();
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        });
    }
}
