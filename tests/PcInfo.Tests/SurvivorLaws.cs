// Законы против мутантов, выживших в прогоне q5 (12.12): каждый класс назван так, что фильтр mutate.py
// (FullyQualifiedName~PcInfo.Tests.<Класс>) его подхватывает: Stage11LawsMore -> «Stage11Laws» и т. д.
using System.IO;
using PcInfo.Core.DiskUsage;
using PcInfo.Core.Search;
using PcInfo.Core.ShellBags;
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
