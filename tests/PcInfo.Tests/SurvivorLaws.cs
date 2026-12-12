// Законы против мутантов, выживших в прогоне q5 (12.12): каждый класс назван так, что фильтр mutate.py
// (FullyQualifiedName~PcInfo.Tests.<Класс>) его подхватывает: Stage11LawsMore -> «Stage11Laws» и т. д.
using System.IO;
using PcInfo.Core.DiskUsage;
using PcInfo.Core.Search;
using PcInfo.Core.ShellBags;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

public class Stage11LawsMore
{
    // «чужая версия кеша»: кеш другой версии - null (скан заново), даже если дальше он читается как настоящий
    [Fact]
    public void Кеш_чужой_версии_не_читается_даже_если_он_цел()
    {
        var r = DiskScanner.Scan("R:", MemFs.Random(31, 3, 3), null, CancellationToken.None);
        var ms = new MemoryStream();
        ScanCache.Save(r, new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc), ms);
        var bytes = ms.ToArray();
        Assert.NotNull(ScanCache.Load(new MemoryStream(bytes)));
        var other = (byte[])bytes.Clone();
        BitConverter.GetBytes(BitConverter.ToInt32(bytes, 0) + 1).CopyTo(other, 0);
        Assert.Null(ScanCache.Load(new MemoryStream(other)));
    }
}

public class Stage13LawsMore
{
    // «месяц 13 в дате DOS»: месяц 13-15 - мусор, null, а не исключение
    [Theory]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void Месяц_за_12_в_дате_DOS_это_мусор(int month)
    {
        var date = (ushort)(1 | (month << 5) | ((2024 - 1980) << 9));
        var b = new byte[] { (byte)date, (byte)(date >> 8), 0, 0 };
        Assert.Null(ShellItems.Dos(b));
    }
}

public class Stage14LawsMore
{
    private static readonly DateTime T = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
    private static IndexEntry E(string name, bool dir) => new(name, dir, dir ? 0 : 10, T, T, T, dir ? FileAttributes.Directory : FileAttributes.Normal);

    // «битый файл индекса с петлёй родителей»: запись, ссылающаяся на саму себя, - битый файл, null
    [Fact]
    public void Индекс_с_записью_родителем_самой_себе_не_загружается()
    {
        var idx = new FileIndex();
        var root = idx.Add(-1, E(@"C:\", true));
        idx.Add(root, E("a.txt", false));
        var ms = new MemoryStream();
        idx.Save(ms);
        var bytes = ms.ToArray();
        Assert.NotNull(FileIndex.Load(new MemoryStream(bytes)));
        // заголовок: магия, версия, два времени, число записей = 28 байт; имя «C:\» = 1 + 3 байта; дальше родитель
        Assert.Equal(-1, BitConverter.ToInt32(bytes, 32));
        BitConverter.GetBytes(0).CopyTo(bytes, 32);
        Assert.Null(FileIndex.Load(new MemoryStream(bytes)));
    }

    // «ext: находит папки»: ext: - только файлы, папка «фото.jpg» не попадает
    [Fact]
    public void Ext_не_находит_папки_с_таким_окончанием()
    {
        var idx = new FileIndex();
        var root = idx.Add(-1, E(@"C:\", true));
        var dir = idx.Add(root, E("photos.jpg", true));
        var file = idx.Add(dir, E("x.jpg", false));
        idx.BuildOrders();
        var hits = SearchEngine.Run(idx, QueryParser.Parse("ext:jpg"), SearchSort.Path, false, T.ToLocalTime());
        Assert.Equal(new[] { file }, hits);
    }
}

public class Stage14bLawsMore
{
    private static readonly DateTime T = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
    private static IndexEntry E(string name, bool dir) => new(name, dir, dir ? 0 : 10, T, T, T, dir ? FileAttributes.Directory : FileAttributes.Normal);

    // «корень D:\x находит D:\xy»: путь под корнем D:\xy не ищется внутри корня D:\x (там есть папка «y» с тем же файлом)
    [Fact]
    public void Корень_D_x_не_отвечает_за_путь_D_xy()
    {
        var idx = new FileIndex();
        var x = idx.Add(-1, E(@"D:\x", true));
        var y = idx.Add(x, E("y", true));
        idx.Add(y, E("f.txt", false));
        var xy = idx.Add(-1, E(@"D:\xy", true));
        var want = idx.Add(xy, E("f.txt", false));
        Assert.Equal(want, idx.FindPath(@"D:\xy\f.txt"));
    }

    // «исключение C:\Temp режет C:\Temp2»: исключение - папка целиком, а не начало имени
    [Fact]
    public void Исключение_папки_не_задевает_соседку_с_тем_же_началом()
    {
        var ex = new[] { @"C:\Temp" };
        Assert.True(IndexBuilder.Excluded(@"C:\Temp", ex));
        Assert.True(IndexBuilder.Excluded(@"C:\temp\a.txt", ex));
        Assert.False(IndexBuilder.Excluded(@"C:\Temp2", ex));
        Assert.False(IndexBuilder.Excluded(@"C:\Temp2\a.txt", ex));
    }
}

public class Stage12bLawsMore
{
    // Ctrl + цифры справа (NumPad) ведут на те же страницы, что и верхний ряд
    [Fact]
    public void Цифры_справа_ведут_на_те_же_страницы()
    {
        for (var i = 0; i < 9; i++)
            Assert.Equal(PcInfo.App.MainWindow.PageOfKey(System.Windows.Input.Key.D1 + i), PcInfo.App.MainWindow.PageOfKey(System.Windows.Input.Key.NumPad1 + i));
        Assert.Equal(PcInfo.App.MainWindow.PageOfKey(System.Windows.Input.Key.D0), PcInfo.App.MainWindow.PageOfKey(System.Windows.Input.Key.NumPad0));
        Assert.Equal(PcInfo.App.ViewModels.AppPage.Ports, PcInfo.App.MainWindow.PageOfKey(System.Windows.Input.Key.NumPad4));
    }
}

public class Stage611LawsMore
{
    // «нет строки прогноза у диска»: в образце pc-home ни у одного диска нет и износа, и часов - закон «строка только при
    // данных» проходил и без строки. Здесь данные есть у всех дисков: строка прогноза у каждого, с тем же текстом.
    [Fact]
    public void Строка_прогноза_есть_у_каждого_диска_с_износом_и_часами()
    {
        var snap = PcInfo.Core.Hardware.HardwareCollector.Collect(PcInfo.Tests.Support.Fixtures.Sources("pc-home.json"));
        snap = snap with { Disks = snap.Disks.Select(d => d with { Smart = new PcInfo.Core.Hardware.SmartInfo(40, 10, 1200, 0, 0) }).ToArray() };
        Assert.NotEmpty(snap.Disks);
        var disks = PcInfo.Core.Hardware.InfoSections.Build(snap, PcInfo.Core.Lang.Ru).Single(s => s.Id == PcInfo.Core.Hardware.HardwareCollector.Sections.Disks);
        var label = PcInfo.Core.Strings.T("Row.Forecast", PcInfo.Core.Lang.Ru);
        var want = PcInfo.Core.Report.DiskForecast.Text(10, 1200, PcInfo.Core.Lang.Ru);
        Assert.All(disks.Groups, g => Assert.Contains(g.Rows, r => r.Label == label && r.Value == want));
    }
}

public class Stage14bLawsMore2
{
    private static readonly DateTime T = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
    private static IndexEntry E(string name, bool dir) => new(name, dir, dir ? 0 : 10, T, T, T, dir ? FileAttributes.Directory : FileAttributes.Normal);

    /// <summary>Память вместо диска: папки и файлы словарём, «закрытые» папки бросают UnauthorizedAccessException.</summary>
    private sealed class Walker(Dictionary<string, IndexEntry[]> tree, HashSet<string> closed) : IEntryWalker
    {
        public IEnumerable<IndexEntry> List(string dir)
        {
            var key = dir.TrimEnd('\\');
            if (closed.Contains(key)) throw new UnauthorizedAccessException(dir);
            return tree.TryGetValue(key, out var x) ? x : Array.Empty<IndexEntry>();
        }
        public IndexEntry? Stat(string path) => null;
    }

    // «папки без доступа не считаются»: число закрытых папок в итоге сборки = их настоящее число
    [Fact]
    public void Закрытые_папки_считаются_в_итоге_сборки()
    {
        var tree = new Dictionary<string, IndexEntry[]>(StringComparer.OrdinalIgnoreCase)
        {
            [@"R:"] = new[] { E("open", true), E("shut1", true), E("shut2", true), E("a.txt", false) },
            [@"R:\open"] = new[] { E("b.txt", false), E("shut3", true) },
        };
        var closed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"R:\shut1", @"R:\shut2", @"R:\open\shut3" };
        var (idx, denied) = IndexBuilder.Build(new[] { @"R:\" }, new Walker(tree, closed), null, Array.Empty<string>(), null, CancellationToken.None, 2);
        Assert.Equal(3, denied);
        Assert.True(idx.FindPath(@"R:\open\b.txt") >= 0);
    }

    // «переименование поверх файла - два одинаковых»: a.txt -> b.txt при существующем b.txt оставляет один b.txt
    [Fact]
    public void Переименование_поверх_существующего_оставляет_один_файл()
    {
        var idx = new FileIndex();
        var root = idx.Add(-1, E(@"C:\", true));
        var a = idx.Add(root, E("a.txt", false));
        idx.Add(root, E("b.txt", false));
        var before = idx.Count;
        Assert.True(IndexUpdater.Apply(idx, new FsChange(ChangeKind.Renamed, @"C:\b.txt", @"C:\a.txt"), new Walker(new(), new()), Array.Empty<string>()));
        Assert.Equal(before - 1, idx.Count);
        Assert.Equal(a, idx.FindPath(@"C:\b.txt"));
        Assert.Equal(-1, idx.FindPath(@"C:\a.txt"));
    }
}

// «вкладки держат окно (утечка)»: после Detach смена языка до вкладок не доходит - подписки на статический Loc нет
[Collection("wpf")]
public class StabilityLawsMore
{
    [Fact]
    public void После_Detach_смена_языка_не_доходит_до_вкладок()
    {
        WpfRunner.Run(() =>
        {
            var vm = TestsVmLaws.NewVm().Vm;
            var tabs = vm.Tabs;
            var ru = tabs[0].Text;
            try
            {
                PcInfo.App.Services.Loc.Instance.Lang = PcInfo.Core.Lang.En;
                var en = tabs[0].Text;
                Assert.NotEqual(ru, en); // подписка работает
                vm.Detach();
                PcInfo.App.Services.Loc.Instance.Lang = PcInfo.Core.Lang.Ru;
                Assert.Equal(en, tabs[0].Text);
            }
            finally { PcInfo.App.Services.Loc.Instance.Lang = PcInfo.Core.Lang.Ru; }
        });
    }
}

// «битая запись роняет»: запись папки с блоком BEEF0004 (длинное имя, времена, номер MFT) с испорченными байтами
// внутри - смещения и длины блока указывают мимо - разбирается без исключения (помечается битой или узнаётся)
public class Stage13LawsMore2
{
    [Fact]
    public void Испорченные_байты_внутри_записи_папки_не_роняют()
    {
        var t = new DateTime(2026, 11, 3, 14, 22, 18, DateTimeKind.Utc);
        var rnd = new Random(1313);
        var good = new List<byte[]>();
        foreach (var ver in new[] { 3, 7, 8, 9 })
            good.Add(PcInfo.Core.Demo.ShellItemWriter.Folder("Отчёты 2026", "OTCHET~1", t, t.AddDays(-9), t.AddMinutes(3), mft: 0x1_0000_1234, seq: 17, version: ver));
        good.Add(PcInfo.Core.Demo.ShellItemWriter.Delegate("Docs"));
        foreach (var g in good)
            for (var i = 0; i < 4000; i++)
            {
                var b = (byte[])g.Clone();
                for (var k = rnd.Next(1, 4); k > 0; k--) b[rnd.Next(2, b.Length)] = (byte)rnd.Next(256);
                var it = ShellItems.Parse(b);
                Assert.NotNull(it.Name);
            }
    }
}

// «узкое окно - колонки налезают»: узкий вид передаёт Compact модели (колонки строк привязаны к WFolder/WCreated/WAttr
// модели, заголовки - к виду; без этого строки шире заголовков)
[Collection("wpf")]
public class Stage14bLawsMore3
{
    [Fact]
    public void Узкий_вид_поиска_сужает_и_колонки_строк()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcinfo-compact-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "d"));
        try
        {
            WpfRunner.Run(() =>
            {
                var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with
                {
                    SearchDir = Path.Combine(dir, "s"), Recycler = new FakeRecycler(), Drives = () => new[] { Path.Combine(dir, "d") },
                };
                var vm = new PcInfo.App.ViewModels.SearchViewModel(services);
                try
                {
                    var view = new PcInfo.App.Views.SearchView { DataContext = vm };
                    view.ApplyCompact(true);
                    view.Measure(new System.Windows.Size(360, 600));
                    view.Arrange(new System.Windows.Rect(0, 0, 360, 600));
                    view.UpdateLayout();
                    Assert.True(vm.Compact);
                    // «главная кнопка обрезана в узком окне»: в узком виде крупный значок пустого состояния убран
                    var icon = ((System.Windows.Controls.Panel)view.FindName("EmptyPanel")).Children.OfType<System.Windows.Controls.TextBlock>().First();
                    Assert.Equal(System.Windows.Visibility.Collapsed, icon.Visibility);
                    Assert.Equal(0, vm.WFolder.Value);
                    Assert.Equal(0, vm.WCreated.Value);
                    view.ApplyCompact(false);
                    Assert.False(vm.Compact);
                    Assert.Equal(System.Windows.Visibility.Visible, icon.Visibility);
                    Assert.Equal(150, vm.WCreated.Value);
                }
                finally { vm.Dispose(); }
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}

// «имя DOS 8.3 вместо настоящего»: короткое имя (пространство 2) идёт первым, настоящее - POSIX (0): берётся POSIX
public class MftLawsMore
{
    [Fact]
    public void Короткое_имя_DOS_не_берётся_даже_первым_если_есть_другое()
    {
        var when = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var recs = new List<MftRecord>
        {
            new(5, true, true, 0, new[] { new MftName(5, ".", 3) }, null, when),
            new(40, true, false, 0, new[] { new MftName(5, "LONGNA~1.TXT", 2), new MftName(5, "long name.txt", 0) }, 10, when),
            new(41, true, false, 0, new[] { new MftName(5, "ONLY~1.TXT", 2) }, 10, when), // только короткое - лучше, чем ничего
        };
        var root = MftParser.Build(recs, @"X:\");
        var names = root.Children.Select(c => c.Name).ToList();
        Assert.Contains("long name.txt", names);
        Assert.DoesNotContain("LONGNA~1.TXT", names);
        Assert.Contains("ONLY~1.TXT", names);
    }
}

/// <summary>
/// Выжившие 149 и 150 (D3D, сцены теста видеокарты). Закон «показ не меняет баллы на 5 %» не видел показа каждого кадра:
/// на Warp вывод в окно дешёвый. Теперь прямо: кадров показано не больше 60 в секунду, хотя нарисовано больше. Пробный
/// замер 13.12 на настоящих часах: под нагрузкой при Idle Warp рисует ~35 кадров в секунду - меньше 60, проверять нечего;
/// поэтому закон ведёт цикл по своим ровным часам (235 кадров в «секунду»).
/// Окна города: пробный замер 13.12 (160x90, моменты 0/6/12 с) - ярких точек (канал > 100) 14-18 % с окнами и 2-5 % без.
/// </summary>
[Collection("wpf")]
public class Stage10bLawsMore
{
    [Fact]
    public void Окно_сцены_показывает_не_чаще_60_раз_в_секунду()
    {
        var b = new PcInfo.Platform.D3D11Bench();
        WpfRunner.Run(() =>
        {
            PcInfo.App.Views.TestsView.OffscreenScenes = true;
            var w = PcInfo.App.Views.TestsView.OpenScene(null, false);
            w.SetTitle("закон");
            // ровные часы: каждый вызов +1/470 с, в цикле два вызова на кадр - 235 кадров в «секунду», показ - каждый 4-й
            // (шаг чуть больше 1/480, чтобы сумма с ошибкой округления не делала из 4 кадров 5)
            var t = 0.0;
            PcInfo.Platform.D3D11Bench.ClockForTests = () => (t += 1.0 / 470) - 1.0 / 470;
            try
            {
                const double seconds = 0.5;
                var frames = b.RenderScene(PcInfo.Core.Gpu.IGpuBench.Warp, new PcInfo.Core.Gpu.SceneRequest(0, 64, 36, seconds), CancellationToken.None, null, w);
                var cap = (int)Math.Ceiling(seconds * 60) + 2;
                Assert.True(frames.Count >= 100, $"нарисовано {frames.Count} - часы закона не работают");
                Assert.True(b.LastPresents <= cap, $"показано {b.LastPresents} из {frames.Count} кадров за {seconds} с (не больше {cap})");
                Assert.True(b.LastPresents >= cap - 4, $"показано всего {b.LastPresents} из {cap} - окно почти не обновлялось");
            }
            finally
            {
                PcInfo.Platform.D3D11Bench.ClockForTests = null;
                ((PcInfo.Core.Gpu.ISceneHost)w).Close();
            }
        });
    }

    [Fact]
    public void В_ночном_городе_горят_окна()
    {
        var b = new PcInfo.Platform.D3D11Bench();
        foreach (var t in new[] { 0f, 6f, 12f })
        {
            var img = b.SceneFrame(PcInfo.Core.Gpu.IGpuBench.Warp, new PcInfo.Core.Gpu.SceneRequest(0, 160, 90, 0), t);
            var bright = Enumerable.Range(0, 160 * 90).Count(i => Math.Max(img[i * 4], Math.Max(img[i * 4 + 1], img[i * 4 + 2])) > 100);
            var share = bright / (160.0 * 90);
            Assert.True(share >= 0.08, $"t={t}: ярких точек {share:P1} - окна домов не горят");
        }
    }
}
