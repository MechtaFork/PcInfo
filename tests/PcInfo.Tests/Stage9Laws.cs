using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Report;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 9: полный прогон, баллы частей, отчёт HTML/PNG без личного, история и сравнение любых двух.</summary>
[Collection("wpf")]
public class Stage9Laws
{
    [Fact]
    public void Баллы_абсолютные_монотонны_а_общий_сумма_частей()
    {
        var keys = new[] { "score.int.1", "score.float.n", "score.sort.1", "mem.ram.read", "mem.ram.write", "mem.ram.latency", "mem.l1.read",
            "disk.seq.read", "disk.rnd.q32.read", "gpu.city.1080.fps", "gpu.particles.1440.fps", "gpu.fp32", "gpu.mem", "rt.cpu.msps", "rt.gpu.msps" };
        var r = new Random(411);
        for (var i = 0; i < 3000; i++)
        {
            var m = new Dictionary<string, double>();
            foreach (var k in keys)
                if (r.Next(4) > 0) m[k] = r.NextDouble() * (k.StartsWith("mem.") || k.StartsWith("disk.") ? 5e9 : 2000) + 1;
            var d = Points.Derive(m);
            var p = Points.PartsOf(d);
            Assert.Equal((p.Cpu ?? 0) + (p.Memory ?? 0) + (p.Disk ?? 0) + (p.Gpu ?? 0), p.Total, 6);
            if (p.Any) Assert.Equal(p.Total, d["pts.total"], 6);
            // вдвое быстрее любой тест (кроме задержки) - баллов больше; задержка больше - меньше
            var k2 = keys[r.Next(keys.Length)];
            if (!m.ContainsKey(k2)) continue;
            var faster = new Dictionary<string, double>(m) { [k2] = m[k2] * (k2.EndsWith("latency") ? 0.5 : 2) };
            Assert.True(Points.PartsOf(Points.Derive(faster)).Total > p.Total, k2);
        }
        var empty = Points.PartsOf(Points.Derive(new Dictionary<string, double> { ["gpu.fp32"] = double.NaN, ["score.int.1"] = -5 }));
        Assert.Null(empty.Cpu);
        Assert.Null(empty.Gpu);
        Assert.False(empty.Any);
        // баллы теста счёта от относительного: эталон скорости (1000) × вес; целые: 460 млн оп/с × 10 = 4600
        Assert.Equal(4600, Points.CpuTest("int", 1000)!.Value, 6);
        Assert.Null(Points.CpuTest("нет", 1000));
    }

    // Закон отчёта «Мой ПК» распространён на отчёт тестов (задание, этап 9).
    [Fact]
    public void Отчёт_тестов_без_серийников_MAC_UUID_и_имён()
    {
        var secrets = Synthetic.Secrets.Concat(Privacy.LocalSecrets()).ToList();
        var rows = new[] { ("Serial", Synthetic.Serial), ("MAC", Synthetic.Mac), ("UUID", Synthetic.Uuid), ("ПК", Synthetic.PcName), ("x", "<script>alert(1)</script>") }
            .Select(x => (IReadOnlyList<TableCell>)new[] { new TableCell(x.Item1), new TableCell(x.Item2, "1") }).ToList();
        var table = new ResultTable(new[] { "Что", "Значение" }, rows, "Прошлый прогон: 01.01.2026 10:00", false);
        var data = new BenchReportData("1.0.0", new DateTime(2026, 10, 30, 14, 5, 0), "AMD Ryzen 7 5700X " + Synthetic.Serial, "RTX <b>5060</b>", "32 ГБ",
            new PointParts(1500, 900, null, 1000), new[] { ("Результаты", table) },
            new[] { ("Частота", (IReadOnlyList<SensorPoint>)Enumerable.Range(0, 50).Select(i => new SensorPoint(i, 4000 - i)).ToList(), "МГц") });
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var html = BenchReport.Html(data, lang, secrets);
            Assert.Empty(Privacy.Find(html, secrets));
            Assert.DoesNotContain("<script>", html);
            Assert.DoesNotContain("<b>5060</b>", html);
            Assert.Contains("<svg", html);
            Assert.Contains(Strings.T("Full.Part.Cpu", lang), html);
            Assert.Contains(Units.Number(3400, 0, lang), html); // общий балл = сумма частей
            Assert.Contains(Strings.T("Ov.NoData", lang), html);  // диска нет - «нет данных», не 0
        }
        Assert.Equal("", BenchReport.Svg(new[] { new SensorPoint(0, 1) }, "x", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Pump(Func<bool> until, int ms = 20000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!until() && sw.ElapsedMilliseconds < ms) { WpfRunner.Pump(); Thread.Sleep(5); }
    }

    private static UiHarness Fast()
    {
        var ui = new UiHarness();
        var v = ui.Vm;
        v.FullRun.StressTime = TimeSpan.FromMilliseconds(150);
        v.Stress.Threads = 1;
        v.Stress.Priority = ThreadPriority.BelowNormal;
        v.Perf.ScoreSeconds = 0.003;
        v.Perf.CacheSeconds = 0.002;
        v.Perf.RamBytes = 16L << 20;
        v.Perf.Threads = 2;
        v.Gpu.SceneSeconds = 0.01;
        v.Gpu.ComputeSeconds = 0.01;
        v.Gpu.StressLoad = 2;
        v.FullRun.RaySeconds = 0.02;
        v.Ray.CpuWidth = 32; v.Ray.CpuHeight = 18; v.Ray.GpuWidth = 32; v.Ray.GpuHeight = 18;
        return ui;
    }

    [Fact]
    public void Полный_прогон_на_поддельных_даёт_все_части_историю_и_отчёт()
    {
        var ui = WpfRunner.Invoke(Fast);
        try
        {
            var full = ui.Vm.FullRun;
            var run = WpfRunner.Invoke(() => full.RunAsync());
            Assert.True(WpfRunner.Invoke(() => full.IsRunning || run.IsCompleted));
            Assert.True(WpfRunner.WaitFor(() => run.IsCompleted), WpfRunner.Invoke(() => full.StageText));
            WpfRunner.Run(() =>
            {
                Assert.Equal(Strings.T("Tests.Done", Loc.Instance.Lang), full.Status);
                var p = full.LastParts!;
                Assert.NotNull(p.Cpu);
                Assert.NotNull(p.Memory);
                Assert.NotNull(p.Disk);
                Assert.NotNull(p.Gpu);
                Assert.True(full.HasCard);
                Assert.Equal(4, full.Card!.Bars.Count);
                Assert.Equal(1, full.Card.Bars.Sum(b => b.Fraction), 6); // полоски - доли общего балла
                Assert.Equal(ScoreCard.FullId, ui.Vm.BenchHistory.Records[^1].TestId);
                Assert.True(full.HasReport);
                var dir = Path.Combine(Path.GetTempPath(), "PcInfo-report-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "r.html");
                full.SaveHtml(path);
                var html = File.ReadAllText(path);
                Assert.Empty(Privacy.Find(html, Privacy.LocalSecrets()));
                Assert.Contains("Ryzen", html);
                try { File.Delete(path); Directory.Delete(dir); } catch { /* временная папка закона */ }
                var png = TestsView.RenderPng(full);
                Assert.True(png.PixelWidth >= 1400 && png.PixelHeight > 200);
                // Вид: страница тестов целиком читаема после прогона.
                var wide = ui.Render(AppPage.Tests, 1280, 4200);
                ViewChecks.Save(wide, "FullRun-1280");
                ViewChecks.Save(png, "FullRun-png");
                Assert.Empty(ViewChecks.Problems(ui.Root, wide, "full-run"));
                Assert.Empty(ViewChecks.Problems(ui.Root, ui.Render(AppPage.Tests, 640, 6400), "full-run-640"));
            });
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    [Fact]
    public void Отмена_полного_прогона_останавливает_всё()
    {
        var ui = WpfRunner.Invoke(Fast);
        try
        {
            var full = ui.Vm.FullRun;
            WpfRunner.Run(() => full.StressTime = TimeSpan.FromSeconds(30));
            var run = WpfRunner.Invoke(() => full.RunAsync());
            Assert.True(WpfRunner.WaitFor(() => ui.Vm.Stress.IsRunning, 5000));
            WpfRunner.Run(full.Cancel);
            Assert.True(WpfRunner.WaitFor(() => run.IsCompleted, 15000));
            WpfRunner.Run(() =>
            {
                Assert.Equal(Strings.T("Tests.Cancelled", Loc.Instance.Lang), full.Status);
                Assert.False(ui.Vm.Stress.IsRunning || ui.Vm.Perf.IsRunning || ui.Vm.Tests.IsRunning || ui.Vm.Gpu.IsRunning);
                Assert.Null(full.LastParts);
            });
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    [Fact]
    public void История_выбор_двух_и_сравнение()
    {
        var h = new BenchHistory(null);
        h.Add(new BenchRecord("cpu.score", new DateTime(2026, 10, 1), new Dictionary<string, double> { ["score.multi"] = 10000, ["score.single"] = 1000 }, 10000));
        h.Add(new BenchRecord("disk", new DateTime(2026, 10, 2), new Dictionary<string, double> { ["disk.seq.read"] = 3e9 }));
        h.Add(new BenchRecord("cpu.score", new DateTime(2026, 10, 3), new Dictionary<string, double> { ["score.multi"] = 11000, ["score.single"] = 990 }, 11000));
        var vm = new HistoryViewModel(h);
        vm.Refresh();
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(new DateTime(2026, 10, 3), vm.Rows[0].Record.When); // новые сверху
        vm.Toggle(vm.Rows[0]);
        Assert.Equal(Strings.T("Hist.Pick", Loc.Instance.Lang), vm.CompareNote);
        vm.Toggle(vm.Rows[1]); // диск - другой тест
        Assert.Equal(Strings.T("Hist.Different", Loc.Instance.Lang), vm.CompareNote);
        vm.Toggle(vm.Rows[2]); // третий выбор - снимается самый старый из прежних
        Assert.Equal(2, vm.Rows.Count(r => r.IsSelected));
        Assert.True(vm.Rows[0].IsSelected && vm.Rows[2].IsSelected && !vm.Rows[1].IsSelected);
        Assert.Equal(2, vm.CompareRows.Count);
        Assert.Contains(vm.CompareRows, r => r.Value.Contains("+10") && r.Value.Contains(Strings.T("Cmp.Better", Loc.Instance.Lang)));
        Assert.Contains(vm.CompareRows, r => r.Value.Contains(Strings.T("Cmp.Worse", Loc.Instance.Lang)));
        vm.Refresh(); // выбор переживает перечитывание
        Assert.Equal(2, vm.Rows.Count(r => r.IsSelected));
        Assert.Equal("x.y", HistoryViewModel.MetricLabel("x.y", Lang.Ru));
        Assert.Equal(Strings.T("Hist.Test.cpu.stress", Lang.Ru), HistoryViewModel.TestName("cpu.stress.Float", Lang.Ru));
        Assert.Equal("unknown.test", HistoryViewModel.TestName("unknown.test", Lang.En));
    }
}
