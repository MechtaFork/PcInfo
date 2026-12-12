using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 10 (Алексей 30.10, проверка сборки после этапов 6-9): ошибки раздела «Тесты» и его переделка.</summary>
[Collection("wpf")]
public class Stage10Laws
{
    internal static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is T t) yield return t;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    /// <summary>Щелчок мышью по кнопке: OnClick (команда и событие), как у настоящей мыши.</summary>
    internal static void Click(ButtonBase b) =>
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(b, null);

    // «выбрано 5 мин - стресс CPU шёл 120 с»: срок, выбранный щелчком по кнопке, доходит до самого теста.
    [Fact]
    public void Срок_стресса_выбранный_щелчком_доходит_до_теста()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Tests, 1280, 800);
                foreach (var group in new[] { "stresstime", "gpustresstime" })
                {
                    var chips = All<RadioButton>(ui.Root).Where(r => r.GroupName == group).ToList();
                    Assert.True(chips.Count >= 4, group);
                    foreach (var chip in chips)
                    {
                        Click(chip);
                        var key = ((ChoiceOption)chip.DataContext).Key;
                        var want = key == "0" ? (TimeSpan?)null : TimeSpan.FromMinutes(int.Parse(key));
                        var got = group == "stresstime" ? ui.Vm.Stress.SelectedDuration : ui.Vm.Gpu.SelectedDuration;
                        Assert.Equal(want, got);
                        if (group == "stresstime")
                        {
                            // и до самого стресса: сессия идёт ровно выбранный срок (было: 5 мин в кнопке, 120 с в тесте)
                            ui.Vm.Stress.Threads = 1;
                            ui.Vm.Stress.Start();
                            try { Assert.Equal(want, ui.Vm.Stress.Session!.Duration); }
                            finally { ui.Vm.Stress.Stop(); }
                        }
                        Assert.Single(chips, c => ((ChoiceOption)c.DataContext).IsChecked);
                    }
                }
            }
            finally { ui.Close(); }
        });
    }
}

[Collection("wpf")]
public class Stage10GateLaws
{
    // «тесты можно запускать ПАРАЛЛЕЛЬНО - нельзя»: при любом порядке нажатий идёт не больше одного теста, остальные
    // кнопки бледные, сверху подсказка; после Стоп снова можно любой.
    [Fact]
    public void Одновременно_не_больше_одного_теста_при_любом_порядке_нажатий()
    {
        // асинхронные тесты доделываются на потоке WPF - ждать их можно только с потока теста (грабля этапов 6-9)
        var ui = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var vm = ui.Vm;
            WpfRunner.Run(() => { vm.Stress.Threads = 1; vm.Stress.Priority = ThreadPriority.BelowNormal; vm.FullRun.StressTime = TimeSpan.FromMinutes(10); });
            var starts = new (string Name, Action Go, Action Stop)[]
            {
                ("cpu.stress", () => vm.Stress.Start(), () => vm.Stress.Stop()),
                ("gpu", () => vm.Gpu.StartStress(false), () => vm.Gpu.StopStress()),
                ("perf", () => _ = vm.Perf.RunLatencyAsync(), () => vm.Perf.Cancel()),
                ("tests", () => _ = vm.Tests.RunMemoryAsync(), () => vm.Tests.Cancel()),
                ("full", () => _ = vm.FullRun.RunAsync(), () => vm.FullRun.Cancel()),
            };
            var r = new Random(1012);
            for (var round = 0; round < 10; round++)
            {
                var order = starts.OrderBy(_ => r.Next()).ToList();
                WpfRunner.Run(() =>
                {
                    // все нажатия подряд, без передышки диспетчеру: первый успел начаться, остальные упираются в замок
                    foreach (var s in order) s.Go();
                    var running = vm.Gate.RunningNames;
                    Assert.True(running.Count == 1 || running.Count == 2 && running.Contains("full"), $"идут сразу: {string.Join(", ", running)}");
                    Assert.Equal(order[0].Name, vm.Gate.Running);
                    Assert.False(string.IsNullOrEmpty(vm.Gate.BusyText));
                    foreach (var (can, name) in new[] { (vm.Stress.CanStart, "cpu.stress"), (vm.Gpu.CanStart, "gpu"), (vm.Perf.CanStart, "perf"), (vm.Tests.CanStart, "tests"), (vm.FullRun.CanStart, "full") })
                        Assert.False(can, name + ": кнопка запуска доступна, пока идёт " + order[0].Name);
                    foreach (var s in starts) s.Stop();
                });
                Assert.True(WpfRunner.WaitFor(() => { vm.Gpu.Tick(); return vm.Gate.IsIdle; }, 20000), "после Стоп всё стоит: " + WpfRunner.Invoke(() => string.Join(", ", vm.Gate.RunningNames)));
                WpfRunner.Run(() =>
                {
                    Assert.True(vm.Stress.CanStart && vm.Gpu.CanStart && vm.Perf.CanStart && vm.Tests.CanStart && vm.FullRun.CanStart);
                    Assert.Equal("", vm.Gate.BusyText);
                });
            }
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    // Срок, выбранный кнопкой, доходит до самого теста; прогон кончается через свой срок (±1 с).
    [Fact]
    public void Длительность_стресса_равна_выбранной()
    {
        var ui = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var st = ui.Vm.Stress;
            WpfRunner.Run(() =>
            {
                Assert.Equal(new[] { 2, 5, 15, 30, 0 }, StressViewModel.DurationMinutes);
                Assert.Equal(TimeSpan.FromMinutes(5), st.SelectedDuration); // по умолчанию
                foreach (var d in st.Durations)
                {
                    st.SelectDurationCommand.Execute(d);
                    Assert.Equal(d.Key == "0" ? null : TimeSpan.FromMinutes(int.Parse(d.Key)), st.SelectedDuration);
                }
                st.SelectDurationCommand.Execute(st.Durations[0]);
                st.Threads = 1;
                st.Priority = ThreadPriority.BelowNormal;
                st.Start();
                Assert.Equal(TimeSpan.FromMinutes(2), st.RunningDuration);
                st.Stop();
                st.DurationOverride = TimeSpan.FromSeconds(2);
                st.Start();
            });
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(WpfRunner.WaitFor(() => { WpfRunner.Run(st.Tick); return !st.IsRunning; }, 10000));
            Assert.InRange(sw.Elapsed.TotalSeconds, 1.0, 3.0);
            WpfRunner.Run(() => Assert.InRange(ui.Vm.BenchHistory.Records[^1].Metrics["cpu.seconds"], 1.9, 3.0));
        }
        finally { WpfRunner.Run(() => { ui.Vm.Stress.DurationOverride = null; ui.Close(); }); }
    }

    // Вкладки раздела: каждая часть - ровно на одной вкладке; на вкладке видны только её части; каждая вкладка читаема
    // (кегль, контраст, обрезка, наложения) в широком и узком окне, в тёмной, светлой и ретро-теме.
    [Fact]
    public void Вкладки_раздела_тестов_показывают_свои_части_и_читаемы()
    {
        WpfRunner.Run(() =>
        {
            Assert.Equal(new[] { "all", "cpu", "gpu", "mem", "disk", "lat" }, TestsViewModel.TabKeys);
            Assert.All(TestsViewModel.SectionTab.Values, t => Assert.Contains(t, TestsViewModel.TabKeys));
            Assert.All(TestsViewModel.TabKeys, t => Assert.Contains(t, TestsViewModel.SectionTab.Values));
            var ui = new UiHarness(demoResults: true); // таблицы и карточка балла заполнены - их читаемость тоже
            var problems = new List<string>();
            try
            {
                foreach (var theme in new[] { "EmeraldGlass", "Cotton", "Retro95" })
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var tab in ui.Vm.Tests.Tabs)
                    {
                        ui.Vm.Tests.SelectTabCommand.Execute(tab);
                        Assert.Single(ui.Vm.Tests.Tabs, t => t.IsChecked);
                        foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                        {
                            var bmp = ui.Render(AppPage.Tests, w, h);
                            var view = (FrameworkElement)ui.Window.FindName("TestsPage");
                            foreach (var (name, t) in TestsViewModel.SectionTab)
                            {
                                var e = (FrameworkElement)view.FindName(name)!;
                                Assert.Equal(t == tab.Key ? Visibility.Visible : Visibility.Collapsed, e.Visibility);
                            }
                            problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"{theme}-{tab.Key}-{w}x{h}"));
                            ViewChecks.Save(bmp, $"tests-{theme}-{tab.Key}-{w}x{h}");
                        }
                    }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(40)));
        });
    }

    // Быстрый прогон: те же шаги, стрессы по 30 с; в истории - отдельным тестом, полный прогон своих 2 мин не теряет.
    [Fact]
    public void Быстрый_прогон_стрессы_по_30_с_и_отдельная_запись()
    {
        var ui = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var vm = ui.Vm;
            TimeSpan? seen = null;
            var task = WpfRunner.Invoke(() =>
            {
                vm.Stress.Threads = 1;
                vm.Stress.Priority = ThreadPriority.BelowNormal;
                var t = vm.FullRun.RunQuickAsync();
                seen = vm.Stress.RunningDuration;
                Assert.True(vm.FullRun.IsQuick);
                vm.FullRun.Cancel();
                return t;
            });
            Assert.True(WpfRunner.WaitFor(() => task.IsCompleted, 20000));
            WpfRunner.Run(() =>
            {
                Assert.Equal(FullRunViewModel.QuickStressTime, seen);
                Assert.Equal(TimeSpan.FromSeconds(30), FullRunViewModel.QuickStressTime);
                Assert.False(vm.FullRun.IsQuick);
                Assert.Equal(TimeSpan.FromMinutes(2), vm.FullRun.StressTime);
            });
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    // «FPS/температура начинались из середины»: новый прогон видеокарты начинается с нуля и окно графиков фиксированное.
    [Fact]
    public void Графики_нового_прогона_с_нуля_окно_как_в_Диспетчере_задач()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var g = ui.Vm.Gpu;
                g.StartStress(false);
                for (var t = 0.0; t <= 90; t += 0.5) ui.Vm.Sensors.Apply(7000 + t, Array.Empty<PcInfo.Core.Sensors.SensorReading>());
                g.Tick();
                g.StopStress();
                Assert.True(g.ChartNow > 0);
                g.StartStress(false);
                Assert.Equal(0, g.ChartNow);
                Assert.Equal(StressViewModel.ChartSeconds, g.ChartWindow);
                g.StopStress();
            }
            finally { ui.Close(); }
        });
    }
}

public class Stage10CacheLaws
{
    // Проход чтения считает сумму верно на любых длинах и данных (векторная сумма с хвостом).
    [Fact]
    public void Сумма_прохода_чтения_верна_на_любой_длине()
    {
        var r = new Random(3010);
        for (var i = 0; i < 400; i++)
        {
            var a = new long[r.Next(0, 300)];
            for (var k = 0; k < a.Length; k++) a[k] = r.NextInt64(-1_000_000_000_000, 1_000_000_000_000);
            long want = 0;
            foreach (var x in a) want += x;
            Assert.Equal(want, PcInfo.Core.Bench.CacheBench.Sum(a));
        }
    }

    // Алексей 30.10: «чтение L1/L2 (32/36 ГБ/с) меньше записи (124/93) - ошибка замера». На настоящем процессоре чтение
    // L1 не меньше половины записи (у Zen 3 оно не медленнее); лучший из восьми замеров - под нагрузкой соседей.
    // Kind=Perf (q5 12.12): под coverlet каждое чтение обвешано счётчиками ветвей - чтение/запись 0,05, замер теряет смысл.
    [Fact]
    [Trait("Kind", "Perf")]
    public void Чтение_кэша_L1_не_в_разы_медленнее_записи()
    {
        // 12.12 q3: прогон под Idle, соседи с обычным приоритетом вытесняли то чтение, то запись - отношение одного замера
        // падало до 0,21. Вытеснение только занижает скорость: берём лучшее чтение и лучшую запись по всем попыткам.
        double read = 0, write = 0, best = 0;
        for (var attempt = 0; attempt < 12 && best < 0.6; attempt++)
        {
            var res = PcInfo.Core.Bench.CacheBench.Run(PcInfo.Core.Bench.CacheBench.Plan(32 * 1024, 512 * 1024, 4L << 20, null, ramBytes: 32L << 20).Take(1).ToList(),
                0.05, new PcInfo.Core.Bench.StopwatchClock(), null, CancellationToken.None, 20_000);
            read = Math.Max(read, res[0].ReadBps);
            write = Math.Max(write, res[0].WriteBps);
            best = read / write;
        }
        Assert.True(best >= 0.6, $"чтение L1 / запись = {best:F2}");
    }
}
