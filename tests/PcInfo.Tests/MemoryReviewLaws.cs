using System.Diagnostics;
using PcInfo.Core.Bench;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Тест памяти по ревью 30.10: Б4 (берёт в 2-3 раза больше заявленного, держит память после), В7 (копирование ×2).</summary>
[Collection("memory")]
public class MemoryReviewLaws
{
    // Б4: «2 ГБ» на деле брали a (2 ГБ) + b (1 ГБ) + два массива задержки - 3,5 ГБ.
    [Fact]
    public void Тест_памяти_не_берёт_больше_заявленного_и_запаса()
    {
        var r = new Random(311);
        for (var run = 0; run < 12; run++)
        {
            var mb = r.Next(1, 48);
            var plan = MemoryPlan.For((long)mb << 20);
            Assert.True(plan.TotalBytes <= (long)mb << 20, $"{mb} МБ: план {plan.TotalBytes}");
            Assert.True(plan.MainLongs >= 1024 && plan.LatencyInts >= 16);
            var before = GC.GetAllocatedBytesForCurrentThread();
            BenchMemory.ResetPeak();
            var live0 = BenchMemory.LiveBytes;
            var res = MemoryBenchmark.Run(mb, null, CancellationToken.None, secondsPerTest: 0.005, latencySteps: 20_000);
            var managed = GC.GetAllocatedBytesForCurrentThread() - before;
            var took = BenchMemory.PeakBytes - live0 + managed;
            Assert.True(took <= ((long)mb << 20) + MemoryPlan.Margin, $"{mb} МБ: занято {took >> 20} МБ");
            Assert.True(managed < MemoryPlan.Margin, $"в куче .NET {managed >> 20} МБ");
            Assert.Equal(live0, BenchMemory.LiveBytes); // всё отдано
            Assert.Equal(0, res.Errors);
            Assert.Equal(plan.MainLongs * 8, res.CheckedBytes); // «проверено» = размер буфера, а не буфер × проходы
        }
        // Большие размеры - только план (без выделения): та же граница.
        foreach (var mb in new[] { 256, 512, 1024, 2048, 4096 })
            Assert.True(MemoryPlan.For((long)mb << 20).TotalBytes <= (long)mb << 20);
    }

    // Б4: свободной памяти меньше «размер + 1 ГБ» - тест не начинается, а не уводит систему в подкачку.
    [Fact]
    public void Мало_свободной_памяти_тест_не_начинается()
    {
        var e = Assert.Throws<NotEnoughMemoryException>(() =>
            MemoryBenchmark.Run(512, null, CancellationToken.None, freeBytes: (512L << 20) + MemoryPlan.Reserve - 1));
        Assert.Equal((512L << 20) + MemoryPlan.Reserve, e.Need);
        MemoryBenchmark.Run(4, null, CancellationToken.None, secondsPerTest: 0.005, latencySteps: 20_000, freeBytes: (4L << 20) + MemoryPlan.Reserve);
    }

    // Б4: после трёх прогонов процесс держал 1,16 ГБ - память отдаётся системе.
    [Fact]
    public void После_прогона_память_отдана_системе()
    {
        using var p = Process.GetCurrentProcess();
        MemoryBenchmark.Run(64, null, CancellationToken.None, secondsPerTest: 0.005, latencySteps: 20_000);
        p.Refresh();
        var baseline = p.PrivateMemorySize64;
        for (var i = 0; i < 3; i++) MemoryBenchmark.Run(256, null, CancellationToken.None, secondsPerTest: 0.005, latencySteps: 20_000);
        p.Refresh();
        var grew = p.PrivateMemorySize64 - baseline;
        Assert.True(grew < 96L << 20, $"после трёх прогонов по 256 МБ процесс держит на {grew >> 20} МБ больше");
    }

    // В7: копирование считалось как чтение + запись (байты × 2) - «32 ГБ/с» рядом с «чтение 20 ГБ/с».
    [Fact]
    public void Скорость_копирования_считается_по_скопированному_объёму()
    {
        var clock = new StepClock(0.5);
        var res = MemoryBenchmark.Run(8, null, CancellationToken.None, clock, secondsPerTest: 0.4, latencySteps: 20_000);
        var plan = MemoryPlan.For(8L << 20);
        // На шагающих часах: каждый проход - 0,5 с, мерится один проход. Копируется половина буфера.
        Assert.Equal(plan.MainLongs / 2 * 8 / 0.5, res.CopyBps, 3);
        Assert.Equal(plan.MainLongs * 8 / 0.5, res.ReadBps, 3);
    }

    private sealed class StepClock(double step) : IClock
    {
        private double _t;
        public double Seconds => _t += step;
    }
}

/// <summary>Законы, которые меряют память процесса: без соседей, иначе чужие выделения мешают замеру.</summary>
[CollectionDefinition("memory", DisableParallelization = true)]
public class MemoryCollection;
