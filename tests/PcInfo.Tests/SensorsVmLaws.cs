using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Логика страницы «Датчики» без окна (ревью 30.10: Б1, Б2, В3).</summary>
[Collection("wpf")]
public class SensorsVmLaws
{
    internal static SensorsViewModel NewVm(out List<AppSettings> saved)
    {
        var settings = AppSettings.Default;
        var list = new List<AppSettings>();
        saved = list;
        var vm = new SensorsViewModel(UiHarness.Services(Fixtures.Sources("pc-home.json")), () => settings, s => { settings = s; list.Add(s); });
        vm.Start();
        return vm;
    }

    /// <summary>Как без прав: температура процессора молчит, нагрузка и частота от Windows есть.</summary>
    private static IReadOnlyList<SensorReading> NoAdminFrame(int i) => SensorFrame.Normalize(new SensorReading?[]
    {
        new("/amdcpu/0/temperature/2", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core (Tctl/Tdie)", SensorKind.Temperature, 0),
        new("/amdcpu/0/power/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Package", SensorKind.Power, 0),
        new("/amdcpu/0/load/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 10 + i % 7),
        new("/gpu-nvidia/0/temperature/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Temperature, 34),
        new("/gpu-nvidia/0/load/3", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Bus", SensorKind.Load, 100),
        new("/gpu-nvidia/0/load/3", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Memory", SensorKind.Load, 12),
        new("/ram/load/0", "Total Memory", DeviceKind.Memory, "Memory", SensorKind.Load, 36),
        new("/vram/load/0", "Virtual Memory", DeviceKind.Memory, "Memory", SensorKind.Load, 40),
    }, isAdmin: false, windowsCpuMhz: 3900);

    // Б1: выбран «Core (Tctl/Tdie)», который без прав молчит, - большой график пустой рамкой без подписи.
    [Fact]
    public void По_умолчанию_выбран_датчик_с_данными_а_пустой_график_подписан()
    {
        WpfRunner.Run(() =>
        {
            var vm = NewVm(out _);
            try
            {
                for (var i = 0; i < 10; i++) vm.Apply(i, NoAdminFrame(i));
                Assert.NotNull(vm.Selected);
                Assert.NotEmpty(vm.SelectedPoints);
                Assert.False(vm.SelectedEmpty);
                Assert.Equal(SensorKind.Temperature, vm.Selected!.Reading.Kind); // температура видеокарты - есть
                // Человек сам выбрал молчащий датчик - его выбор не подменяем, но график подписан.
                var silent = vm.Groups.SelectMany(g => g.Rows).First(r => r.Reading.Kind == SensorKind.Power);
                vm.Select(silent);
                vm.Apply(10, NoAdminFrame(10));
                Assert.Same(silent, vm.Selected);
                Assert.True(vm.SelectedEmpty);
            }
            finally { vm.Dispose(); }
        });
    }

    // Б2: «GPU Bus» и «GPU Memory» с одним кодом сливались в одну строку с двумя точками на кадр.
    [Fact]
    public void Датчики_с_одинаковым_кодом_не_сливаются_в_одну_строку()
    {
        WpfRunner.Run(() =>
        {
            var vm = NewVm(out _);
            try
            {
                for (var i = 0; i < 14; i++) vm.Apply(i, NoAdminFrame(i));
                var rows = vm.Groups.SelectMany(g => g.Rows).ToList();
                Assert.Contains(rows, r => r.Name == "GPU Bus");
                Assert.Contains(rows, r => r.Name == "GPU Memory");
                Assert.All(rows, r => Assert.True(r.Points.Count <= 14, $"{r.Name}: {r.Points.Count} точек за 14 кадров"));
                Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
            }
            finally { vm.Dispose(); }
        });
    }

    // В3: «Оперативная память · Virtual Memory» - виртуальная память не оперативная, а «Memory» - это занятость.
    [Fact]
    public void Группы_памяти_подписаны_видом_памяти()
    {
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var ram = SensorRules.DeviceTitle(DeviceKind.Memory, "Total Memory", lang);
            var virt = SensorRules.DeviceTitle(DeviceKind.Memory, "Virtual Memory", lang);
            Assert.NotEqual(ram, virt);
            Assert.Equal(Strings.T("Device.Memory", lang), ram);
            Assert.Equal(Strings.T("Device.VirtualMemory", lang), virt);
            Assert.Equal(Strings.T("Device.Cpu", lang) + " · AMD Ryzen 7 5700X", SensorRules.DeviceTitle(DeviceKind.Cpu, "AMD Ryzen 7 5700X", lang));
            Assert.Equal(Strings.T("Device.Gpu", lang), SensorRules.DeviceTitle(DeviceKind.Gpu, "  ", lang));
            var used = new SensorReading("/ram/load/0", "Total Memory", DeviceKind.Memory, "Memory", SensorKind.Load, 36);
            Assert.Equal(Strings.T("Sensor.MemoryUsed", lang), SensorRules.DisplayName(used, lang));
            Assert.Equal("Memory", SensorRules.DisplayName(used with { DeviceKind = DeviceKind.Gpu }, lang));
        }
    }
}
