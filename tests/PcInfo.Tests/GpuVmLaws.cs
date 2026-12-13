using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 8 в окне: 3D-счёт, вычисления, стресс и совместный стресс на поддельной видеокарте.</summary>
[Collection("wpf")]
public class GpuVmLaws
{
    private static void Pump(Func<bool> until, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!until() && sw.ElapsedMilliseconds < ms) { WpfRunner.Pump(); Thread.Sleep(5); }
    }

    /// <summary>Кадр видеокарты под нагрузкой: частота ядра с t=60 падает на 10 %, температура 70 °C, мощность - полка 180 Вт.</summary>
    private static IReadOnlyList<SensorReading> GpuFrame(double t) => SensorFrame.Normalize(new SensorReading?[]
    {
        new("/gpu/load/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Load, 99),
        new("/gpu/clock/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Clock, t < 60 ? 2800 : 2520),
        new("/gpu/temp/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Temperature, 70),
        new("/gpu/power/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Package", SensorKind.Power, 180),
    }, isAdmin: false);

    [Fact]
    public void Счёт_и_вычисления_строки_баллы_и_нет_FP64()
    {
        var ui = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var g = ui.Vm.Gpu;
            WpfRunner.Run(() =>
            {
                Assert.Single(g.Adapters); // программная WARP не показана, раз есть настоящая
                Assert.Equal(0, g.SelectedAdapter);
                g.SceneSeconds = 0.02;
            });
            var t = WpfRunner.Invoke(() => g.Run3DAsync());
            Assert.True(WpfRunner.WaitFor(() => t.IsCompleted));
            WpfRunner.Run(() =>
            {
                Assert.Equal(6, g.LastScenes!.Count); // 3 сцены × 1080p и 1440p
                Assert.All(g.LastScenes!, s => Assert.True(s.Stats.AvgFps > 0 && s.Score > 0));
                var table = ui.Vm.Tables.GpuScenes.Table!;
                Assert.False(table.PrevOnly);
                Assert.Equal(4, table.Rows.Count); // три сцены и сумма
                Assert.True(((FakeGpuBench)ui.Vm.Services.Gpu!).Shown > 0, "сцену показывали в окне");
                Assert.Equal("gpu.3d", ui.Vm.BenchHistory.Records[^1].TestId);
                ((FakeGpuBench)ui.Vm.Services.Gpu!).HasFp64 = false;
            });
            var c = WpfRunner.Invoke(() => g.RunComputeAsync());
            Assert.True(WpfRunner.WaitFor(() => c.IsCompleted));
            WpfRunner.Run(() =>
            {
                var row = ui.Vm.Tables.GpuCompute.Table!.Rows[0];
                Assert.Equal(BenchTables.Dash, row[2].Text); // FP64 не поддерживается - прочерк, а не ноль
                Assert.Equal(Strings.T("Tests.Done", Loc.Instance.Lang), g.Status);
            });
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    [Fact]
    public void Стресс_видеокарты_троттлинг_тем_же_анализатором_и_Стоп()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var g = ui.Vm.Gpu;
                g.StartStress(false);
                Assert.True(g.IsStressing);
                Assert.True(ui.Vm.Sensors.FastPolling);
                for (var t = 0.0; t <= 120; t += 0.5)
                {
                    ui.Vm.Sensors.Apply(5000 + t, GpuFrame(t));
                    if (t % 5 == 0) { Thread.Sleep(3); g.Tick(); }
                }
                Assert.True(g.HasCharts);
                var task = g.GpuTask!;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                g.StopStress();
                Assert.True(sw.ElapsedMilliseconds < 1000, $"Стоп {sw.ElapsedMilliseconds} мс");
                Assert.True(task.IsCompleted);
                Assert.False(g.IsStressing);
                Assert.False(ui.Vm.Sensors.FastPolling);
                Assert.True(g.LastThrottle!.Throttled);
                Assert.Equal(ThrottleReason.Power, g.LastThrottle.Reason);
                Assert.NotEqual(BenchTables.Dash, ui.Vm.Tables.GpuStress.Table!.Rows[0][1].Text); // средний FPS есть
                Assert.StartsWith(Strings.T("Stress.Throttling", Loc.Instance.Lang), g.ThrottleText);
                Assert.Equal("gpu.stress", ui.Vm.BenchHistory.Records[^1].TestId);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Совместный_стресс_останавливает_и_процессор_и_видеокарту()
    {
        var ui = WpfRunner.Invoke(() => new UiHarness());
        try
        {
            var g = ui.Vm.Gpu;
            var cpu = WpfRunner.Invoke(() =>
            {
                g.CpuThreads = 1;
                g.CpuPriority = ThreadPriority.BelowNormal;
                g.DurationOverride = TimeSpan.FromMilliseconds(300);
                g.StartStress(true);
                return g.CpuSession!;
            });
            Assert.True(WpfRunner.WaitFor(() => { g.Tick(); return !g.IsStressing; }, 10000));
            WpfRunner.Run(() =>
            {
                Assert.Equal(0, cpu.AliveThreads);
                Assert.True(g.LastWasCombined);
                Assert.Equal("gpu.stress.combined", ui.Vm.BenchHistory.Records[^1].TestId);
                Assert.Equal(Strings.T("Stress.Done", Loc.Instance.Lang), g.Status);
                Assert.Contains("cpu.ops", ui.Vm.BenchHistory.Records[^1].Metrics.Keys);
            });
        }
        finally { WpfRunner.Run(ui.Close); }
    }

    [Fact]
    public void Нет_видеокарты_понятное_сообщение()
    {
        WpfRunner.Run(() =>
        {
            var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { Gpu = new FakeGpuBench { NoAdapters = true } };
            var vm = new MainViewModel(services, PcInfo.Core.Settings.AppSettings.Default);
            try
            {
                Assert.False(vm.Gpu.HasGpu);
                Assert.Equal(Strings.T("Gpu.None", Loc.Instance.Lang), vm.Gpu.Status);
                vm.Gpu.StartStress(false);
                Assert.False(vm.Gpu.IsStressing);
                var t = vm.Gpu.Run3DAsync();
                Assert.True(t.IsCompleted);
                Assert.Equal(Strings.T("Gpu.None", Loc.Instance.Lang), vm.Gpu.Status);
            }
            finally { vm.Dispose(); }
            var none = new MainViewModel(services with { Gpu = null }, PcInfo.Core.Settings.AppSettings.Default);
            try { Assert.False(none.Gpu.HasGpu); }
            finally { none.Dispose(); }
        });
    }
}
