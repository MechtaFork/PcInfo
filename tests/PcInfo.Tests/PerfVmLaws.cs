using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 7 в окне: счёт, кэш и память, стабильность, задержки - строки, история, сравнение, отмена, мало памяти.</summary>
[Collection("memory")]
public class PerfVmLaws
{
    private static PerfViewModel NewVm(long? free = 3L << 30, BenchHistory? history = null) // 3 ГБ: даже без предела проверка не больше 1,5 ГБ
    {
        var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { FreeMemory = () => free };
        var snap = HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
        return new PerfViewModel(services, history ?? new BenchHistory(null), () => snap)
        {
            ScoreSeconds = 0.003, CacheSeconds = 0.002, RamBytes = 16L << 20, LatencySleeps = 10, LatencySpinSeconds = 0.03,
            StabilityPasses = 1, StabilityCap = 64L << 20, Threads = 2,
        };
    }

    private static string Done => Strings.T("Tests.Done", Loc.Instance.Lang);

    [Fact]
    public async Task Счёт_строки_история_и_сравнение()
    {
        var history = new BenchHistory(null);
        var vm = NewVm(history: history);
        await vm.RunScoreAsync();
        Assert.Equal(CpuScore.Tests.Count + 1, vm.ScoreRows.Count);
        Assert.StartsWith(Done, vm.ScoreStatus);
        Assert.Contains(Strings.T("Stress.FirstRun", Loc.Instance.Lang), vm.ScoreStatus);
        await vm.RunScoreAsync();
        Assert.Contains("%", vm.ScoreStatus);
        Assert.Equal(2, history.Records.Count(r => r.TestId == "cpu.score"));
        Assert.True(history.Records[^1].Metrics["score.multi"] > 0);
    }

    [Fact]
    public async Task Кэш_и_память_по_уровням_и_буферы_отданы()
    {
        var live = BenchMemory.LiveBytes;
        var vm = NewVm();
        await vm.RunCacheAsync();
        Assert.StartsWith(Done, vm.CacheStatus);
        Assert.Equal(new[] { "L1", "L2", "L3", "RAM" }, vm.LastCache!.Select(x => x.Id));
        Assert.Equal(4, vm.CacheRows.Count);
        Assert.Equal(live, BenchMemory.LiveBytes);
    }

    [Fact]
    public async Task Стабильность_мало_памяти_и_не_узнать()
    {
        var vm = NewVm();
        vm.SelectStabilityCommand.Execute(vm.StabilityOptions[1]);
        await vm.RunStabilityAsync();
        Assert.Equal(0, vm.LastStability!.Errors);
        Assert.False(vm.StabilityFailed);
        Assert.Equal(3, vm.StabilityRows.Count);
        Assert.True(vm.LastStability.Bytes <= 64L << 20);
        var low = NewVm(free: 1L << 30);
        await low.RunStabilityAsync();
        Assert.StartsWith(Strings.T("Tests.Mem.NoMemory", Loc.Instance.Lang)[..10], low.StabilityStatus);
        Assert.Null(low.LastStability);
        var unknown = NewVm(free: null);
        await unknown.RunStabilityAsync();
        Assert.Equal(Strings.T("Stab.NoFree", Loc.Instance.Lang), unknown.StabilityStatus);
    }

    [Fact]
    public async Task Задержки_и_DPC_без_прав_честной_пометкой()
    {
        var vm = NewVm();
        await vm.RunLatencyAsync();
        Assert.Equal(3, vm.LatencyRows.Count);
        Assert.Equal(Strings.T("Lat.DpcAdmin", Loc.Instance.Lang), vm.LatencyRows[2].Value);
        Assert.StartsWith(Done, vm.LatencyStatus);
    }

    [Fact]
    public async Task Отмена_и_второй_запуск_во_время_первого()
    {
        var vm = NewVm();
        vm.ScoreSeconds = 0.2;
        var run = vm.RunScoreAsync();
        Assert.True(vm.IsRunning);
        await vm.RunCacheAsync(); // занято - сразу выходит
        Assert.Equal("", vm.CacheStatus);
        vm.Cancel();
        await run;
        Assert.Equal(Strings.T("Tests.Cancelled", Loc.Instance.Lang), vm.ScoreStatus);
        Assert.False(vm.IsRunning);
        Assert.Empty(vm.ScoreRows);
    }

    [Fact]
    public void Строки_результатов_на_двух_языках()
    {
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var s = PerfViewModel.ScoreRowsOf(new[] { new ScoreResult("int", 1000, 8000, 1, 2) }, lang);
            Assert.Equal(2, s.Count);
            Assert.All(s, r => Assert.DoesNotContain("Score.", r.Label));
            var c = PerfViewModel.CacheRowsOf(new[] { new CacheResult("L1", 16384, 1e11, 5e10, 6e10, 1.1) }, lang);
            Assert.Contains("L1", c[0].Label);
            Assert.Equal(Strings.F("Tests.Mem.CheckBad", lang, 3), PerfViewModel.StabilityRowsOf(new StabilityResult(1 << 20, 1, 3, 1, false), lang)[1].Value);
            Assert.Equal(Strings.T("Lat.DpcLater", lang), PerfViewModel.LatencyRowsOf(new LatencyResult(0.1, 0.5, 2, 3, 300, 1), true, lang)[2].Value);
        }
    }
}
