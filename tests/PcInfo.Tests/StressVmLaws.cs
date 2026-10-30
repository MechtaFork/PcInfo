using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 6 в окне: стресс с поддельными датчиками - итог, история, сравнение, Стоп, вид.</summary>
[Collection("wpf")]
public class StressVmLaws
{
    /// <summary>Кадр «процессор под нагрузкой»: частота с t=60 падает на 13 %, температура упирается в 95 °C.</summary>
    internal static IReadOnlyList<SensorReading> Frame(double t) => SensorFrame.Normalize(new SensorReading?[]
    {
        new("/cpu/load/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 100),
        new("/cpu/clock/1", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core #1", SensorKind.Clock, t < 60 ? 4500 : 3900),
        new("/cpu/temp/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core (Tctl/Tdie)", SensorKind.Temperature, Math.Min(95, 60 + t)),
        new("/cpu/power/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Package", SensorKind.Power, 76 + (t % 3)),
    }, isAdmin: true);

    private static void RunTo(UiHarness ui, StressViewModel st)
    {
        for (var i = 0; i < 400 && st.IsRunning; i++)
        {
            st.Session?.Wait(TimeSpan.FromMilliseconds(20));
            st.Tick();
        }
        Assert.False(st.IsRunning);
    }

    [Fact]
    public void Стресс_до_срока_даёт_троттлинг_причину_историю_и_сравнение()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var st = ui.Vm.Stress;
                st.Threads = 1;
                st.Priority = ThreadPriority.BelowNormal;
                st.DurationOverride = TimeSpan.FromMilliseconds(300);
                st.Start();
                Assert.True(st.IsRunning);
                Assert.True(ui.Vm.Sensors.FastPolling);
                for (var t = 0.0; t <= 120; t += 0.5) ui.Vm.Sensors.Apply(1000 + t, Frame(t));
                Assert.True(st.HasCharts);
                Assert.Contains("°C", st.LiveText);
                RunTo(ui, st);
                Assert.False(ui.Vm.Sensors.FastPolling);
                var r = st.LastResult!;
                Assert.True(r.Throttled);
                Assert.Equal(ThrottleReason.Thermal, r.Reason);
                Assert.InRange(r.DropPercent!.Value, 10, 16);
                Assert.Equal(Strings.T("Stress.Done", Loc.Instance.Lang), st.Status);
                Assert.Contains(st.ResultRows, x => x.Value.Contains(Strings.T("Stress.Reason.Thermal", Loc.Instance.Lang)));
                Assert.Equal(Strings.T("Stress.FirstRun", Loc.Instance.Lang), st.CompareText);
                Assert.Equal("cpu.stress.Mixed", ui.Vm.BenchHistory.Records.Single().TestId);

                // Второй прогон того же теста - сравнение с первым.
                st.Start();
                for (var t = 0.0; t <= 120; t += 0.5) ui.Vm.Sensors.Apply(2000 + t, Frame(t));
                RunTo(ui, st);
                Assert.Equal(2, ui.Vm.BenchHistory.Records.Count);
                Assert.Contains("%", st.CompareText);
                Assert.Matches("(" + Strings.T("Cmp.Better", Loc.Instance.Lang) + "|" + Strings.T("Cmp.Worse", Loc.Instance.Lang) + "|"
                    + Strings.T("Cmp.Same", Loc.Instance.Lang) + ")", st.CompareText);

                // Вид: результаты в узком и широком окне без наложений и обрезки.
                foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 600.0) })
                {
                    var bmp = ui.Render(AppPage.Tests, w, h);
                    ViewChecks.Save(bmp, $"Stress-{w}");
                    Assert.Empty(ViewChecks.Problems(ui.Root, bmp, $"stress {w}"));
                }
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Стоп_без_срока_останавливает_сразу()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var st = ui.Vm.Stress;
                st.Threads = 2;
                st.Priority = ThreadPriority.BelowNormal;
                st.SelectDurationCommand.Execute(st.Durations.Single(d => d.Key == "0"));
                Assert.Null(st.SelectedDuration);
                st.SelectKindCommand.Execute(st.Kinds.Single(k => k.Key == "Integer"));
                Assert.Equal(StressKind.Integer, st.SelectedKind);
                st.Start();
                st.Start(); // второй раз - ничего
                var session = st.Session!;
                Thread.Sleep(60);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                st.Stop();
                Assert.True(sw.ElapsedMilliseconds < 1000);
                Assert.Equal(0, session.AliveThreads);
                Assert.False(st.IsRunning);
                Assert.Equal(Strings.T("Stress.Stopped", Loc.Instance.Lang), st.Status);
                // Без датчиков частоты - «не узнать», а не «троттлинга нет».
                Assert.Equal(ThrottleReason.NoData, st.LastResult!.Reason);
                Assert.Contains(st.ResultRows, x => x.Value == Strings.T("Stress.NoClock", Loc.Instance.Lang));
                st.Stop(); // уже стоит - ничего
                // Смена языка переписывает подписи выбора.
                var lang = Loc.Instance.Lang;
                ui.Vm.ToggleLang();
                Assert.Equal(Strings.T("Stress.Kind.Integer", Loc.Instance.Lang), st.Kinds[0].Text);
                ui.Vm.ToggleLang();
                Assert.Equal(lang, Loc.Instance.Lang);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Долгий_прогон_держит_ограниченное_число_точек()
    {
        var s = new BoundedSeries(100);
        var r = new Random(381);
        for (var i = 0; i < 100_000; i++)
        {
            s.Add(i * 0.5, r.Next(10) == 0 ? double.NaN : r.NextDouble() * 5000);
            Assert.True(s.Points.Count <= s.Capacity);
        }
        Assert.Equal(s.Points.OrderBy(p => p.T), s.Points);
        Assert.True(s.Points[^1].T > 49_000); // последние точки на месте
        s.Add(0, 1); // время назад - пропуск
        Assert.True(s.Points[^1].T > 49_000);
        s.Clear();
        Assert.Empty(s.Points);
        Assert.Null(s.Max);
    }
}
