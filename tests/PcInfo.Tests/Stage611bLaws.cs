using System.Windows;
using System.Windows.Controls;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-611, ответ Алексея на В-23 (12.12, «Вариант 2»): значок в трее ТОЛЬКО для оповещений о перегреве (выключатель в
/// «Датчиках», по умолчанию выключен) и мини-окно датчиков поверх игр по кнопке. Сравнения с чужой базой нет.
/// </summary>
[Collection("wpf")]
public class Stage611bLaws
{
    private sealed class FakeTray : ITrayIcon
    {
        public readonly List<(string, string)> Shown = new();
        public bool Disposed;
        public event Action? Clicked;
        public void Show(string title, string text) => Shown.Add((title, text));
        public void Click() => Clicked?.Invoke();
        public void Dispose() => Disposed = true;
    }

    private static OverheatAlert Hot(double v, double limit) =>
        new(new SensorReading("cpu/t", "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, v), limit);

    [Fact]
    public void Значок_в_трее_по_умолчанию_выключен_запоминается_мусор_не_включает()
    {
        Assert.False(AppSettings.Default.TrayAlerts);
        Assert.False(AppSettings.Parse("theme=Oled\n").TrayAlerts);
        Assert.True(AppSettings.Parse("tray.alerts=1\n").TrayAlerts);
        foreach (var junk in new[] { "tray.alerts=yes\n", "tray.alerts=\n", "tray.alerts=2\n", "tray.alerts" })
            Assert.False(AppSettings.Parse(junk).TrayAlerts);
        var rnd = new Random(611);
        for (var i = 0; i < 50; i++)
        {
            var s = AppSettings.Default with { TrayAlerts = rnd.Next(2) == 0, Fx = rnd.Next(2) == 0, HelpSeen = rnd.Next(2) == 0 };
            Assert.Equal(s.TrayAlerts, AppSettings.Parse(s.Format()).TrayAlerts);
            Assert.Equal(s.Fx, AppSettings.Parse(s.Format()).Fx);
        }
    }

    [Fact]
    public void Трей_выключен_значка_нет_включён_один_значок_и_оповещение_на_эпизод_щелчок_открывает_датчики()
    {
        var made = new List<FakeTray>();
        var tray = new TrayAlerts(() => { var f = new FakeTray(); made.Add(f); return f; });
        var opened = 0;
        tray.Open += () => opened++;
        tray.OnAlert(Hot(95, 90), Lang.Ru);
        Assert.Empty(made);                                   // выключено - ни значка, ни оповещения
        Assert.False(tray.HasIcon);
        tray.Enabled = true; tray.Enabled = true;
        Assert.Single(made);                                  // один значок, повторное включение не плодит
        tray.OnAlert(Hot(95, 90), Lang.Ru);
        tray.OnAlert(Hot(70, 65), Lang.En);
        Assert.Equal(2, made[0].Shown.Count);
        Assert.Equal(Strings.T("Tray.Title", Lang.Ru), made[0].Shown[0].Item1);
        Assert.Contains("CPU / Package", made[0].Shown[0].Item2);
        Assert.Contains("90", made[0].Shown[0].Item2);
        Assert.Equal(Strings.T("Tray.Title", Lang.En), made[0].Shown[1].Item1);
        made[0].Click();
        Assert.Equal(1, opened);
        tray.Enabled = false;
        Assert.True(made[0].Disposed);
        made[0].Click();                                      // старый значок больше не открывает окно
        Assert.Equal(1, opened);
        tray.OnAlert(Hot(99, 90), Lang.Ru);
        Assert.Equal(2, made[0].Shown.Count);
        tray.Enabled = true;
        Assert.Equal(2, made.Count);
        tray.Dispose();
        Assert.True(made[1].Disposed);
    }

    [Fact]
    public void Мини_окно_берёт_максимум_по_устройству_без_порогов_паспорта_и_молчащих_горячее_по_порогу()
    {
        var rnd = new Random(6112);
        var limits = Thresholds.Default;
        for (var k = 0; k < 300; k++)
        {
            var list = new List<SensorReading>();
            var n = rnd.Next(0, 14);
            for (var i = 0; i < n; i++)
            {
                var dev = (DeviceKind)rnd.Next(0, 4);
                var kind = rnd.Next(3) == 0 ? SensorKind.Load : SensorKind.Temperature;
                var name = rnd.Next(6) switch { 0 => "Warning Temperature", 1 => "CPU Total", 2 => "Core #" + i, 3 => "Tjmax", _ => "Sensor " + i };
                double? v = rnd.Next(8) switch { 0 => null, 1 => double.NaN, _ => Math.Round(rnd.NextDouble() * 110, 1) };
                list.Add(new SensorReading("s" + i, dev.ToString(), dev, name, kind, v));
            }
            var rows = MiniSensors.Pick(list, limits, Lang.Ru);
            var good = list.Where(r => r.Value is double v && double.IsFinite(v) && !SensorRules.IsThreshold(r.Name)).ToList();
            double? Max(DeviceKind d, SensorKind s) { var x = good.Where(r => r.DeviceKind == d && r.Kind == s).Select(r => r.Value!.Value).ToList(); return x.Count > 0 ? x.Max() : null; }
            double? cpuLoad = null;
            var cl = good.Where(r => r.DeviceKind == DeviceKind.Cpu && r.Kind == SensorKind.Load).ToList();
            if (cl.Count > 0) cpuLoad = cl.FirstOrDefault(r => r.Name.Contains("Total"))?.Value ?? cl.Average(r => r.Value!.Value);
            var expect = new List<(string, double, double)>();      // ключ, значение, порог (NaN - не температура)
            void T(string key, double? v, double lim) { if (v is double x) expect.Add((key, x, lim)); }
            T("cpu.temp", Max(DeviceKind.Cpu, SensorKind.Temperature), limits.Cpu);
            T("cpu.load", cpuLoad, double.NaN);
            T("gpu.temp", Max(DeviceKind.Gpu, SensorKind.Temperature), limits.Gpu);
            T("gpu.load", Max(DeviceKind.Gpu, SensorKind.Load), double.NaN);
            T("disk.temp", Max(DeviceKind.Storage, SensorKind.Temperature), limits.Storage);
            Assert.Equal(expect.Select(e => e.Item1), rows.Select(r => r.Key));
            for (var i = 0; i < rows.Count; i++)
            {
                var (key, v, lim) = expect[i];
                var unit = double.IsNaN(lim) ? " %" : " °C";
                Assert.Equal((double.IsNaN(lim) ? Math.Clamp(v, 0, 100) : v).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + unit, rows[i].Value);
                Assert.Equal(!double.IsNaN(lim) && v >= lim, rows[i].Hot);
                Assert.Equal(Strings.T("Mini." + key, Lang.Ru), rows[i].Label);
                Assert.False(rows[i].Value.Contains("NaN"));
            }
        }
        Assert.Empty(MiniSensors.Pick(Array.Empty<SensorReading>(), limits, Lang.En));
        // ровно на пороге - уже горячо (как у OverheatMonitor), загрузка выше 100 % - 100 %
        var edge = MiniSensors.Pick(new[]
        {
            new SensorReading("a", "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, limits.Cpu),
            new SensorReading("b", "GPU", DeviceKind.Gpu, "Core", SensorKind.Load, 104),
        }, limits, Lang.En);
        Assert.True(edge[0].Hot);
        Assert.Equal("100 %", edge[1].Value);
    }

    [Fact]
    public void Мини_окно_поверх_всех_не_в_панели_задач_живёт_по_кадру_датчиков_горячее_цветом_опасности_и_20_раз_без_подписок()
    {
        WpfRunner.Run(() =>
        {
            var vm = SensorsVmLaws.NewVm(out _);
            var frame = new[]
            {
                new SensorReading("c", "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, 95),
                new SensorReading("l", "CPU", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 40),
                new SensorReading("g", "GPU", DeviceKind.Gpu, "Core", SensorKind.Temperature, 50),
            };
            for (var i = 0; i < 20; i++)
            {
                var w = new MiniSensorsWindow(vm, persist: false);
                Assert.True(w.Topmost);
                Assert.False(w.ShowInTaskbar);
                Assert.Equal(WindowStyle.None, w.WindowStyle);
                vm.Apply(1000 + i, frame);                  // окно получает тот же кадр, что и «Датчики»
                Assert.Equal(new[] { "cpu.temp", "cpu.load", "gpu.temp" }, w.Rows.Select(r => r.Key));
                Assert.True(w.Rows[0].Hot);
                Assert.False(w.Rows[2].Hot);
                w.Close();
                vm.Apply(2000 + i, Array.Empty<SensorReading>());
                Assert.Equal(3, w.Rows.Count);              // закрытое окно больше не слушает кадры
            }
            // горячее значение - кистью Danger темы
            var m = new MiniSensorsWindow(vm, persist: false);
            m.Show(frame);
            var hot = FindByTag(m, "cpu.temp");
            Assert.NotNull(hot);
            Assert.Same(Application.Current.FindResource("Danger"), hot!.Foreground);
            m.Close();
        });
    }

    [Fact]
    public void Кнопка_мини_окна_открывает_одно_окно_выключатель_трея_в_датчиках_сохраняет_настройку()
    {
        PcInfo.App.MainWindow.TrayFactory = () => new FakeTray();
        try
        {
            WpfRunner.Run(() =>
            {
                var ui = new UiHarness();
                ui.Vm.Sensors.OpenMiniCommand.Execute(null);
                var first = ui.Window.Mini;
                Assert.NotNull(first);
                ui.Vm.Sensors.OpenMiniCommand.Execute(null);
                Assert.Same(first, ui.Window.Mini);         // одно окно на программу
                first!.Close();
                Assert.Null(ui.Window.Mini);
                Assert.False(ui.Vm.Sensors.TrayAlerts);
                ui.Vm.Sensors.TrayAlerts = true;
                Assert.True(ui.Vm.Sensors.TrayAlerts);
                ui.Close();
            });
            WpfRunner.Run(() =>
            {
                var vm = SensorsVmLaws.NewVm(out var saved);
                var changed = new List<bool>();
                vm.TrayAlertsChanged += changed.Add;
                vm.TrayAlerts = true; vm.TrayAlerts = true; vm.TrayAlerts = false;
                Assert.Equal(new[] { true, false }, changed);
                Assert.Equal(new[] { true, false }, saved.Select(s => s.TrayAlerts));
            });
        }
        finally { PcInfo.App.MainWindow.TrayFactory = null; }
    }

    private static TextBlock? FindByTag(DependencyObject root, string tag)
    {
        if (root is TextBlock t && Equals(t.Tag, tag)) return t;
        var children = LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().ToList();
        foreach (var c in children) { var f = FindByTag(c, tag); if (f is not null) return f; }
        return null;
    }
}
