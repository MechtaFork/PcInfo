using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Ports;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Логика окон без окна (ревью 30.10, Б5: ViewModels не входили в «код без окон» и были покрыты на 62 %). Фоновые
/// загрузки, отказы источников, пауза, пороги, текст страниц.
/// </summary>
[Collection("wpf")]
public class ViewModelLaws
{
    private sealed class BrokenUsb : IUsbSource
    {
        public IReadOnlyList<DeviceNode> Devices() => throw new InvalidOperationException("cfgmgr32");
        public IReadOnlyList<FreeUsbPort> FreePorts() => throw new InvalidOperationException("hub");
    }

    private sealed class ThrowingSensors : ISensorSource
    {
        public SensorStatus Status { get; } = new(true, null, false, false);
        public int Reads;
        public IReadOnlyList<SensorReading> Read() { Reads++; throw new InvalidOperationException("LHM"); }
        public void Dispose() => throw new InvalidOperationException("close");
    }

    private static AppServices Services(IUsbSource? usb = null, Func<ISensorSource>? sensors = null)
    {
        var s = UiHarness.Services(Fixtures.Sources("pc-home.json"));
        if (usb is not null) s = s with { Usb = usb };
        if (sensors is not null) s = s with { Sensors = sensors };
        return s;
    }

    [Fact]
    public async Task Порты_загружаются_в_фоне_и_переживают_отказ_USB()
    {
        var vm = new PortsViewModel(Services());
        try
        {
            await vm.RefreshAsync();
            Assert.True(vm.Loaded);
            Assert.NotEmpty(vm.UsbRows);
            Assert.NotEmpty(vm.ListeningRows);
            vm.Filter = "3000";
            Assert.All(vm.ListeningRows, r => Assert.Contains("3000", r.Local + r.Program + r.Entry.Pid));
            vm.ToggleConnectionsCommand.Execute(null);
            for (var i = 0; i < 50 && vm.ConnectionRows.Count == 0; i++) await Task.Delay(20);
            Assert.True(vm.ShowConnections);
            await vm.RefreshAsync(); // с подключениями
            vm.ToggleConnectionsCommand.Execute(null);
            Assert.Empty(vm.ConnectionRows);
            Assert.Contains("3000", vm.ToText());
        }
        finally { vm.Detach(); }

        var broken = new PortsViewModel(Services(new BrokenUsb()));
        try
        {
            await broken.RefreshAsync();
            Assert.True(broken.UsbEmpty);
            Assert.NotEmpty(broken.ListeningRows);
        }
        finally { broken.Detach(); }
    }

    [Fact]
    public async Task Железо_собирается_в_фоне_и_второй_запуск_не_мешает()
    {
        var vm = new HardwareViewModel(Services());
        try
        {
            var loaded = 0;
            vm.Loaded += _ => loaded++;
            var a = vm.LoadAsync();
            var b = vm.LoadAsync(); // пока идёт первый - сразу выходит
            await Task.WhenAll(a, b);
            Assert.Equal(1, loaded);
            Assert.NotEmpty(vm.Sections);
            Assert.False(vm.IsLoading);
            Assert.Contains("Ryzen", vm.ToText());
        }
        finally { vm.Detach(); }
    }

    [Fact]
    public void Датчики_отказ_источника_пауза_и_пороги()
    {
        WpfRunner.Run(() =>
        {
            // Источник не создаётся вовсе - понятная пометка, не падение.
            var failing = new SensorsViewModel(Services(sensors: () => throw new InvalidOperationException("нет LHM")), () => AppSettings.Default, _ => { });
            failing.Start();
            Assert.False(failing.Status!.Started);
            Assert.Contains("нет LHM", failing.StatusText);
            failing.Dispose();

            var settings = AppSettings.Default;
            var thrower = new ThrowingSensors();
            var vm = new SensorsViewModel(Services(sensors: () => thrower), () => settings, s => settings = s);
            vm.Start();
            vm.Start(); // второй раз - ничего
            Assert.False(vm.DriverText.Length == 0);
            Assert.True(vm.DriverMissing);
            Assert.Equal(PcInfo.Core.Strings.T("Sensors.NoAdmin", Loc.Instance.Lang), vm.StatusText);
            vm.TogglePauseCommand.Execute(null);
            Assert.True(vm.IsPaused);
            vm.TickAsync().GetAwaiter().GetResult(); // на паузе - не читает
            Assert.Equal(0, thrower.Reads);
            vm.TogglePauseCommand.Execute(null);

            vm.CpuLimit = "мусор";
            vm.GpuLimit = "250";
            vm.StorageLimit = "55,5";
            vm.BoardLimit = "-3";
            vm.ApplyLimitsCommand.Execute(null);
            Assert.Equal(AppSettings.Default.Limits.Cpu, settings.Limits.Cpu);
            Assert.Equal(120, settings.Limits.Gpu);
            Assert.Equal(56, settings.Limits.Storage);
            Assert.Equal(30, settings.Limits.Board);
            Assert.Equal("120", vm.GpuLimit);

            // Смена языка переписывает подписи строк и заголовок выбранного.
            var demo = new DemoSensorSource(2);
            for (var t = 0; t < 5; t++) vm.Apply(t, demo.Read());
            var lang = Loc.Instance.Lang;
            Loc.Instance.Lang = lang == Lang.Ru ? Lang.En : Lang.Ru;
            Assert.Contains(PcInfo.Core.Strings.T("Device.Cpu", Loc.Instance.Lang), vm.SelectedTitle);
            Loc.Instance.Lang = lang;
            vm.Dispose(); // источник бросает при закрытии - закрытие не падает
        });
    }

    [Fact]
    public void Опрос_датчиков_с_бросающим_источником_даёт_пустой_кадр()
    {
        var thrower = new ThrowingSensors();
        var vm = WpfRunner.Invoke(() =>
        {
            var v = new SensorsViewModel(Services(sensors: () => thrower) with { Clock = () => 5 }, () => AppSettings.Default, _ => { });
            v.Start();
            return v;
        });
        // Опрос из фона: чтение бросает - кадр пустой, история не падает.
        var t = WpfRunner.Invoke(() => vm.TickAsync());
        for (var i = 0; i < 100 && !t.IsCompleted; i++) { WpfRunner.Pump(); Thread.Sleep(10); }
        Assert.True(t.IsCompleted);
        Assert.Equal(1, thrower.Reads);
        Assert.Equal(0, WpfRunner.Invoke(() => vm.History.SeriesCount));
        WpfRunner.Run(vm.Dispose);
    }

    [Fact]
    public void Главная_модель_страницы_текст_язык_и_тема()
    {
        WpfRunner.Run(() =>
        {
            var vm = new MainViewModel(Services(), AppSettings.Default with { Language = Lang.Ru });
            var changed = new List<AppSettings>();
            vm.SettingsChanged += changed.Add;
            try
            {
                vm.Hardware.SetSnapshot(PcInfo.Core.Hardware.HardwareCollector.Collect(Fixtures.Sources("pc-home.json")));
                Assert.Contains("Ryzen", vm.CurrentText());
                vm.Page = AppPage.Report;
                Assert.Contains("Ryzen", vm.ReportText);
                Assert.Equal(vm.ReportText, vm.CurrentText());
                vm.Ports.SetData(Array.Empty<TreeRow>(), PortList.Listening(new DemoPortSource(), new DemoPortSource(), Lang.Ru));
                vm.Page = AppPage.Ports;
                Assert.Contains("3000", vm.CurrentText());
                vm.ToggleLang();
                Assert.Equal("EN", vm.LangCode);
                Assert.Equal(Lang.En, changed.Last().Language);
                vm.ToggleLang();
                vm.SetTheme("Oled");
                Assert.Equal("Oled", vm.Theme);
                vm.SetTheme("нет-такой");
                Assert.Equal(ThemeCatalog.Normalize("нет-такой"), vm.Theme);
                vm.ShowToast("x");
                Assert.Equal("x", vm.Toast);
                Assert.Matches(@"^\d+\.\d+\.\d+$", vm.Version);
            }
            finally
            {
                vm.Dispose();
                ThemeService.Apply("EmeraldGlass");
                Loc.Instance.Lang = Lang.Ru;
            }
        });
    }

    [Fact]
    public async Task Обновить_на_странице_железа_и_портов()
    {
        var vm = WpfRunner.Invoke(() => new MainViewModel(Services(), AppSettings.Default with { Language = Lang.Ru }));
        try
        {
            await vm.RefreshAsync();
            Assert.NotNull(vm.Hardware.Snapshot);
            vm.Page = AppPage.Ports; // переход на страницу сам запускает загрузку портов
            await vm.RefreshAsync();  // идёт загрузка - второй запуск сразу выходит
            for (var i = 0; i < 200 && !vm.Ports.Loaded; i++) await Task.Delay(10);
            Assert.True(vm.Ports.Loaded);
        }
        finally { WpfRunner.Run(vm.Dispose); }
    }
}
