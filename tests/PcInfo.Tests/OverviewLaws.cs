using System.Windows;
using System.Windows.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Overview;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>«Обзор» как «Производительность» Диспетчера задач (Алексей 25.10).</summary>
[Collection("wpf")]
public class OverviewLaws
{
    private static SystemStats RandomStats(Random r)
    {
        long? L() => r.Next(5) switch { 0 => null, 1 => -r.NextInt64(1L << 40), _ => r.NextInt64(1L << 42) };
        double? D() => r.Next(5) switch { 0 => null, 1 => double.NaN, 2 => -r.NextDouble() * 100, _ => r.NextDouble() * 150 };
        var disks = Enumerable.Range(0, r.Next(0, 4)).Select(i => new DiskStat(r.Next(3).ToString(), "d" + i, D(), L(), L(), D(), D())).ToArray();
        var nets = Enumerable.Range(0, r.Next(0, 3)).Select(i => new NetStat("n" + r.Next(2), "Ethernet", D(), D(), r.Next(3) == 0 ? null : r.NextInt64(1, 1L << 30))).ToArray();
        return new SystemStats(L(), L(), disks, nets);
    }

    private static IReadOnlyList<SensorReading> RandomSensors(Random r)
    {
        var list = new List<SensorReading>();
        var names = new[] { "CPU Total", "Core (Tctl/Tdie)", "Package", "Core #1", "GPU Core", "GPU Memory Used", "GPU Memory Total", "Memory", "GPU Hot Spot" };
        for (var i = 0; i < r.Next(0, 25); i++)
        {
            var dk = (DeviceKind)r.Next(6);
            var k = (SensorKind)r.Next(7);
            double? v = r.Next(4) switch { 0 => null, 1 => -r.NextDouble() * 10, _ => r.NextDouble() * 9000 };
            list.Add(new SensorReading("/" + i, dk == DeviceKind.Memory && r.Next(2) == 0 ? "Virtual Memory" : "Dev" + dk, dk, names[r.Next(names.Length)], k, v));
        }
        return list;
    }

    [Fact]
    public void На_случайных_входах_проценты_в_пределах_занято_не_больше_всего_коды_уникальны()
    {
        var r = new Random(361);
        for (var run = 0; run < 1000; run++)
        {
            var items = OverviewBuilder.Build(r.Next(8) == 0 ? null : RandomStats(r), RandomSensors(r), r.Next(2) == 0 ? Lang.Ru : Lang.En);
            Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
            Assert.Contains(items, i => i.Kind == OverviewKind.Cpu);
            Assert.Contains(items, i => i.Kind == OverviewKind.Memory);
            foreach (var i in items)
            {
                if (i.Percent is { } p) Assert.InRange(p, 0, 100);
                if (i.TempC is { } t) Assert.InRange(t, 0.0001, 199.999);
                if (i.ClockMhz is { } c) Assert.True(c > 0);
                if (i.Used is { } u) { Assert.NotNull(i.Total); Assert.InRange(u, 0, i.Total!.Value); }
                if (i.Total is { } tot) Assert.True(tot > 0);
                if (i.InBps is { } a) Assert.True(a >= 0 && double.IsFinite(a));
                if (i.OutBps is { } b) Assert.True(b >= 0 && double.IsFinite(b));
                if (OverviewBuilder.UsedFraction(i) is { } f) Assert.InRange(f, 0, 1);
                Assert.False(string.IsNullOrWhiteSpace(i.Title));
                Assert.False(string.IsNullOrWhiteSpace(OverviewViewModel.ShortValue(i, Lang.Ru)));
                Assert.All(OverviewViewModel.DetailRowsOf(i, Lang.En), row => Assert.False(string.IsNullOrWhiteSpace(row.Value)));
            }
        }
    }

    [Fact]
    public void Нет_данных_это_нет_данных_а_не_ноль()
    {
        var items = OverviewBuilder.Build(null, null, Lang.Ru);
        var cpu = items.Single(i => i.Kind == OverviewKind.Cpu);
        Assert.Null(cpu.Percent);
        Assert.Null(cpu.TempC);
        Assert.Null(cpu.ClockMhz);
        Assert.StartsWith(Strings.T("Ov.NoData", Lang.Ru), OverviewViewModel.ShortValue(cpu, Lang.Ru));
        Assert.Contains(OverviewViewModel.DetailRowsOf(cpu, Lang.Ru), r => r.Value == Strings.T("Ov.NoData", Lang.Ru));
        Assert.Null(items.Single(i => i.Kind == OverviewKind.Memory).Percent);
    }

    [Fact]
    public void Процессор_память_видеокарта_по_правилам()
    {
        var sensors = SensorFrame.Normalize(new SensorReading?[]
        {
            new("/cpu/load/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 23),
            new("/cpu/temp/9", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CCD1 (Tdie)", SensorKind.Temperature, 70),
            new("/cpu/temp/1", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core (Tctl/Tdie)", SensorKind.Temperature, 55),
            new("/cpu/clock/1", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core #1", SensorKind.Clock, 0),
            new("/gpu/load/0", "RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Load, 9),
            new("/gpu/temp/0", "RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Temperature, 34),
            new("/gpu/data/0", "RTX 5060 Ti", DeviceKind.Gpu, "GPU Memory Used", SensorKind.Data, 2048),
            new("/gpu/data/1", "RTX 5060 Ti", DeviceKind.Gpu, "GPU Memory Total", SensorKind.Data, 8192),
        }, isAdmin: false, windowsCpuMhz: 3900);
        var stats = new SystemStats(32L << 30, 20L << 30, Array.Empty<DiskStat>(), Array.Empty<NetStat>());
        var items = OverviewBuilder.Build(stats, sensors, Lang.Ru);
        var cpu = items.Single(i => i.Kind == OverviewKind.Cpu);
        Assert.Equal(23, cpu.Percent);
        Assert.Equal(55, cpu.TempC);        // Tctl/Tdie раньше остальных
        Assert.Equal(3900, cpu.ClockMhz);   // без прав - частота от Windows
        Assert.Equal("AMD Ryzen 7 5700X", cpu.Model);
        var mem = items.Single(i => i.Kind == OverviewKind.Memory);
        Assert.Equal(12L << 30, mem.Used);
        Assert.Equal(37.5, mem.Percent!.Value, 6);
        var gpu = items.Single(i => i.Kind == OverviewKind.Gpu);
        Assert.Equal(2048L << 20, gpu.Used);
        Assert.Equal(8192L << 20, gpu.Total);
        Assert.Equal(0.25, OverviewBuilder.UsedFraction(gpu));
        Assert.Equal(34, gpu.TempC);
    }

    [Fact]
    public void Обзор_в_окне_список_выбор_полоса_окно_графика_и_язык()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var ov = ui.Vm.Overview;
                var kinds = ov.Rows.Select(r => r.Kind).ToList();
                Assert.Equal(new[] { OverviewKind.Cpu, OverviewKind.Memory, OverviewKind.Disk, OverviewKind.Disk, OverviewKind.Gpu, OverviewKind.Network }, kinds);
                Assert.Equal(OverviewKind.Cpu, ov.Selected!.Kind);
                Assert.NotEmpty(ov.DetailPoints);
                Assert.All(ov.Rows, r => Assert.True(r.Points.Count <= ov.History.Capacity));
                ov.Select(ov.Rows.First(r => r.Kind == OverviewKind.Disk));
                Assert.True(ov.HasBar);
                Assert.Contains("954", ov.BarText);
                Assert.Contains(ov.DetailRows, r => r.Label == Strings.T("Ov.Read", Loc.Instance.Lang));
                ov.SetWindow("300");
                Assert.Equal(300, ov.Window);
                ov.SetWindow("мусор");
                ov.SetWindow("100000");
                Assert.Equal(300, ov.Window);
                var bmp = ui.Render(AppPage.Overview, 1280, 800);
                Assert.Empty(ViewChecks.Problems(ui.Root, bmp, "overview"));
                var lang = Loc.Instance.Lang;
                ui.Vm.ToggleLang();
                Assert.Equal(Strings.T("Ov.Cpu", Loc.Instance.Lang), ov.Rows[0].Title);
                ui.Vm.ToggleLang();
                Assert.Equal(lang, Loc.Instance.Lang);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Узкое_окно_список_сверху_подробности_под_ним()
    {
        Assert.True(OverviewView.IsStacked(600));
        Assert.False(OverviewView.IsStacked(900));
        Assert.False(OverviewView.IsStacked(0));
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Overview, 640, 600);
                var page = (OverviewView)ui.Window.FindName("OverviewPage");
                var list = (FrameworkElement)page.FindName("List");
                var detail = (FrameworkElement)page.FindName("Detail");
                var lb = list.TransformToAncestor(ui.Root).TransformBounds(new Rect(list.RenderSize));
                var db = detail.TransformToAncestor(ui.Root).TransformBounds(new Rect(detail.RenderSize));
                Assert.True(db.Top >= lb.Bottom - 1, $"подробности {db} не под списком {lb}");
                ui.Render(AppPage.Overview, 1280, 800);
                lb = list.TransformToAncestor(ui.Root).TransformBounds(new Rect(list.RenderSize));
                db = detail.TransformToAncestor(ui.Root).TransformBounds(new Rect(detail.RenderSize));
                Assert.True(db.Left >= lb.Right - 1, "в широком окне подробности справа");
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Два_часа_обзора_память_графиков_ограничена()
    {
        WpfRunner.Run(() =>
        {
            var sensorsVm = SensorsVmLaws.NewVm(out _);
            var ov = new OverviewViewModel(UiHarness.Services(Fixtures.Sources("pc-home.json")), sensorsVm);
            try
            {
                var demo = new DemoSensorSource(4, gapChance: 0.2);
                var stats = new DemoSystemStats();
                for (var t = 0; t < 7200; t++) ov.Apply(t, demo.Read(), t % 50 == 0 ? null : stats.Read());
                Assert.True(ov.History.TotalPoints <= ov.Rows.Count * ov.History.Capacity + 600);
                Assert.All(ov.Rows, r => Assert.True(r.Points.Count <= ov.History.Capacity));
            }
            finally
            {
                ov.Dispose();
                sensorsVm.Dispose();
            }
        });
    }
}
