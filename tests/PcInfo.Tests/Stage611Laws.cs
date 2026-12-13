using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Hardware;
using PcInfo.Core.Report;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-611 (до уровня HWiNFO/AIDA64): журнал датчиков в CSV, прогноз износа диска по SMART, PDF отчёта без сторонних
/// библиотек - на случайных данных против простого пересчёта.
/// </summary>
[Collection("wpf")]
public class Stage611Laws
{
    [Fact]
    public void Журнал_датчиков_пишет_каждый_опрос_новые_колонки_и_предел_строк()
    {
        var rnd = new Random(6111);
        var log = new SensorLog(maxRows: 50);
        var t0 = new DateTime(2026, 12, 12, 20, 0, 0);
        log.Add(t0, new[] { new SensorReading("cpu/t", "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, 50) });
        Assert.Equal(0, log.Rows); // запись выключена - ничего
        log.Recording = true;
        var expect = new List<(DateTime, double?, double?)>();
        for (var k = 0; k < 80; k++)
        {
            double? a = rnd.Next(5) == 0 ? null : Math.Round(30 + rnd.NextDouble() * 60, 3);
            double? b = k < 20 ? null : rnd.Next(4000);
            var list = new List<SensorReading> { new("cpu/t", "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, a) };
            if (b is not null) list.Add(new("fan/1", "Board", DeviceKind.Board, "Fan #1; front", SensorKind.Fan, b));
            if (k == 7) list.Add(new("bad", "X", DeviceKind.Other, "NaN", SensorKind.Other, double.NaN));
            log.Add(t0.AddSeconds(k + 1), list);
            expect.Add((t0.AddSeconds(k + 1), a, b));
        }
        Assert.Equal(50, log.Rows);
        Assert.Equal(2, log.Columns); // NaN не заводит колонку
        var lines = log.Csv().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Time;CPU / Package (°C);\"Board / Fan #1; front (RPM)\"", lines[0]);
        Assert.Equal(51, lines.Length);
        var last = expect.TakeLast(50).ToList();
        for (var i = 0; i < 50; i++)
        {
            var cells = lines[i + 1].Split(';');
            Assert.Equal(last[i].Item1.ToString("yyyy-MM-dd HH:mm:ss"), cells[0]);
            Assert.Equal(last[i].Item2?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "", cells[1]);
            Assert.Equal(last[i].Item3?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "", cells[2]);
        }
        var sum = log.Summary();
        var temps = last.Where(x => x.Item2 is not null).Select(x => x.Item2!.Value).ToList();
        Assert.Equal(temps.Min(), sum[0].Min, 6);
        Assert.Equal(temps.Max(), sum[0].Max, 6);
        Assert.Equal(temps.Average(), sum[0].Avg, 6);
        log.Clear();
        Assert.Equal(0, log.Rows);
    }

    [Fact]
    public void Журнал_включается_на_странице_датчиков()
    {
        var vm = new SensorsViewModel(UiHarness.Services(Fixtures.Sources("pc-home.json")), () => PcInfo.Core.Settings.AppSettings.Default, _ => { });
        var demo = new DemoSensorSource(3);
        vm.Apply(0, demo.Read());
        Assert.Equal(0, vm.Log.Rows);
        vm.ToggleLog();
        Assert.True(vm.Logging);
        for (var i = 1; i <= 5; i++) vm.Apply(i, demo.Read());
        Assert.Equal(5, vm.Log.Rows);
        Assert.Contains("5", vm.LogStatus);
        vm.ToggleLog();
        vm.Apply(6, demo.Read());
        Assert.Equal(5, vm.Log.Rows); // остановлено - не пишет
        vm.ToggleLog();
        Assert.Equal(0, vm.Log.Rows); // новая запись - с чистого листа
        vm.Dispose();
    }

    [Fact]
    public void Прогноз_износа_по_темпу_и_честные_границы()
    {
        var rnd = new Random(6112);
        for (var k = 0; k < 2000; k++)
        {
            var w = rnd.Next(1, 100);
            var h = rnd.Next(100, 60000);
            var left = DiskForecast.HoursLeft(w, h)!.Value;
            Assert.Equal(h * (100.0 - w) / w, left, 6);
            // темп: за h часов - w %, значит за h + left часов ровно 100 %
            Assert.Equal(100.0, (h + left) * w / h, 6);
            Assert.True(DiskForecast.HoursLeft(w + 1 > 99 ? w : w + 1, h) <= left); // износ больше - остаток меньше
        }
        Assert.Null(DiskForecast.HoursLeft(0, 5000));   // износа нет - прогноза нет
        Assert.Null(DiskForecast.HoursLeft(3, 50));     // мало часов - прогноза нет
        Assert.Null(DiskForecast.HoursLeft(null, 5000));
        Assert.Null(DiskForecast.HoursLeft(5, null));
        Assert.Equal(0, DiskForecast.HoursLeft(100, 9000));
        Assert.Contains("исчерпан", DiskForecast.Text(100, 9000, Lang.Ru));
        Assert.StartsWith("≈ 6,8", DiskForecast.Text(1, 200, Lang.Ru));
        Assert.Equal(DiskForecast.Text(1, 2000, Lang.Ru), "больше 50 лет при том же темпе");
        Assert.StartsWith("≈ 3", DiskForecast.Text(10, 1200, Lang.Ru)); // 10800 ч / 8 / 365,25 = 3,7
        // строка в разделе дисков - только когда есть износ и часы
        var snap = HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
        var disks = InfoSections.Build(snap, Lang.Ru).Single(s => s.Id == HardwareCollector.Sections.Disks);
        foreach (var (g, d) in disks.Groups.Zip(snap.Disks))
            Assert.Equal(DiskForecast.Text(d.Smart?.WearPercent, d.Smart?.PowerOnHours, Lang.Ru) is not null, g.Rows.Any(r => r.Label == Strings.T("Row.Forecast", Lang.Ru)));
    }

    [Fact]
    public void PDF_собирается_и_читается_обратно_бит_в_бит()
    {
        var rnd = new Random(6113);
        var pages = Enumerable.Range(0, 3).Select(_ =>
        {
            int w = rnd.Next(1, 300), h = rnd.Next(1, 400);
            var px = new byte[w * h * 3];
            rnd.NextBytes(px);
            return new PdfWriter.Page(px, w, h);
        }).ToList();
        var pdf = PdfWriter.FromImages(pages);
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Count 3", text);
        var back = PdfWriter.ReadBack(pdf);
        Assert.Equal(3, back.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal((pages[i].Width, pages[i].Height), (back[i].Width, back[i].Height));
            Assert.Equal(pages[i].Rgb, back[i].Rgb);
        }
        // таблица xref указывает точно на начало каждого объекта
        var xref = int.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        var entries = text[xref..].Split('\n').Skip(3).TakeWhile(l => l.EndsWith(" n ")).ToList();
        for (var k = 0; k < entries.Count; k++)
            Assert.StartsWith($"{k + 1} 0 obj", text[int.Parse(entries[k][..10])..]);
        Assert.Throws<ArgumentException>(() => PdfWriter.FromImages(Array.Empty<PdfWriter.Page>()));
        Assert.Throws<ArgumentException>(() => PdfWriter.FromImages(new[] { new PdfWriter.Page(new byte[5], 2, 2) }));
    }
    [Fact]
    public void Драйверы_без_повторов_по_классам_и_неподписанные_помечены()
    {
        var rnd = new Random(6114);
        string[] classes = { "DISPLAY", "net", "MEDIA", "", "WEIRDCLASS" };
        var rows = new List<PcInfo.Core.Sources.WmiRow>();
        for (var k = 0; k < 300; k++)
        {
            var id = "DEV" + rnd.Next(120);
            rows.Add(new PcInfo.Core.Sources.WmiRow(("DeviceName", rnd.Next(15) == 0 ? "  " : "Device " + id), ("DeviceID", id),
                ("DeviceClass", classes[rnd.Next(classes.Length)]), ("DriverVersion", "1.2." + rnd.Next(9)), ("DriverDate", "20240105000000.******+***"),
                ("DriverProviderName", rnd.Next(3) == 0 ? null : "Vendor"), ("IsSigned", rnd.Next(10) != 0)));
        }
        var list = Drivers.Parse(rows);
        Assert.Equal(list.Count, list.Select(d => d.Device).Distinct().Count()); // одно устройство - один раз
        Assert.DoesNotContain(list, d => string.IsNullOrWhiteSpace(d.Device));
        Assert.All(list, d => Assert.Equal(d.Class, d.Class.ToUpperInvariant()));
        Assert.Contains(list, d => d.Class == "OTHER"); // пустой класс - «прочие»
        Assert.Equal(list.OrderBy(d => d.Class, StringComparer.Ordinal).ThenBy(d => d.Device, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Device), list.Select(d => d.Device));
        var sec = Drivers.Section(list, PcInfo.Core.Sources.SourceStatus.Ok, Lang.Ru);
        Assert.Equal(list.Count, sec.Groups.Sum(g => g.Rows.Count));
        Assert.Equal(list.Count(d => d.Signed == false), sec.Groups.Sum(g => g.Rows.Count(r => r.Hint is not null)));
        Assert.Contains(sec.Groups, g => g.Title == "Видеоадаптеры");
        Assert.Contains(sec.Groups, g => g.Title == "WEIRDCLASS"); // неизвестный класс - как есть
        Assert.Contains("05.01.2024", sec.Groups.SelectMany(g => g.Rows).First().Value);
        Assert.Equal("-", Drivers.Value(new DriverInfo("x", "OTHER", null, null, null, null), Lang.Ru));
        var empty = Drivers.Section(Array.Empty<DriverInfo>(), PcInfo.Core.Sources.SourceStatus.AccessDenied, Lang.Ru);
        Assert.Contains("не отдала", empty.Notes.Single());
        // страница: раздел внизу, в отчёт не идёт
        var vm = new HardwareViewModel(UiHarness.Services(Fixtures.Sources("pc-home.json")));
        vm.SetSnapshot(HardwareCollector.Collect(Fixtures.Sources("pc-home.json")));
        vm.SetDrivers(PcInfo.Core.Demo.DemoDrivers.List(), PcInfo.Core.Sources.SourceStatus.Ok);
        Assert.Equal(Drivers.SectionId, vm.Sections[^1].Id);
        Assert.DoesNotContain(InfoSections.Build(vm.Snapshot!, Lang.Ru), x => x.Id == Drivers.SectionId);
        // справка «Как пользоваться» знает о новых функциях на обоих языках
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            Assert.Contains("CSV", Strings.T("Help.Sensors", lang));
            Assert.Contains("PDF", Strings.T("Help.Report", lang));
            Assert.Contains(lang == Lang.Ru ? "драйвер" : "driver", Strings.T("Help.Hardware", lang), StringComparison.OrdinalIgnoreCase);
        }
        vm.Detach();
    }

    [Fact]
    public void Раздел_драйверов_на_странице_Железо_читается_целиком()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                foreach (var theme in new[] { "EmeraldGlass", "Mac84" })
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    var bmp = ui.Render(PcInfo.App.ViewModels.AppPage.Hardware, 1280, 3600);
                    var problems = ViewChecks.Problems(ui.Root, bmp, "hardware-drivers-" + theme);
                    ViewChecks.Save(bmp, "hardware-drivers-" + theme);
                    Assert.True(problems.Count == 0, string.Join("\n", problems.Take(20)));
                    var texts = ViewChecks.Texts(ui.Root).Select(x => x.Text).ToList();
                    Assert.Contains("Драйверы", texts);
                    Assert.Contains("Old Gamepad Driver", texts);
                }
            }
            finally
            {
                ui.Close();
                PcInfo.App.Services.ThemeService.Apply("EmeraldGlass");
            }
        });
    }
}
