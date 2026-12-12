using System.Windows;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Settings;
using PcInfo.Core.ShellBags;
using PcInfo.Platform;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 13, «История папок»: разбор shell items всех типов (свои эталонные байты), битые и обрезанные записи не роняют,
/// путь восстанавливается по цепочке ключей, MRU и времена, офлайн-куст (свой regf) даёт то же дерево бит в бит, очистка
/// трогает только выбранное и сначала пишет копию, вид страницы. Реестр человека - только чтение.
/// </summary>
[Collection("wpf")]
public class Stage13Laws
{
    private static readonly DateTime T = new(2026, 11, 3, 14, 22, 18, DateTimeKind.Utc);

    [Fact]
    public void Shell_items_всех_типов_разбираются_как_построены()
    {
        var r = ShellItems.Parse(ShellItemWriter.Root(new Guid("20D04FE0-3AEA-1069-A2D8-08002B30309D")));
        Assert.Equal((ShellItemKind.Root, "Этот компьютер"), (r.Kind, r.Name));
        Assert.Equal("This PC", ShellItems.Parse(ShellItemWriter.Root(new Guid("20D04FE0-3AEA-1069-A2D8-08002B30309D")), Lang.En).Name);
        var g = Guid.NewGuid();
        Assert.Equal("{" + g.ToString().ToUpperInvariant() + "}", ShellItems.Parse(ShellItemWriter.Root(g)).Name);
        Assert.Equal((ShellItemKind.Drive, @"C:\"), (ShellItems.Parse(ShellItemWriter.Drive(@"C:\")).Kind, ShellItems.Parse(ShellItemWriter.Drive(@"C:\")).Name));
        foreach (var ver in new[] { 3, 7, 8, 9 })
        {
            var f = ShellItems.Parse(ShellItemWriter.Folder("Отчёты 2026", "OTCHET~1", T, T.AddDays(-9), T.AddMinutes(3), mft: 0x1_0000_1234, seq: 17, version: ver));
            Assert.Equal(ShellItemKind.Folder, f.Kind);
            Assert.Equal("Отчёты 2026", f.Name);
            Assert.Equal("OTCHET~1", f.ShortName);
            Assert.Equal(T, f.ModifiedUtc);
            Assert.Equal(T.AddDays(-9), f.CreatedUtc);
            Assert.Equal(T.AddMinutes(3), f.AccessedUtc);
            Assert.Equal(ver >= 7 ? 0x1_0000_1234L : null, f.MftEntry);
            Assert.Equal(ver >= 7 ? 17 : null, f.MftSequence);
            Assert.False(f.Damaged, $"v{ver}");
        }
        var file = ShellItems.Parse(ShellItemWriter.Folder("data.zip", file: true, size: 12345));
        Assert.Equal((ShellItemKind.Archive, 12345L), (file.Kind, file.FileSize));
        Assert.Equal(ShellItemKind.File, ShellItems.Parse(ShellItemWriter.Folder("a.txt", file: true)).Kind);
        Assert.Equal((ShellItemKind.Network, @"\\nas\media"), (ShellItems.Parse(ShellItemWriter.Network(@"\\nas\media")).Kind, ShellItems.Parse(ShellItemWriter.Network(@"\\nas\media")).Name));
        Assert.Equal("ftp://example.org/pub", ShellItems.Parse(ShellItemWriter.Uri("ftp://example.org/pub")).Name);
        var dev = ShellItems.Parse(ShellItemWriter.Device("Телефон - Внутренняя память"));
        Assert.Equal((ShellItemKind.Device, "Телефон - Внутренняя память"), (dev.Kind, dev.Name));
        var del = ShellItems.Parse(ShellItemWriter.Delegate("Документы", T));
        Assert.Equal((ShellItemKind.Folder, "Документы", T), (del.Kind, del.Name, del.ModifiedUtc));
    }

    [Fact]
    public void Битые_и_обрезанные_записи_не_роняют_и_помечаются()
    {
        var rnd = new Random(1301);
        var good = new[]
        {
            ShellItemWriter.Folder("Projects", modified: T, mft: 5, seq: 1), ShellItemWriter.Drive(@"D:\"), ShellItemWriter.Network(@"\\srv\x"),
            ShellItemWriter.Root(Guid.NewGuid()), ShellItemWriter.Delegate("Docs"), ShellItemWriter.Uri("http://a.b"),
        };
        foreach (var g in good)
            for (var cut = 0; cut < g.Length; cut++)
            {
                var it = ShellItems.Parse(g.AsSpan(0, cut));
                Assert.NotNull(it.Name);
                if (cut < g.Length) Assert.True(it.Damaged || it.Kind != ShellItemKind.Unknown, $"обрезка {cut}"); // обрезанное - помечено или хоть узнано
            }
        for (var i = 0; i < 20000; i++)
        {
            var b = new byte[rnd.Next(0, 300)];
            rnd.NextBytes(b);
            if (b.Length >= 2 && rnd.Next(2) == 0) BitConverter.GetBytes((ushort)b.Length).CopyTo(b, 0);
            var it = ShellItems.Parse(b);
            Assert.NotNull(it.Name);
        }
        Assert.Null(ShellItems.Dos(new byte[] { 0, 0, 0, 0 }));
        Assert.Null(ShellItems.Dos(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
        for (var i = 0; i < 2000; i++)
        {
            var d = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(rnd.NextInt64(0, (long)(new DateTime(2100, 1, 1) - new DateTime(1980, 1, 1)).TotalSeconds) & ~1L);
            Assert.Equal(d, ShellItems.Dos(ShellItems.DosBytes(d))); // время DOS туда и обратно (секунды чётные)
        }
    }

    [Fact]
    public void Путь_по_цепочке_ключей_MRU_и_время_открытия()
    {
        var tree = DemoShellBags.Tree();
        var list = BagTree.Walk(tree, "UsrClass", @"HKCU\X\BagMRU");
        string P(string key) => list.Single(e => e.KeyPath == @"HKCU\X\BagMRU\" + key).Path;
        Assert.Equal("Этот компьютер", P("0"));
        Assert.Equal(@"C:\", P(@"0\0"));
        Assert.Equal(@"C:\Projects\PcInfo", P(@"0\0\0\0"));
        Assert.Equal(@"C:\Projects\Sources.zip\docs", P(@"0\0\0\1\0"));
        Assert.Equal(@"\\nas\media\Music", P(@"1\0"));
        Assert.Equal("Загрузки", P("2"));
        // каждый путь - родитель + имя (кроме дисков и сети, начинающих путь заново)
        foreach (var e in list.Where(e => e.Depth > 0))
        {
            var parent = list.Single(p => p.KeyPath == e.ParentKey);
            Assert.Equal(BagTree.Join(parent.Path, e.Item), e.Path);
        }
        var nas = list.Single(e => e.KeyPath.EndsWith(@"BagMRU\1", StringComparison.Ordinal));
        Assert.Equal(2, nas.MruPosition); // MRUListEx 0, 2, 1, 3
        var first = list.Single(e => e.KeyPath.EndsWith(@"BagMRU\0", StringComparison.Ordinal));
        Assert.Equal(0, first.MruPosition);
        Assert.Equal(tree.LastWriteUtc, first.LastOpenUtc); // первая в MRU - время ключа родителя
        Assert.Null(nas.LastOpenUtc);
        Assert.Equal(1, first.NodeSlot);
        Assert.Equal(list.Count, list.Select(e => e.KeyPath).Distinct().Count());
        // MRUListEx: мусор и повторы отбрасываются, удаление номера сохраняет порядок
        Assert.Equal(new[] { 3, 1 }, BagTree.MruOrder(ShellItemWriter.Mru(3, 1, 3)));
        Assert.Empty(BagTree.MruOrder(null));
        Assert.Equal(new[] { 0, 1 }, BagTree.MruOrder(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 7, 0, 0, 0, 9 }));
        var rnd = new Random(1302);
        for (var i = 0; i < 500; i++)
        {
            var order = Enumerable.Range(0, rnd.Next(0, 20)).OrderBy(_ => rnd.Next()).ToArray();
            var del = rnd.Next(0, 22);
            Assert.Equal(order.Where(x => x != del), BagTree.MruOrder(BagTree.RemoveFromMru(ShellItemWriter.Mru(order), del)));
        }
    }

    [Fact]
    public void Офлайн_куст_даёт_то_же_дерево_бит_в_бит()
    {
        foreach (var (ascii, ri) in new[] { (true, false), (false, true) })
        {
            var tree = DemoShellBags.Tree();
            tree.Values["Big"] = Enumerable.Range(0, 40000).Select(i => (byte)i).ToArray(); // большое значение - db
            var hive = new MemNode("ROOT", T);
            var at = hive;
            foreach (var part in OfflineHives.UsrClassBagMru.Split('\\')[..^1]) at = at.Child(part, T);
            at.Children.Add(tree);
            var bytes = RegfWriter.Write(hive, ascii, ri);
            var problems = new List<string>();
            var roots = OfflineHives.Roots(bytes, "UsrClass.dat", problems);
            Assert.Empty(problems);
            var root = Assert.Single(roots);
            Assert.False(root.Live);
            var a = BagTree.Walk(tree, "x", "k");
            var b = BagTree.Walk(root.Node, "x", "k");
            Assert.Equal(a.Count, b.Count);
            for (var i = 0; i < a.Count; i++)
            {
                Assert.Equal(a[i].Path, b[i].Path);
                Assert.Equal(a[i].Raw, b[i].Raw);
                Assert.Equal(a[i].MruPosition, b[i].MruPosition);
                Assert.Equal(a[i].KeyLastWriteUtc, b[i].KeyLastWriteUtc);
                Assert.Equal(a[i].NodeSlot, b[i].NodeSlot);
            }
            Assert.Equal((byte[])tree.Values["Big"], (byte[])((MemNode)root.Node).Values["Big"]);
        }
        // не куст и битый куст - без падения, с пометкой
        Assert.Empty(OfflineHives.Roots(new byte[100], "x.dat", new List<string>()));
        var good = RegfWriter.Write(new MemNode("ROOT", T) { Children = { DemoShellBags.Tree() } });
        var rnd = new Random(1303);
        for (var i = 0; i < 300; i++)
        {
            var bad = (byte[])good.Clone();
            for (var k = 0; k < 1 + rnd.Next(8); k++) bad[4096 + rnd.Next(bad.Length - 4096)] = (byte)rnd.Next(256);
            var problems = new List<string>();
            var h = new RegfHive(bad);
            if (h.Root is not null) _ = BagTree.Walk(h.Root, "x", "k");
        }
    }

    [Fact]
    public void Время_UTC_и_местное_и_шкала_по_дням()
    {
        var list = BagTree.Walk(DemoShellBags.Tree(), "x", "k");
        var tz = TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time");
        var today = TimeZoneInfo.ConvertTimeFromUtc(DemoShellBags.T0, tz);
        var bars = OfflineHives.Timeline(list, today, 30, tz);
        Assert.Equal(30, bars.Count);
        Assert.Equal(today.Date, bars[^1].Day);
        Assert.Equal(list.Count(e => OfflineHives.When(e) is { } w && TimeZoneInfo.ConvertTimeFromUtc(w, tz).Date >= today.Date.AddDays(-29)), bars.Sum(b => b.Count));
        var utcMidnight = new BagEntry("x", "k", "0", 0, "p", new ShellItem(ShellItemKind.Folder, "p"), 0, null, new DateTime(2026, 12, 11, 22, 30, 0, DateTimeKind.Utc), null, Array.Empty<byte>());
        var b2 = OfflineHives.Timeline(new[] { utcMidnight }, new DateTime(2026, 12, 12), 2, tz); // 22:30 UTC = 01:30 следующего дня в Стамбуле
        Assert.Equal(new[] { 0, 1 }, b2.Select(b => b.Count));
    }

    [Fact]
    public void Где_папка_сейчас()
    {
        ShellItem F(string n) => new(ShellItemKind.Folder, n);
        BagEntry E(string path, ShellItemKind k = ShellItemKind.Folder) => new("x", "k", "0", 0, path, new ShellItem(k, path), 0, null, null, null, Array.Empty<byte>());
        Assert.Equal(FolderPresence.Network, BagTree.Presence(E(@"\\srv\share"), _ => true, _ => false));
        Assert.Equal(FolderPresence.Removable, BagTree.Presence(E(@"E:\Backup"), _ => true, r => r == @"E:\"));
        Assert.Equal(FolderPresence.Missing, BagTree.Presence(E(@"D:\Gone"), _ => false, _ => false));
        Assert.Equal(FolderPresence.Exists, BagTree.Presence(E(@"C:\Ok"), _ => true, _ => false));
        Assert.Equal(FolderPresence.Unknown, BagTree.Presence(E("Этот компьютер", ShellItemKind.Root), _ => true, _ => false));
        Assert.Equal(FolderPresence.Unknown, BagTree.Presence(E(@"C:\x"), _ => throw new UnauthorizedAccessException(), _ => false));
        _ = F("x");
    }

    private static FoldersViewModel Vm(out FakeBagCleaner cleaner)
    {
        cleaner = new FakeBagCleaner();
        var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { ShellBags = new DemoShellBags(), BagCleaner = cleaner,
            FolderExists = DemoShellBags.Exists, IsRemovableRoot = DemoShellBags.Removable, BagBackupDir = @"D:\Temp\bags" };
        var vm = new FoldersViewModel(services) { Now = () => DemoShellBags.T0.ToLocalTime().AddHours(1) };
        vm.Load();
        return vm;
    }

    [Fact]
    public void Страница_фильтры_дерево_и_подробности()
    {
        var vm = Vm(out _);
        Assert.Equal(BagTree.Walk(DemoShellBags.Tree(), "x", "k").Count, vm.All.Count);
        Assert.Equal(vm.All.Count, vm.Rows.Count); // дерево раскрыто
        var c = vm.Rows.Single(r => r.Entry.Path == @"C:\");
        vm.Toggle(c);
        Assert.DoesNotContain(vm.Rows, r => r.Entry.Path.StartsWith(@"C:\P", StringComparison.Ordinal)); // свёрнуто - дети спрятаны
        vm.Toggle(c);
        Assert.Contains(vm.Rows, r => r.Entry.Path == @"C:\Projects\PcInfo");
        vm.SelectKindCommand.Execute(vm.KindOptions.Single(k => k.Key == "missing"));
        Assert.Contains(vm.Rows, r => r.Entry.Path == @"D:\Photos 2025" && r.IsGone);
        Assert.Contains(vm.Rows, r => r.Entry.Path == @"D:\"); // родитель найденного - для дерева
        Assert.DoesNotContain(vm.Rows, r => r.Entry.Path.StartsWith(@"C:\", StringComparison.Ordinal));
        vm.SelectKindCommand.Execute(vm.KindOptions.Single(k => k.Key == "network"));
        Assert.Contains(vm.Rows, r => r.Entry.Path == @"\\nas\media\Music");
        vm.SelectKindCommand.Execute(vm.KindOptions.Single(k => k.Key == "archives"));
        Assert.Contains(vm.Rows, r => r.Entry.Path.EndsWith("docs", StringComparison.Ordinal));
        vm.SelectKindCommand.Execute(vm.KindOptions.Single(k => k.Key == "all"));
        vm.SelectModeCommand.Execute(vm.ModeOptions.Single(k => k.Key == "table"));
        var whens = vm.Rows.Select(r => OfflineHives.When(r.Entry)).ToList();
        Assert.True(whens.Zip(whens.Skip(1)).All(p => (p.First ?? DateTime.MinValue) >= (p.Second ?? DateTime.MinValue)), "таблица - свежее сверху");
        vm.SelectPeriodCommand.Execute(vm.PeriodOptions.Single(k => k.Key == "day"));
        Assert.All(vm.Rows, r => Assert.True(OfflineHives.When(r.Entry)!.Value.ToLocalTime() >= vm.Now().AddDays(-1)));
        Assert.NotEmpty(vm.Rows);
        vm.SelectPeriodCommand.Execute(vm.PeriodOptions.Single(k => k.Key == "all"));
        vm.Query = "pcinfo";
        Assert.Single(vm.Rows);
        vm.Pick(vm.Rows[0]);
        Assert.Contains("MFT: 81234", vm.Details);
        Assert.Contains(@"C:\Projects\PcInfo", vm.Details);
        Assert.StartsWith("0000  ", vm.Hex);
        Assert.Contains("BagMRU", vm.Details);
        Assert.Contains("PcInfo", vm.ExportCsv());
        Assert.Contains("\"mft\": 81234", vm.ExportJson());
        Assert.Contains("<table>", vm.ExportHtml());
        Assert.Equal(30, vm.Timeline.Count);
        vm.Detach();
    }

    [Fact]
    public void Очистка_только_выбранного_и_сначала_копия()
    {
        var vm = Vm(out var cleaner);
        Assert.Null(vm.Clean()); // ничего не выбрано
        vm.Pick(vm.Rows.Single(r => r.Entry.Path == @"C:\Projects"));
        string? asked = null;
        vm.Confirm = t => { asked = t; return false; };
        Assert.Null(vm.Clean());
        Assert.Contains("(4)", asked); // сама и три вложенных
        Assert.Empty(cleaner.Calls);
        vm.Confirm = _ => true;
        var backup = vm.Clean();
        Assert.NotNull(backup);
        Assert.StartsWith(@"D:\Temp\bags\shellbags-", backup);
        var parent = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\BagMRU\0\0";
        Assert.Equal(new[] { "backup " + parent, "remove " + parent + " 0" }, cleaner.Calls); // копия - раньше удаления, только этот ключ
        // копия не записалась - не удаляем
        var vm2 = Vm(out var c2);
        c2.FailBackup = true;
        vm2.Confirm = _ => true;
        vm2.Pick(vm2.Rows.Single(r => r.Entry.Path == @"E:\Backup"));
        Assert.Null(vm2.Clean());
        Assert.Empty(c2.Calls);
        // офлайн-куст не чистится
        var vm3 = Vm(out var c3);
        var hive = new MemNode("ROOT", T);
        var at = hive;
        foreach (var part in OfflineHives.NtUserBagMru.Split('\\')[..^1]) at = at.Child(part, T);
        at.Children.Add(DemoShellBags.Tree());
        Assert.True(vm3.AddHive(RegfWriter.Write(hive), "NTUSER.DAT"));
        Assert.False(vm3.AddHive(new byte[64], "junk.bin"));
        vm3.Pick(vm3.Rows.First(r => r.Entry.Source == "NTUSER.DAT"));
        Assert.False(vm3.CanClean);
        vm3.Confirm = _ => true;
        Assert.Null(vm3.Clean());
        Assert.Empty(c3.Calls);
    }

    [Fact]
    public void Вид_страницы_во_всех_темах_и_узком_окне()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var problems = new List<string>();
            try
            {
                ui.Vm.Folders.Now = () => DemoShellBags.T0.ToLocalTime().AddHours(1);
                ui.Vm.Folders.Load();
                ui.Vm.Folders.Pick(ui.Vm.Folders.Rows.Single(r => r.Entry.Path == @"C:\Projects\PcInfo"));
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                    {
                        var bmp = ui.Render(AppPage.Folders, w, h);
                        problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"folders-{theme}-{w}x{h}"));
                        ViewChecks.Save(bmp, $"folders-{theme}-{w}x{h}");
                    }
                }
                var page = (FrameworkElement)ui.Window.FindName("FoldersPage");
                var table = (FrameworkElement)((FrameworkElement)page).FindName("Table");
                ui.Render(AppPage.Folders, 640, 520);
                Assert.True(table.ActualHeight >= 60, $"таблицы почти не видно ({table.ActualHeight})");
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        });
    }

    [Fact]
    public void Живой_реестр_читается_без_ошибок_только_чтение()
    {
        var roots = new ShellBagSource().Live();
        foreach (var r in roots)
        {
            Assert.True(r.Live);
            var list = BagTree.Walk(r.Node, r.Source, r.KeyPath);
            Assert.All(list, e => Assert.False(string.IsNullOrEmpty(e.Path)));
            Assert.True(list.Count(e => e.Item.Damaged) <= list.Count / 4 + 3, $"повреждённых {list.Count(e => e.Item.Damaged)} из {list.Count}");
        }
    }
}
