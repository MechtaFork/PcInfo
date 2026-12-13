using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 7: счёт процессора, кэш и память, диск с очередью 32, стабильность памяти, задержки.</summary>
[Collection("memory")]
public class Stage7Laws
{
    private sealed class StepClock(double step) : IClock
    {
        private double _t;
        public double Seconds => _t += step;
    }

    [Fact]
    public void Балл_монотонен_быстрее_больше()
    {
        var r = new Random(391);
        for (var i = 0; i < 5000; i++)
        {
            var units = r.NextDouble() * 1e9 + 1;
            var sec = r.NextDouble() * 10 + 1e-3;
            var refs = r.NextDouble() * 1e9 + 1;
            var s = CpuScore.Score(units, sec, refs);
            Assert.True(s > 0);
            Assert.True(CpuScore.Score(units, sec * 0.9, refs) > s, "та же работа быстрее - балл больше");
            Assert.True(CpuScore.Score(units * 1.1, sec, refs) > s, "больше работы за то же время - балл больше");
            Assert.True(CpuScore.Score(units, sec, refs * 2) < s, "эталон быстрее - балл меньше");
        }
        Assert.Equal(1000, CpuScore.Score(5e8, 1, 5e8), 9);
        foreach (var bad in new[] { 0.0, -1, double.NaN, double.PositiveInfinity })
            Assert.Equal(0, CpuScore.Score(bad, 1, 1));
        Assert.Equal(0, CpuScore.Score(1, 0, 1));
    }

    [Fact]
    public void Повторы_на_ровных_часах_одинаковы_а_разброс_и_общий_балл_честные()
    {
        var test = new ScoreTest("fake", _ => 1000, 1000);
        var res = CpuScore.Run(new[] { test }, 2, 1.0, new StepClock(0.25), null, CancellationToken.None);
        var one = Assert.Single(res);
        Assert.Equal(0, one.SingleSpread, 9);
        Assert.True(one.SingleScore > 0);
        Assert.Equal((100.0, 50.0), CpuScore.MedianSpread(new[] { 75.0, 100, 125 }));
        Assert.Equal((0.0, 0.0), CpuScore.MedianSpread(Array.Empty<double>()));
        var r = new Random(392);
        for (var i = 0; i < 1000; i++)
        {
            var v = Enumerable.Range(0, r.Next(1, 12)).Select(_ => r.NextDouble() * 5000 + 1).ToList();
            var t = CpuScore.Total(v);
            Assert.InRange(t, v.Min() - 1e-9, v.Max() + 1e-9);
        }
        Assert.Equal(0, CpuScore.Total(new[] { 0.0, double.NaN }));
        // Настоящие тесты коротко: каждый даёт положительный балл, разброс конечный.
        var real = CpuScore.Run(CpuScore.Tests, 2, 0.01, new StopwatchClock(), null, CancellationToken.None, repeats: 3);
        Assert.Equal(CpuScore.Tests.Count, real.Count);
        Assert.All(real, x => Assert.True(x.SingleScore > 0 && x.MultiScore > 0 && double.IsFinite(x.SingleSpread), x.Id));
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => CpuScore.Run(CpuScore.Tests, 2, 0.01, new StopwatchClock(), null, cts.Token));
    }

    /// <summary>Подбор эталона (не закон): PCINFO_CALIBRATE=файл - баллы этого ПК за 0,5 с на тест.</summary>
    [Fact]
    [Trait("Kind", "Calibrate")]
    public void Калибровка_эталона()
    {
        var path = Environment.GetEnvironmentVariable("PCINFO_CALIBRATE");
        if (string.IsNullOrEmpty(path)) return;
        var res = CpuScore.Run(CpuScore.Tests, Environment.ProcessorCount, 0.5, new StopwatchClock(), null, CancellationToken.None);
        File.WriteAllLines(path, res.Select(x => $"{x.Id}: 1 ядро {x.SingleScore:F0} ({x.SingleSpread:F1} %), все {x.MultiScore:F0} ({x.MultiSpread:F1} %)"));
    }

    [Fact]
    public void Размеры_кэша_растут_а_память_не_больше_свободной()
    {
        var r = new Random(393);
        for (var i = 0; i < 3000; i++)
        {
            long? Kb(int max) => r.Next(5) == 0 ? null : r.Next(-2, max) * 1024L;
            var free = r.Next(4) == 0 ? (long?)null : r.NextInt64(0, 64L << 30);
            var plan = CacheBench.Plan(Kb(128), Kb(16384), Kb(131072), free);
            for (var k = 1; k < plan.Count; k++) Assert.True(plan[k].Bytes > plan[k - 1].Bytes);
            if (plan.FirstOrDefault(p => p.Id == "RAM") is { } ram && free is { } f) Assert.True(ram.Bytes <= f - MemoryPlan.Reserve);
            Assert.All(plan, p => Assert.True(p.Bytes >= 4096 && p.Bytes % 64 == 0));
        }
        var ryzen = CacheBench.Plan(32 * 1024, 4L << 20, 32L << 20, 20L << 30);
        Assert.Equal(new[] { "L1", "L2", "L3", "RAM" }, ryzen.Select(p => p.Id));
        Assert.Equal(512L << 20, ryzen[^1].Bytes);
        Assert.Equal(16L << 20, ryzen[2].Bytes); // половина L3
    }

    [Fact]
    public void Кэш_и_память_коротко_и_буферы_отданы()
    {
        var live = BenchMemory.LiveBytes;
        var res = CacheBench.Run(CacheBench.Plan(32 * 1024, 512 * 1024, 4L << 20, null, ramBytes: 32L << 20), 0.002, new StopwatchClock(), null,
            CancellationToken.None, latencySteps: 20_000);
        Assert.Equal(new[] { "L1", "L2", "L3", "RAM" }, res.Select(x => x.Id));
        Assert.All(res, x => Assert.True(x.ReadBps > 0 && x.WriteBps > 0 && x.CopyBps > 0 && x.LatencyNs > 0, x.Id));
        Assert.Equal(live, BenchMemory.LiveBytes);
    }

    [Fact]
    public void Стабильность_находит_подложенные_ошибки_и_не_берёт_лишнего()
    {
        var r = new Random(394);
        for (var i = 0; i < 2000; i++)
        {
            var free = r.Next(5) == 0 ? (long?)null : r.NextInt64(0, 128L << 30);
            var plan = MemStability.Plan(free, r.NextDouble() * 1.5 - 0.2);
            Assert.True(plan >= 0);
            if (plan > 0) Assert.True(plan <= free!.Value - MemoryPlan.Reserve, $"{plan} при свободной {free}");
        }
        Assert.Equal(0, MemStability.Plan(MemoryPlan.Reserve + (10L << 20), 1));
        var live = BenchMemory.LiveBytes;
        BenchMemory.ResetPeak();
        var bytes = 300L << 20; // два куска: 256 + 44 МБ
        var clean = MemStability.Run(bytes, 4, null, CancellationToken.None);
        Assert.Equal(0, clean.Errors);
        Assert.Equal(4, clean.Passes);
        Assert.True(BenchMemory.PeakBytes - live <= bytes, "взято больше плана");
        for (var run = 0; run < 3; run++)
        {
            var planted = new HashSet<(int, long)>();
            var res = MemStability.Run(64L << 20, 3, null, CancellationToken.None, (pass, chunk, start) =>
            {
                // Края куска - всегда: первая и последняя ячейка (мутант «первая не проверяется» выживал на случайных).
                foreach (var edge in new[] { 0, chunk.Length - 1 })
                    if (planted.Add((pass, start + edge))) chunk[edge] ^= 1L << (pass + 3);
                for (var k = r.Next(0, 6); k > 0; k--)
                {
                    var j = r.Next(chunk.Length);
                    if (!planted.Add((pass, start + j))) continue;
                    chunk[j] ^= 1L << r.Next(64);
                }
            });
            Assert.Equal(planted.Count, res.Errors);
        }
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.True(MemStability.Run(64L << 20, 3, null, cts.Token).Cancelled);
        Assert.Equal(live, BenchMemory.LiveBytes);
        Assert.Equal(0, MemStability.Run(0, 1, null, CancellationToken.None).Passes);
    }

    [Fact]
    public void Задержки_статистика_и_простои()
    {
        var r = new Random(395);
        for (var i = 0; i < 2000; i++)
        {
            var v = Enumerable.Range(0, r.Next(1, 300)).Select(_ => r.NextDouble() * r.Next(1, 20)).ToList();
            var (mean, p99, max) = TimerLatency.Stats(v);
            Assert.InRange(mean, v.Min() - 1e-9, max + 1e-9);
            Assert.True(p99 <= max + 1e-12 && p99 >= v.Min());
        }
        Assert.Equal((0.0, 0.0, 0.0), TimerLatency.Stats(Array.Empty<double>()));
        var stamps = new List<double>();
        var t = 0.0;
        var expected = 0;
        for (var i = 0; i < 5000; i++)
        {
            var gap = r.Next(50) == 0 ? 2e-4 + r.NextDouble() * 1e-3 : 1e-6;
            if (gap > TimerLatency.GapThreshold) expected++;
            stamps.Add(t += gap);
        }
        Assert.Equal(expected, TimerLatency.Gaps(stamps, TimerLatency.GapThreshold).Count);
        var real = TimerLatency.Run(20, 0.05, CancellationToken.None);
        Assert.True(real.SleepMaxMs >= real.SleepP99Ms && real.SleepP99Ms >= 0 && real.Seconds > 0);
    }

    [Fact]
    public void Диск_с_очередью_32_быстрее_по_одному_и_файл_удаляется()
    {
        var fs = new FakeBenchFileSystem { OpLatency = 100e-6 };
        var res = DiskBenchmark.Run(fs, @"D:\x", new DiskOptions(64L << 20, RndSeconds: 0.05), null, CancellationToken.None, fs);
        Assert.True(res.RndReadQ32Iops > res.RndReadIops * 2, $"{res.RndReadQ32Iops} vs {res.RndReadIops}");
        Assert.True(res.RndWriteQ32 > 0);
        Assert.Empty(fs.Existing);
        // Отмена посреди очереди 32 - файл всё равно удалён.
        var cts = new CancellationTokenSource();
        var fs2 = new FakeBenchFileSystem();
        var p = new SyncProgress(b => { if (b.StageKey == "Tests.RndReadQ32") cts.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => DiskBenchmark.Run(fs2, @"D:\x", new DiskOptions(16L << 20, RndSeconds: 0.05), p, cts.Token, fs2));
        Assert.Empty(fs2.Existing);
        Assert.Single(fs2.Created);
    }

    private sealed class SyncProgress(Action<BenchProgress> a) : IProgress<BenchProgress>
    {
        public void Report(BenchProgress value) => a(value);
    }
}
