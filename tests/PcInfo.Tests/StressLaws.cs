using System.Diagnostics;
using PcInfo.Core.Bench;
using PcInfo.Core.Sensors;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 6: стресс процессора, троттлинг, история и сравнение. Стресс в законах - доли секунды и 1-2 потока.</summary>
[Collection("memory")]
public class StressLaws
{
    [Fact]
    public void Стоп_останавливает_все_потоки_меньше_чем_за_секунду()
    {
        foreach (var kind in Enum.GetValues<StressKind>())
            for (var threads = 1; threads <= 2; threads++)
            {
                using var s = new StressSession(kind, threads, priority: ThreadPriority.BelowNormal);
                s.Start();
                for (var i = 0; i < 100 && s.Ops == 0; i++) Thread.Sleep(5);
                Assert.Equal(threads, s.AliveThreads);
                Thread.Sleep(80);
                var sw = Stopwatch.StartNew();
                Assert.True(s.Stop(TimeSpan.FromSeconds(1)), $"{kind}: потоки живы после Стоп");
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"{kind}: Стоп {sw.ElapsedMilliseconds} мс");
                Assert.Equal(0, s.AliveThreads);
                Assert.True(s.Ops > 0);
                var ops = s.Ops;
                Thread.Sleep(30);
                Assert.Equal(ops, s.Ops); // после Стоп никто не работает
            }
    }

    [Fact]
    public void Срок_кончается_сам_и_потоки_освобождаются()
    {
        var before = Process.GetCurrentProcess().Threads.Count;
        for (var i = 0; i < 5; i++)
        {
            using var s = new StressSession(StressKind.Mixed, 2, TimeSpan.FromMilliseconds(150), ThreadPriority.BelowNormal);
            s.Start();
            Assert.True(s.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(s.IsRunning);
            Assert.InRange(s.Elapsed.TotalMilliseconds, 140, 1500);
        }
        Assert.True(Process.GetCurrentProcess().Threads.Count <= before + 4, "потоки стресса не освободились");
        Assert.Throws<ArgumentOutOfRangeException>(() => new StressSession(StressKind.Integer, 0));
        using var twice = new StressSession(StressKind.Integer, 1, TimeSpan.FromMilliseconds(20));
        twice.Start();
        Assert.Throws<InvalidOperationException>(twice.Start);
    }

    /// <summary>Синтетический ряд частоты раз в 0,5 с.</summary>
    private static List<SensorPoint> Series(double seconds, Func<double, double> f, Random? noise = null, double amp = 0)
    {
        var list = new List<SensorPoint>();
        for (var t = 0.0; t <= seconds; t += 0.5)
            list.Add(new SensorPoint(t, f(t) + (noise is null ? 0 : (noise.NextDouble() - 0.5) * 2 * amp)));
        return list;
    }

    [Fact]
    public void Троттлинг_на_синтетических_рядах()
    {
        var r = new Random(371);
        for (var run = 0; run < 200; run++)
        {
            var baseMhz = 2000 + r.NextDouble() * 3000;
            var len = 90 + r.NextDouble() * 200;

            // Ровно и шум до ±2 % - не троттлинг.
            var flat = ThrottleAnalyzer.Analyze(Series(len, _ => baseMhz, r, baseMhz * 0.02));
            Assert.False(flat.Throttled, $"ровно {baseMhz:F0}: {flat}");

            // Ступенька на 6-30 % после базы - троттлинг, примерно в момент ступеньки.
            var at = 40 + r.NextDouble() * (len - 60);
            var drop = 6 + r.NextDouble() * 24;
            var step = ThrottleAnalyzer.Analyze(Series(len, t => t < at ? baseMhz : baseMhz * (1 - drop / 100), r, baseMhz * 0.01));
            Assert.True(step.Throttled, $"ступенька {drop:F1} % на {at:F0} с: {step}");
            Assert.InRange(step.DropPercent!.Value, drop - 3, drop + 3);
            Assert.InRange(step.AfterSeconds!.Value, at - 1, at + ThrottleAnalyzer.Window + 1);

            // Плавное падение на 15 % к концу - троттлинг.
            var smooth = ThrottleAnalyzer.Analyze(Series(len, t => baseMhz * (1 - 0.15 * Math.Max(0, t - 30) / (len - 30))));
            Assert.True(smooth.Throttled, $"плавно: {smooth}");

            // Короткий провал (3 с) и возврат - не троттлинг.
            var dip = ThrottleAnalyzer.Analyze(Series(len, t => t > 50 && t < 53 ? baseMhz * 0.6 : baseMhz));
            Assert.False(dip.Throttled, $"провал: {dip}");
        }
        // Пустые датчики (без прав частоты нет) - «нет данных», не «троттлинга нет».
        Assert.Equal(ThrottleReason.NoData, ThrottleAnalyzer.Analyze(null).Reason);
        Assert.Equal(ThrottleReason.NoData, ThrottleAnalyzer.Analyze(new[] { new SensorPoint(0, double.NaN), new SensorPoint(1, 0) }).Reason);
    }

    [Fact]
    public void Причина_троттлинга_по_датчикам()
    {
        var clock = Series(120, t => t < 60 ? 4500 : 3900);
        var hot = Series(120, t => t < 55 ? 70 + t / 3 : 95);
        var cool = Series(120, _ => 60);
        var shelf = Series(120, t => t < 50 ? 60 + t : 110); // мощность вышла на полку
        var wobble = Series(120, t => 60 + 30 * Math.Sin(t));
        Assert.Equal(ThrottleReason.Thermal, ThrottleAnalyzer.Analyze(clock, hot, shelf, tempLimit: 95).Reason);
        Assert.Equal(ThrottleReason.Power, ThrottleAnalyzer.Analyze(clock, cool, shelf, tempLimit: 95).Reason);
        Assert.Equal(ThrottleReason.Unknown, ThrottleAnalyzer.Analyze(clock, cool, wobble, tempLimit: 95).Reason);
        Assert.Equal(ThrottleReason.Unknown, ThrottleAnalyzer.Analyze(clock).Reason);
    }

    [Fact]
    public void История_переживает_битый_JSON_и_хранит_прогоны()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PcInfo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "history.json");
        var r = new Random(372);
        foreach (var junk in new[] { "", "{", "[]", "{\"runs\": 5}", "{\"runs\": [1, null, {\"test\": 3}]}", "\u0000\u0001", "{\"runs\":[{\"test\":\"x\",\"when\":\"не дата\"}]}" })
        {
            File.WriteAllText(path, junk);
            var h = new BenchHistory(path);
            h.Add(new BenchRecord("cpu.stress", new DateTime(2026, 10, 30), new Dictionary<string, double> { ["cpu.ops"] = r.Next(1, 1000) }, 100));
            var again = new BenchHistory(path);
            Assert.Single(again.Records);
            Assert.False(again.WasBroken);
        }
        // Сохранение и загрузка - те же числа; хранится не больше MaxRecords.
        File.Delete(path);
        var hist = new BenchHistory(path);
        for (var i = 0; i < BenchHistory.MaxRecords + 20; i++)
            hist.Add(new BenchRecord(i % 2 == 0 ? "a" : "b", new DateTime(2026, 10, 30).AddMinutes(i), new Dictionary<string, double> { ["m"] = i + 0.25, ["bad"] = double.NaN }));
        var loaded = new BenchHistory(path);
        Assert.Equal(BenchHistory.MaxRecords, loaded.Records.Count);
        Assert.Equal(hist.Records.Select(x => x.Metrics["m"]), loaded.Records.Select(x => x.Metrics["m"]));
        Assert.False(loaded.Records[0].Metrics.ContainsKey("bad"));
        Assert.Equal("b", loaded.Last("b")!.TestId);
        Assert.Null(new BenchHistory(null).Last("a"));
        try { Directory.Delete(dir, true); } catch { /* временная папка закона */ }
    }

    [Fact]
    public void Сравнение_прогонов_симметрично()
    {
        var r = new Random(373);
        var keys = new[] { "cpu.ops", "mem.latency", "cpu.temp.max", "disk.read", "cpu.drop", "mem.errors", "timer.jitter.ms" };
        for (var run = 0; run < 500; run++)
        {
            Dictionary<string, double> M() => keys.Where(_ => r.Next(4) > 0).ToDictionary(k => k, _ => r.Next(5) == 0 ? -1 : r.NextDouble() * 100 + 0.01);
            var a = new BenchRecord("t", DateTime.Today, M());
            var b = new BenchRecord("t", DateTime.Today, M());
            var ab = BenchMetrics.Compare(a, b).ToDictionary(x => x.Key);
            var ba = BenchMetrics.Compare(b, a).ToDictionary(x => x.Key);
            Assert.Equal(ab.Keys.OrderBy(k => k), ba.Keys.OrderBy(k => k));
            foreach (var (k, x) in ab)
            {
                var y = ba[k];
                Assert.Equal(1.0, (1 + x.Change) * (1 + y.Change), 9);
                if (x.Change != 0) Assert.NotEqual(x.Better, y.Better);
                Assert.Equal(x.Before, y.After);
            }
        }
        Assert.True(BenchMetrics.HigherIsBetter("cpu.ops"));
        Assert.False(BenchMetrics.HigherIsBetter("mem.latency"));
        Assert.False(BenchMetrics.HigherIsBetter("cpu.drop"));
    }
}
