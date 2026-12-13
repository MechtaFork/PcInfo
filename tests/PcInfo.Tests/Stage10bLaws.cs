using System.Windows;
using System.Diagnostics;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using PcInfo.Core.Gpu;
using PcInfo.Core.Sensors;
using PcInfo.Core.Video;
using PcInfo.Platform;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 10, вторая часть: одинаковые таблицы и карточка общего балла, абсолютные баллы, трассировка лучей, сцены
/// реального времени и окно сцены, видео, DPC, разбор «температура в начале выше».
/// </summary>
[Collection("wpf")]
public class Stage10bLaws
{
    private static BenchRecord Rec(string id, int minute, params (string K, double V)[] m) =>
        new(id, new DateTime(2026, 12, 12, 10, minute, 0), m.ToDictionary(x => x.K, x => x.V));

    [Fact]
    public void Таблицы_заголовки_с_единицами_подписи_есть_в_словаре()
    {
        foreach (var spec in BenchTables.All)
            foreach (var lang in new[] { Lang.Ru, Lang.En })
            {
                Assert.NotEqual(spec.FirstColumnKey, Strings.T(spec.FirstColumnKey, lang));
                foreach (var c in spec.Columns)
                {
                    Assert.NotEqual(c.TitleKey, Strings.T(c.TitleKey, lang));
                    var h = BenchTables.Header(c, lang);
                    if (c.Unit != CellUnit.Count) Assert.EndsWith(", " + BenchTables.UnitText(c.Unit, lang), h);
                }
                foreach (var r in spec.Rows)
                {
                    if (!r.Label.StartsWith('=')) Assert.NotEqual(r.Label, Strings.T(r.Label, lang));
                    Assert.Equal(spec.Columns.Count, r.Keys.Count);
                    var keys = r.Keys.Where(k => k is not null).ToList();
                    Assert.Equal(keys.Count, keys.Distinct().Count());
                }
            }
    }

    [Fact]
    public void Карточки_и_таблицы_берут_цвета_темы_во_всех_темах()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness(demoResults: true);
            try
            {
                foreach (var theme in PcInfo.Core.Settings.ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    ui.Render(AppPage.Tests, 1280, 800);
                    var cardBg = ((System.Windows.Media.SolidColorBrush)Application.Current.FindResource("CardBg")).Color;
                    var cards = Stage10Laws.All<System.Windows.Controls.Border>(ui.Root).Where(b => b.Style == (Style)Application.Current.FindResource("Card")).ToList();
                    Assert.NotEmpty(cards);
                    Assert.All(cards, b => Assert.Equal(cardBg, ((System.Windows.Media.SolidColorBrush)b.Background).Color));
                    var tables = Stage10Laws.All<PcInfo.App.Controls.ResultTableView>(ui.Root).Where(t => t.Grid is not null).ToList();
                    Assert.NotEmpty(tables);
                    foreach (var t in tables)
                        foreach (var tb in Stage10Laws.All<System.Windows.Controls.TextBlock>(t.Grid!))
                            if (System.Windows.Controls.Grid.GetColumn(tb.Parent as UIElement ?? tb) > 0 && tb.Parent is System.Windows.Controls.StackPanel)
                                Assert.Equal(TextAlignment.Right, tb.TextAlignment); // числа вправо
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    [Fact]
    public void Таблица_прошлый_прогон_серым_и_строки_без_чисел_скрыты()
    {
        var spec = BenchTables.Disk;
        Assert.Null(BenchTables.Build(spec, null, null, Lang.Ru));
        var old = Rec("disk", 1, ("disk.seq.read", 3.0e9), ("disk.seq.write", 2.5e9));
        var only = BenchTables.Build(spec, null, old, Lang.Ru)!;
        Assert.True(only.PrevOnly);
        Assert.Equal(BenchTables.PrevCaption(old.When, Lang.Ru), only.PrevCaption);
        Assert.Single(only.Rows); // 4K без чисел - строки нет
        Assert.All(only.Rows.SelectMany(r => r), c => Assert.Null(c.Prev));
        Assert.Equal("3000", only.Rows[0][2].Text); // 3e9 Б/с = 3000 МБ/с, единица в заголовке, не в ячейке
        var cur = Rec("disk", 2, ("disk.seq.read", 3.3e9), ("disk.seq.write", 2.4e9), ("disk.rnd.read", 60e6));
        var t = BenchTables.Build(spec, cur, old, Lang.Ru)!;
        Assert.False(t.PrevOnly);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("3000", t.Rows[0][2].Prev);
        Assert.Equal("3300", t.Rows[0][2].Text);
        Assert.Equal(BenchTables.Dash, t.Rows[1][4].Text); // IOPS не мерили - прочерк
        Assert.Equal(spec.Columns.Count + 1, t.Headers.Count);
        // знаков меньше у больших чисел
        Assert.Equal(Units.Number(3.52, 2, Lang.Ru), BenchTables.Format(3.52e9, CellUnit.GBps, Lang.Ru));
        // 12.12 q3: на круглых 35,2 и 352 мутант «всегда 2 знака» выживал (лишние нули Units.Number не пишет) - берём некруглые
        Assert.Equal("35,3", BenchTables.Format(35.27e9, CellUnit.GBps, Lang.Ru));
        Assert.Equal("352", BenchTables.Format(352.46e9, CellUnit.GBps, Lang.Ru));
        Assert.Equal(BenchTables.Dash, BenchTables.Format(double.NaN, CellUnit.Fps, Lang.Ru));
    }

    [Fact]
    public void История_этот_прогон_только_из_сеанса_а_прошлый_перед_ним()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PcInfo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "h.json");
        try
        {
            var h1 = new BenchHistory(path);
            h1.Add(Rec("cpu.stress.int", 1, ("cpu.ops", 1)));
            h1.Add(Rec("cpu.stress.float", 2, ("cpu.ops", 2)));
            var h2 = new BenchHistory(path); // новый сеанс: записи из файла - прошлые
            var (c0, p0) = h2.CurrentAndPrevious("cpu.stress");
            Assert.Null(c0);
            Assert.Equal(2, p0!.Metrics["cpu.ops"]);
            var added = 0;
            h2.Added += _ => added++;
            h2.Add(Rec("cpu.stress.mixed", 3, ("cpu.ops", 3)));
            var (c1, p1) = h2.CurrentAndPrevious("cpu.stress");
            Assert.Equal(3, c1!.Metrics["cpu.ops"]);
            Assert.Equal(2, p1!.Metrics["cpu.ops"]);
            Assert.Equal(1, added);
            Assert.Equal((null, null), h2.CurrentAndPrevious("cpu.stres")); // не префикс через точку - не тот тест
        }
        finally { try { Directory.Delete(dir, true); } catch { /* временная папка закона */ } }
    }

    [Fact]
    public void Карточка_общего_балла_полоски_доли_и_сравнение_с_прошлым()
    {
        var a = Rec(ScoreCard.FullId, 1, ("mem.ram.read", 30e9), ("disk.seq.read", 3e9), ("gpu.fp32", 20000));
        var b = Rec(ScoreCard.FullId, 2, ("mem.ram.read", 33e9), ("disk.seq.read", 3e9), ("gpu.fp32", 20000), ("score.int.1", 1000));
        var q = Rec(ScoreCard.QuickId, 3, ("mem.ram.read", 10e9));
        var (latest, prev) = ScoreCard.Pick(new[] { a, b });
        Assert.Same(b, latest);
        Assert.Same(a, prev);
        var card = ScoreCard.Build(latest, prev, Lang.Ru)!;
        Assert.Equal(4, card.Bars.Count);
        Assert.Equal(1, card.Bars.Sum(x => x.Fraction), 9);
        Assert.Contains("+", card.PrevLine); // стало больше
        Assert.False(card.IsQuick);
        var (l2, p2) = ScoreCard.Pick(new[] { a, b, q });
        Assert.Same(q, l2);
        Assert.Null(p2); // быстрый с полным не сравнивается
        Assert.True(ScoreCard.Build(l2, null, Lang.En)!.IsQuick);
        Assert.Null(ScoreCard.Build(null, null, Lang.Ru));
        Assert.Equal(Units.Number(-50, 1, Lang.Ru) + " %", ScoreCard.Change(200, 100, Lang.Ru));
        Assert.Equal("", ScoreCard.Change(0, 100, Lang.Ru));
    }

    [Fact]
    public void Трассировка_процессор_и_видеокарта_сходятся_и_повторяемы()
    {
        var req = new RayRequest(48, 27, 100, 48);
        var cpu = RayTracer.RenderCpu(req, 4, CancellationToken.None);
        var again = RayTracer.RenderCpu(req, 2, CancellationToken.None);
        Assert.Equal(cpu.MeanLuminance, again.MeanLuminance, 9); // тот же генератор - та же картинка при любом числе потоков
        var gpu = new D3D11Bench().RayTrace(IGpuBench.Warp, req, CancellationToken.None);
        Assert.Equal(48, gpu.SamplesPerPixel);
        Assert.True(Math.Abs(gpu.MeanLuminance / cpu.MeanLuminance - 1) < 0.03, $"cpu {cpu.MeanLuminance} gpu {gpu.MeanLuminance}");
        Assert.Equal(48L * 48 * 27, cpu.Samples);
        // картинка проявляется: сэмплов на пиксель всё больше, картинка нужного размера
        var spp = new List<int>();
        RayTracer.RenderCpu(new RayRequest(16, 9, 0.6, 1 << 20), 2, CancellationToken.None, im => { spp.Add(im.SamplesPerPixel); Assert.Equal(16 * 9 * 4, im.Bgra.Length); });
        Assert.True(spp.Count >= 2 && spp.SequenceEqual(spp.OrderBy(x => x)) && spp.Distinct().Count() == spp.Count, string.Join(",", spp));
        Assert.Equal(0, RayTracer.ToByte(0, 0));
        Assert.Equal(255, RayTracer.ToByte(1e9f, 1));
    }

    [Fact]
    public void Сцены_рисуют_не_пустой_кадр()
    {
        var b = new D3D11Bench();
        for (var s = 0; s < GpuMath.Scenes.Length; s++)
        {
            var img = b.SceneFrame(IGpuBench.Warp, new SceneRequest(s, 160, 90, 0), 6);
            var lum = Enumerable.Range(0, 160 * 90).Select(i => 0.3 * img[i * 4] + 0.59 * img[i * 4 + 1] + 0.11 * img[i * 4 + 2]).ToList();
            var mean = lum.Average();
            var sd = Math.Sqrt(lum.Average(x => (x - mean) * (x - mean)));
            Assert.True(mean > 3 && sd > 4, $"{GpuMath.Scenes[s]}: среднее {mean:F1}, разброс {sd:F1}");
        }
    }

    [Fact]
    public void Видео_пропуски_монотонны_и_без_видеоблока_честная_пометка()
    {
        var r = new Random(1010);
        for (var i = 0; i < 2000; i++)
        {
            var src = r.NextDouble() * 120 + 1;
            var a = r.NextDouble() * 300;
            var b = a + r.NextDouble() * 50;
            Assert.True(VideoMath.DroppedPercent(b, src) <= VideoMath.DroppedPercent(a, src));
            Assert.InRange(VideoMath.DroppedPercent(a, src), 0, 100);
        }
        Assert.Equal(0, VideoMath.DroppedPercent(60, 60));
        Assert.Equal(50, VideoMath.DroppedPercent(30, 60), 9);
        Assert.Equal(100, VideoMath.DroppedPercent(0, 60));
        Assert.Equal(0, VideoMath.DroppedPercent(10, 0));
        // async-модели: запуск на потоке WPF, ожидание - с потока закона (изнутри WpfRunner.Run продолжения не дойдут)
        var ui = WpfRunner.Invoke(() => new UiHarness());
        var ui2 = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var v = ui.Vm.Video;
            WpfRunner.Run(() => { v.GpuFrames = v.CpuFrames = 10; v.DecodeSeconds = 0.01; });
            var e1 = WpfRunner.Invoke(() => v.RunEncodeAsync());
            Assert.True(WpfRunner.WaitFor(() => e1.IsCompleted) && e1.Result);
            var d1 = WpfRunner.Invoke(() => v.RunDecodeAsync());
            Assert.True(WpfRunner.WaitFor(() => d1.IsCompleted) && d1.Result);
            WpfRunner.Run(() =>
            {
                var enc = ui.Vm.Tables.VideoEncode.Table!;
                Assert.Equal(4, enc.Rows.Count);
                var dec = ui.Vm.Tables.VideoDecode.Table!;
                Assert.Equal(4, dec.Rows.Count);
                Assert.Equal(Units.Number(700.0 / 9, 0, Loc.Instance.Lang), dec.Rows[2][1].Text); // 9 потоков делят видеоблок
                Assert.Equal(Units.Number(0, 1, Loc.Instance.Lang), dec.Rows[2][2].Text);          // 78 кадр/с на 60 - успевает
            });
            // без видеоблока: строки видеокарты нет, пометка честная, процессор считается
            var v2 = ui2.Vm.Video;
            WpfRunner.Run(() => { ((FakeVideoBench)ui2.Vm.Services.Video!).HasHw = false; v2.GpuFrames = v2.CpuFrames = 10; v2.DecodeSeconds = 0.01; });
            var e2 = WpfRunner.Invoke(() => v2.RunEncodeAsync());
            Assert.True(WpfRunner.WaitFor(() => e2.IsCompleted) && e2.Result);
            // пометка «аппаратного кодировщика нет - пропущено» у строк видеокарты (выживший q5 «без кодировщика - без пометки»)
            WpfRunner.Run(() => Assert.Contains(Strings.F("Video.SkipNoHw", Loc.Instance.Lang, Strings.T("Video.H264", Loc.Instance.Lang) + " · " + Strings.T("Video.Gpu", Loc.Instance.Lang)), v2.Status));
            var d2 = WpfRunner.Invoke(() => v2.RunDecodeAsync());
            Assert.True(WpfRunner.WaitFor(() => d2.IsCompleted) && d2.Result);
            WpfRunner.Run(() =>
            {
                var gpuName = Strings.T("Video.H264", Loc.Instance.Lang) + " · " + Strings.T("Video.Gpu", Loc.Instance.Lang);
                Assert.Contains(Strings.T("Video.NoHwDecoder", Loc.Instance.Lang), v2.Status);
                Assert.Single(ui2.Vm.Tables.VideoDecode.Table!.Rows);
                Assert.Equal(2, ui2.Vm.Tables.VideoEncode.Table!.Rows.Count);
                Assert.DoesNotContain(gpuName, string.Join(" ", ui2.Vm.Tables.VideoEncode.Table!.Rows.Select(r => r[0].Text)));
            });
        }
        finally { WpfRunner.Run(() => { ui.Close(); ui2.Close(); }); }
    }

    [Fact]
    public void DPC_по_драйверам_разбивка_и_перцентили()
    {
        var drivers = new[] { new DriverImage(0x1000, "a.sys"), new DriverImage(0x5000, "c.sys"), new DriverImage(0x3000, "b.sys") };
        var sorted = drivers.OrderBy(d => d.Base).ToList();
        var r = new Random(1011);
        for (var i = 0; i < 2000; i++)
        {
            var addr = (ulong)r.Next(0, 0x7000);
            var linear = sorted.LastOrDefault(d => d.Base <= addr).Name ?? DpcStats.Unknown;
            Assert.Equal(linear, DpcStats.DriverOf(addr, sorted));
        }
        var ev = Enumerable.Range(0, 3000).Select(i => new DpcEvent((ulong)r.Next(0x1000, 0x6000), r.NextDouble() * 2000, i % 10 == 0))
            .Append(new DpcEvent(0x1000, double.NaN, false)).Append(new DpcEvent(0x1000, -5, false)).ToList();
        var res = DpcStats.Aggregate(ev, drivers, 3);
        Assert.Equal(300, res.Interrupts);
        Assert.Equal(2700, res.Count);
        Assert.Equal(res.Count, res.Buckets.Sum());
        Assert.True(res.MeanUs <= res.P99Us && res.P99Us <= res.MaxUs);
        Assert.Equal(res.Count, res.Drivers.Sum(d => d.Count));
        Assert.True(res.Drivers.Zip(res.Drivers.Skip(1)).All(p => p.First.MaxUs >= p.Second.MaxUs));
        Assert.Equal(0, DpcStats.Bucket(9.99));
        Assert.Equal(5, DpcStats.Bucket(1000));
        var empty = DpcStats.Aggregate(Array.Empty<DpcEvent>(), drivers, 1);
        Assert.Equal(0, empty.MaxUs);
        Assert.Equal(0.001, DpcStats.Metrics(new DpcResult(1, 0, 1, 1, 1, new int[6], Array.Empty<DriverDpc>(), 1))["dpc.max.ms"], 9);
    }

    private sealed class FakeDpc : IDpcSource
    {
        public DpcUnavailable? Fail { get; init; }
        public DpcResult Measure(double seconds, CancellationToken ct) => Fail is { } f ? throw new DpcUnavailableException(f, "x")
            : DpcStats.Aggregate(new[] { new DpcEvent(0x1000, 120, false), new DpcEvent(0x1000, 30, false) }, new[] { new DriverImage(0x1000, "ndis.sys") }, seconds);
    }

    [Fact]
    public void DPC_в_задержках_от_администратора_а_без_прав_пометка()
    {
        foreach (var (admin, src, expectKey) in new (bool, IDpcSource?, string?)[]
                 { (false, new FakeDpc(), "Lat.DpcAdmin"), (true, new FakeDpc(), null), (true, new FakeDpc { Fail = DpcUnavailable.KernelLoggerBusy }, "Lat.DpcBusy") })
        {
            var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { Dpc = src, IsAdmin = () => admin };
            var vm = WpfRunner.Invoke(() => new MainViewModel(services, PcInfo.Core.Settings.AppSettings.Default));
            try
            {
                WpfRunner.Run(() => { vm.Perf.LatencySleeps = 5; vm.Perf.LatencySpinSeconds = 0.05; });
                var t = WpfRunner.Invoke(() => vm.Perf.RunLatencyAsync());
                Assert.True(WpfRunner.WaitFor(() => t.IsCompleted));
                WpfRunner.Run(() =>
                {
                    if (expectKey is not null) Assert.Equal(Strings.T(expectKey, Loc.Instance.Lang), vm.Perf.DpcText);
                    else
                    {
                        Assert.Contains("ndis.sys", vm.Perf.DpcText);
                        Assert.Equal(0.12, vm.BenchHistory.Records[^1].Metrics["dpc.max.ms"], 9);
                        Assert.Equal(3, vm.Tables.Latency.Table!.Rows.Count);
                    }
                });
            }
            finally { WpfRunner.Run(vm.Dispose); }
        }
    }

    [Fact]
    public void Температура_в_начале_разбор_причин()
    {
        IReadOnlyList<SensorPoint> Ser(Func<double, double> f, double seconds = 120) =>
            Enumerable.Range(0, (int)(seconds * 2)).Select(i => new SensorPoint(i * 0.5 + 100, f(i * 0.5))).ToList();
        var hump = Ser(t => t < 20 ? 60 + t * 1.5 : Math.Max(78, 90 - (t - 20) * 0.6));
        var flatFan = Ser(_ => 1200);
        var lateFan = Ser(t => t < 25 ? 700 : 1300);
        var flatClock = Ser(_ => 4500);
        var boost = Ser(t => t < 15 ? 4650 : 4400);
        Assert.Equal(TempStartCause.FansLate, TempStart.Analyze(hump, lateFan, flatClock).Cause);
        Assert.Equal(TempStartCause.BoostThenLimit, TempStart.Analyze(hump, flatFan, boost).Cause);
        Assert.Equal(TempStartCause.FansAndBoost, TempStart.Analyze(hump, lateFan, boost).Cause);
        Assert.Equal(TempStartCause.SensorSpike, TempStart.Analyze(hump, flatFan, flatClock).Cause);
        var flat = TempStart.Analyze(Ser(t => 70 + Math.Min(t, 10)), lateFan, boost);
        Assert.False(flat.Overshoot);
        Assert.Null(TempStart.Explain(flat, Lang.Ru));
        Assert.Equal(TempStartCause.NoData, TempStart.Analyze(Ser(_ => 70, 10), flatFan, flatClock).Cause);
        Assert.Equal(TempStartCause.NoData, TempStart.Analyze(Array.Empty<SensorPoint>(), flatFan, flatClock).Cause);
        var r = TempStart.Analyze(hump, lateFan, flatClock);
        Assert.True(r.PeakC > r.SettledC + TempStart.MinRiseC);
        Assert.Contains(Units.Number(700, 0, Lang.Ru), TempStart.Explain(r, Lang.Ru));
        // без вентиляторов и частоты - всплеск датчика, а не выдуманная причина
        Assert.Equal(TempStartCause.SensorSpike, TempStart.Analyze(hump, Array.Empty<SensorPoint>(), Array.Empty<SensorPoint>()).Cause);
    }
}

/// <summary>
/// Закон показа сцены в окне меряет кадры в секунду и хэндлы всего процесса - он идёт в коллекции «memory» (без
/// параллельных классов): 13.12 q21 рядом шли другие классы законов, Warp делил с ними ядра, и показ «отнимал» 10-15 %.
/// Имя начинается с Stage10bLaws - фильтр мутантов этапа 10 его по-прежнему берёт.
/// </summary>
[Collection("memory")]
public class Stage10bLawsSerial
{
    [Fact]
    public void Показ_сцены_в_окне_не_меняет_баллы_больше_5_процентов_и_окно_20_раз_без_утечек()
    {
        var b = new D3D11Bench();
        // 13.12 q21: на 96x54 кадр Warp почти ничего не стоит, и показ (до 60 раз в секунду, копия в окно и сборка DWM на тех же
        // ядрах процессора) отнимал 10-15 % при фоновой нагрузке соседей (55 против 65, 66 против 74) - закон мерил цену Warp-показа,
        // а не сам показ. В программе кадр считает видеокарта и показ рядом с ним ничтожен. 192x108 - кадр в 4 раза тяжелее, показов
        // в 4 раза меньше (не чаще кадров): доля показа падает в ~16 раз, как в настоящей программе.
        var req = new SceneRequest(0, 192, 108, 0.6);
        double Fps(ISceneView? v) => GpuMath.Frames(b.RenderScene(IGpuBench.Warp, req, CancellationToken.None, null, v)).AvgFps;
        WpfRunner.Run(() =>
        {
            TestsView.OffscreenScenes = true;
            Fps(null); // прогрев
            var shown = new List<double>();
            var hidden = new List<double>();
            // 13.12 q21: медиана из 3 под нагрузкой соседей (Warp считает на процессоре, главная рендерила в Blender) гуляла на 12 %
            // сама по себе (без показа 65, 58, 59) - закон падал без вины окна. Теперь 5 пар через одну и лучший из каждого ряда:
            // чужая нагрузка только отнимает кадры, лучший замер ближе всего к настоящей скорости. Показ быстрее - не ошибка.
            for (var i = 0; i < 5; i++)
            {
                hidden.Add(Fps(null));
                var w = TestsView.OpenScene(null, false);
                w.SetTitle("закон");
                try { shown.Add(Fps(w)); }
                finally { ((ISceneHost)w).Close(); }
            }
            // окно действительно показывает кадр: картинка не пустая, в левом верхнем углу - тёмная плашка с белой надписью
            D3D11Bench.CaptureShown = true;
            var cw = TestsView.OpenScene(null, false);
            cw.SetTitle("закон");
            try { Fps(cw); }
            finally { ((ISceneHost)cw).Close(); D3D11Bench.CaptureShown = false; }
            var (img, iw, ih) = D3D11Bench.LastShown!.Value;
            Assert.True(iw >= 200 && ih >= 100, $"{iw}x{ih}");
            byte Lum(int x, int y) => (byte)((img[(y * iw + x) * 4] + img[(y * iw + x) * 4 + 1] * 2 + img[(y * iw + x) * 4 + 2]) / 4);
            var plate = Enumerable.Range(14, 180).SelectMany(x => Enumerable.Range(14, 40).Select(y => Lum(x, y))).ToList();
            Assert.True(plate.Count(v => v > 200) > 30, "белой надписи FPS нет");
            Assert.True(plate.Count(v => v < 40) > plate.Count / 3, "тёмной плашки под надписью нет");
            var scene = Enumerable.Range(0, iw).Select(x => Lum(x, ih - 20)).ToList();
            Assert.True(scene.Max() - scene.Min() > 10, "в окне пусто");
            Assert.True(shown.Max() / hidden.Max() >= 0.95, $"с показом {string.Join(",", shown.Select(x => x.ToString("F0")))}, без {string.Join(",", hidden.Select(x => x.ToString("F0")))}");
            int Handles()
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                using var p = Process.GetCurrentProcess();
                return p.HandleCount;
            }
            // Голое окно WPF в этой проверке само оставляет ~4 хэндла на открытие (проба: plain 740 -> 833 за 20 раз),
            // поэтому закон сравнивает окно сцены с обычным окном: своё (дочернее окно, цепочка кадров) - не больше +10.
            List<int> Series(Func<int, Window> open)
            {
                var l = new List<int>();
                for (var i = 0; i < 20; i++)
                {
                    var w = open(i);
                    w.Close();
                    for (var k = 0; k < 5; k++) { WpfRunner.Pump(); Thread.Sleep(10); }
                    l.Add(Handles());
                }
                return l;
            }
            var plain = Series(_ => { var w = new Window { Left = -20000, Top = -20000, Width = 480, Height = 270, ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual }; w.Show(); return w; });
            var scenes = Series(i =>
            {
                var w = TestsView.OpenScene(null, i % 2 == 0);
                Assert.True(w.IsOpen && w.Hwnd != 0);
                Assert.Contains("FPS", w.Overlay(120, 8.3));
                return w;
            });
            // шаг роста за открытие (медиана - сборщик мусора иногда отдаёт сразу пачку): у окна сцены не больше, чем у обычного, +1
            static int Step(List<int> v) => v.Zip(v.Skip(1), (a, b) => b - a).OrderBy(x => x).ElementAt(v.Count / 2);
            Assert.True(Step(scenes) <= Step(plain) + 1, $"окно сцены: {string.Join(",", scenes)}; обычное окно: {string.Join(",", plain)}");
        });
    }
}
