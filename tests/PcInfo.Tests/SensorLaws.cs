using PcInfo.Core.Demo;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;
using Xunit;

namespace PcInfo.Tests;

public class SensorHistoryLaws
{
    [Fact]
    public void Два_часа_ускоренного_времени_с_шумом_и_пропусками_память_не_растёт()
    {
        var src = new DemoSensorSource(seed: 3, gapChance: 0.2);
        var h = new SensorHistory(300, 600);
        var r = new Random(4);
        int maxPoints = 0, maxSeries = 0;
        var t = 0.0;
        for (var i = 0; i < 7200; i++)
        {
            t += 0.5 + r.NextDouble(); // секунда с дрожанием
            var readings = src.Read().ToList();
            // Временами появляется и пропадает лишний датчик: его история не должна копиться.
            if (i % 997 < 30) readings.Add(new SensorReading("/temp/" + (i / 997), "USB", DeviceKind.Other, "x", SensorKind.Temperature, 30));
            h.Add(t, readings);
            maxPoints = Math.Max(maxPoints, h.TotalPoints);
            maxSeries = Math.Max(maxSeries, h.SeriesCount);
            if (i % 500 == 0)
                foreach (var id in h.Ids)
                {
                    var pts = h.Points(id);
                    Assert.True(pts.Count <= h.Capacity);
                    Assert.All(pts, p => Assert.InRange(p.T, h.Now - h.Window, h.Now));
                    Assert.All(pts, p => Assert.True(double.IsFinite(p.Value)));
                    Assert.Equal(pts.OrderBy(p => p.T), pts);
                }
        }
        Assert.True(maxSeries <= DemoSensorSource.Catalog.Length + 1, $"рядов {maxSeries}");
        Assert.True(maxPoints <= (DemoSensorSource.Catalog.Length + 1) * 600, $"точек {maxPoints}");
        Assert.InRange(h.SeriesCount, DemoSensorSource.Catalog.Length, DemoSensorSource.Catalog.Length + 1);
    }

    [Fact]
    public void Время_назад_и_NaN_пропускаются()
    {
        var h = new SensorHistory(300, 10);
        var r = new SensorReading("a", "d", DeviceKind.Cpu, "n", SensorKind.Temperature, 50);
        h.Add(10, new[] { r });
        h.Add(5, new[] { r with { Value = 99 } });
        h.Add(double.NaN, new[] { r with { Value = 99 } });
        h.Add(11, new[] { r with { Value = double.NaN } });
        Assert.Single(h.Points("a"));
        Assert.Equal((50.0, 50.0), h.Range("a"));
        for (var i = 0; i < 50; i++) h.Add(12 + i, new[] { r with { Value = i } });
        Assert.Equal(10, h.Points("a").Count);
        Assert.Equal((40.0, 49.0), h.Range("a"));
    }

    [Fact]
    public void Пропавший_датчик_уходит_из_истории_через_окно()
    {
        var h = new SensorHistory(60, 100);
        h.Add(0, new[] { new SensorReading("gone", "d", DeviceKind.Gpu, "n", SensorKind.Load, 5) });
        for (var t = 1; t <= 61; t++) h.Add(t, new[] { new SensorReading("stay", "d", DeviceKind.Gpu, "n", SensorKind.Load, t) });
        Assert.DoesNotContain("gone", h.Ids);
        Assert.Null(h.Last("gone"));
        Assert.Empty(h.Points("gone"));
        Assert.Null(h.Range("gone"));
    }
}

public class OverheatLaws
{
    private static SensorReading Cpu(double? v, string id = "cpu") => new(id, "CPU", DeviceKind.Cpu, "Package", SensorKind.Temperature, v);

    [Fact]
    public void Дрожание_у_порога_даёт_одно_предупреждение_на_эпизод()
    {
        var m = new OverheatMonitor(new Thresholds(90, 85, 65, 80), hysteresis: 5);
        var alerts = 0;
        foreach (var v in new double[] { 80, 89, 90, 89.5, 91, 88, 90, 86, 92, 85.1, 90 }) alerts += m.Check(new[] { Cpu(v) }).Count;
        Assert.Equal(1, alerts);
        alerts += m.Check(new[] { Cpu(84.9) }).Count; // ниже порог - гистерезис: эпизод кончился
        alerts += m.Check(new[] { Cpu(90) }).Count;
        Assert.Equal(2, alerts);
    }

    [Fact]
    public void Молчащий_датчик_не_кончает_эпизод_и_не_будит()
    {
        var m = new OverheatMonitor(Thresholds.Default);
        Assert.Single(m.Check(new[] { Cpu(95) }));
        Assert.Empty(m.Check(new[] { Cpu(null) }));
        Assert.Empty(m.Check(new[] { Cpu(double.NaN) }));
        Assert.Empty(m.Check(new[] { Cpu(95) }));
        Assert.Contains("cpu", m.Hot);
    }

    [Fact]
    public void На_случайных_блужданиях_предупреждений_ровно_столько_сколько_эпизодов()
    {
        var r = new Random(41);
        for (var run = 0; run < 300; run++)
        {
            var limits = new Thresholds(r.Next(60, 100), r.Next(60, 100), r.Next(40, 80), r.Next(50, 90));
            var hyst = r.Next(1, 8);
            var m = new OverheatMonitor(limits, hyst);
            var v = 50.0;
            var hot = false;
            var expected = 0;
            var got = 0;
            for (var i = 0; i < 400; i++)
            {
                v = Math.Clamp(v + (r.NextDouble() - 0.45) * 6, 20, 120);
                double? reading = r.Next(15) == 0 ? null : v;
                got += m.Check(new[] { Cpu(reading), new SensorReading("load", "CPU", DeviceKind.Cpu, "Total", SensorKind.Load, 100) }).Count;
                if (reading is { } x)
                {
                    if (!hot && x >= limits.Cpu) { hot = true; expected++; }
                    else if (hot && x < limits.Cpu - hyst) hot = false;
                }
            }
            Assert.Equal(expected, got);
        }
    }

    [Fact]
    public void Пороги_по_типу_устройства()
    {
        var m = new OverheatMonitor(new Thresholds(90, 80, 60, 70));
        var a = m.Check(new[]
        {
            new SensorReading("g", "GPU", DeviceKind.Gpu, "Core", SensorKind.Temperature, 81),
            new SensorReading("s", "SSD", DeviceKind.Storage, "T", SensorKind.Temperature, 59),
            new SensorReading("b", "MB", DeviceKind.Board, "T", SensorKind.Temperature, 70),
            new SensorReading("m", "RAM", DeviceKind.Memory, "T", SensorKind.Temperature, 999),
            new SensorReading("f", "GPU", DeviceKind.Gpu, "Fan", SensorKind.Fan, 5000),
        });
        Assert.Equal(new[] { "g", "b" }, a.Select(x => x.Sensor.Id).ToArray());
        Assert.Equal(80, a[0].Limit);
    }

    // Алексей 25.10: NVMe показывал «Warning Temperature 99 °C» и «Critical Temperature 109 °C» красным - это пороги
    // из паспорта диска, а не температура. Закон: пороги не считаются перегревом, настоящая температура - считается.
    [Fact]
    public void Пороги_из_паспорта_диска_не_перегрев()
    {
        foreach (var n in new[] { "Warning Temperature", "Critical Temperature", "CPU Temperature Limit", "TjMax", "Core Tj Max" })
            Assert.True(SensorRules.IsThreshold(n), n);
        foreach (var n in new[] { "Composite Temperature", "Temperature 1", "Core (Tctl/Tdie)", "GPU Hot Spot", "", null })
            Assert.False(SensorRules.IsThreshold(n), n ?? "null");
        var m = new OverheatMonitor(new Thresholds(90, 80, 60, 70));
        var a = m.Check(new[]
        {
            new SensorReading("w", "AGI1T0G43AI818", DeviceKind.Storage, "Warning Temperature", SensorKind.Temperature, 99),
            new SensorReading("c", "AGI1T0G43AI818", DeviceKind.Storage, "Critical Temperature", SensorKind.Temperature, 109),
            new SensorReading("t", "AGI1T0G43AI818", DeviceKind.Storage, "Composite Temperature", SensorKind.Temperature, 61),
        });
        Assert.Equal(new[] { "t" }, a.Select(x => x.Sensor.Id).ToArray());
    }

    [Fact]
    public void У_каждого_типа_устройства_есть_подпись_на_двух_языках()
    {
        foreach (var k in Enum.GetValues<DeviceKind>())
        {
            var (ru, en) = PcInfo.Core.Strings.Pair(SensorRules.DeviceKey(k));
            Assert.False(string.IsNullOrWhiteSpace(ru), k.ToString());
            Assert.False(string.IsNullOrWhiteSpace(en), k.ToString());
        }
    }
}
