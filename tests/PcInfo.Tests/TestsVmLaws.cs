using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Страница «Тесты» без окна: запуск, отмена, мало места и памяти, системный диск (ревью 30.10: Б4, Б5, В8).</summary>
[Collection("memory")]
public class TestsVmLaws
{
    internal static (TestsViewModel Vm, FakeBenchFileSystem Fs, List<AppSettings> Saved) NewVm(long? freeMemory = 64L << 30, string system = @"C:\Windows")
    {
        var fs = new FakeBenchFileSystem();
        var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { BenchFs = fs };
        services = services with
        {
            BenchClock = fs, DiskRandomSeconds = 0.01, MemorySecondsPerTest = 0.005,
            FreeMemory = () => freeMemory, SystemFolder = system,
        };
        var settings = AppSettings.Default with { DiskFolder = @"D:\Temp", DiskSizeMb = 256 };
        var saved = new List<AppSettings>();
        var vm = new TestsViewModel(services, () => settings, s => { settings = s; saved.Add(s); });
        return (vm, fs, saved);
    }

    [Fact]
    public async Task Тест_диска_до_конца_строки_и_файл_удалён()
    {
        var (vm, fs, saved) = NewVm();
        vm.SelectDiskCommand.Execute(vm.DiskSizes.First(o => o.Mb != 256));
        var mb = vm.SelectedDiskMb;
        await vm.RunDiskAsync();
        Assert.False(vm.IsRunning);
        Assert.Equal(Strings.T("Tests.Done", Loc.Instance.Lang), vm.DiskStatus);
        Assert.Equal(6, vm.DiskRows.Count); // + очередь 32 (этап 7)
        Assert.NotNull(vm.LastDisk);
        Assert.Single(fs.Created);
        Assert.Empty(fs.Existing);
        Assert.Equal(mb, saved.Last().DiskSizeMb);
        Assert.Equal(@"D:\Temp", saved.Last().DiskFolder);
    }

    [Fact]
    public async Task Тест_диска_мало_места_и_сбой_устройства_пишутся_а_не_роняют()
    {
        var (vm, fs, _) = NewVm();
        fs.Free = 1 << 20;
        await vm.RunDiskAsync();
        Assert.StartsWith(Strings.F("Tests.Disk.NoSpace", Loc.Instance.Lang, "x", "y")[..8], vm.DiskStatus);
        Assert.Empty(vm.DiskRows);
        fs.Free = 100L << 30;
        fs.FailAtOp = 5;
        await vm.RunDiskAsync();
        Assert.StartsWith(Strings.F("Tests.Failed", Loc.Instance.Lang, "")[..5], vm.DiskStatus);
        Assert.Empty(fs.Existing);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task Отмена_теста_диска_и_памяти()
    {
        var (vm, fs, _) = NewVm();
        fs.OpLatency = 0.001;
        var run = vm.RunDiskAsync();
        vm.Cancel();
        await run;
        Assert.Equal(Strings.T("Tests.Cancelled", Loc.Instance.Lang), vm.DiskStatus);
        Assert.Empty(fs.Existing);
        var mem = vm.RunMemoryAsync();
        vm.Cancel();
        await mem;
        Assert.Contains(vm.MemStatus, new[] { Strings.T("Tests.Cancelled", Loc.Instance.Lang), Strings.T("Tests.Done", Loc.Instance.Lang) });
        Assert.Equal(0, BenchMemory.LiveBytes);
    }

    [Fact]
    public async Task Тест_памяти_строки_и_мало_свободной_памяти()
    {
        var (vm, _, _) = NewVm();
        vm.SelectMemCommand.Execute(vm.MemOptions[0]);
        Assert.Equal(TestsViewModel.MemSizes[0], vm.SelectedMemMb);
        await vm.RunMemoryAsync();
        Assert.Equal(Strings.T("Tests.Done", Loc.Instance.Lang), vm.MemStatus);
        Assert.Equal(5, vm.MemRows.Count);
        Assert.False(vm.MemFailed);
        Assert.Contains(Units.Bytes((long)TestsViewModel.MemSizes[0] << 20, Loc.Instance.Lang)[..1], vm.MemRows[^1].Value);

        var (low, _, _) = NewVm(freeMemory: 1L << 30);
        await low.RunMemoryAsync();
        Assert.StartsWith(Strings.T("Tests.Mem.NoMemory", Loc.Instance.Lang)[..10], low.MemStatus);
        Assert.Empty(low.MemRows);
        Assert.Equal(0, BenchMemory.LiveBytes);
        // Свободную память не узнать - тест идёт (как раньше), не падает.
        var (unknown, _, _) = NewVm(freeMemory: null);
        unknown.SelectMemCommand.Execute(unknown.MemOptions[0]);
        await unknown.RunMemoryAsync();
        Assert.Equal(Strings.T("Tests.Done", Loc.Instance.Lang), unknown.MemStatus);
    }

    [Fact]
    public void Строки_результатов_и_ошибки_буфера()
    {
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var ok = TestsViewModel.MemResultRows(new MemResult(1e9, 2e9, 3e9, 80, 512L << 20, 0), lang);
            Assert.Contains(Units.Bytes(512L << 20, lang), ok[^1].Value);
            var bad = TestsViewModel.MemResultRows(new MemResult(1e9, 2e9, 3e9, 80, 512L << 20, 7), lang);
            Assert.Equal(Strings.F("Tests.Mem.CheckBad", lang, 7), bad[^1].Value);
            Assert.Equal(4, TestsViewModel.DiskResultRows(new DiskResult(1, 2, 3, 4, 5, 6), lang).Count);
        }
    }

    // В8: тест диска по умолчанию в %TEMP% на системном диске - без предупреждения.
    [Fact]
    public void Папка_на_системном_диске_с_предупреждением()
    {
        Assert.True(TestsViewModel.IsSystemDrive(@"C:\Users\x\AppData\Local\Temp", @"C:\Windows"));
        Assert.True(TestsViewModel.IsSystemDrive(@"c:\", @"C:\WINDOWS"));
        Assert.False(TestsViewModel.IsSystemDrive(@"D:\Temp", @"C:\Windows"));
        Assert.False(TestsViewModel.IsSystemDrive("", @"C:\Windows"));
        Assert.False(TestsViewModel.IsSystemDrive(null, null));
        Assert.False(TestsViewModel.IsSystemDrive("::??", @"C:\Windows"));
        var (vm, _, _) = NewVm();
        Assert.False(vm.OnSystemDrive);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Folder = @"C:\Temp";
        Assert.True(vm.OnSystemDrive);
        Assert.Contains(nameof(TestsViewModel.OnSystemDrive), changed);
    }

    [Fact]
    public async Task Второй_запуск_пока_идёт_первый_не_начинается()
    {
        var (vm, fs, _) = NewVm();
        fs.OpLatency = 0.0005;
        var first = vm.RunDiskAsync();
        Assert.True(vm.IsRunning);
        await vm.RunDiskAsync();   // сразу возвращается
        await vm.RunMemoryAsync(); // тоже
        Assert.Equal("", vm.MemStatus);
        await first;
        Assert.Single(fs.Created);
    }
}
