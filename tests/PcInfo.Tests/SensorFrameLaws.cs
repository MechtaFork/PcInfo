using PcInfo.Core.Sensors;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Кадр датчиков на поддельных «сырых» ответах библиотеки (ревью 30.10: А2, Б2, В4, В11). Законы не зависят
/// от того, на каком ПК и с какими правами их гоняют.
/// </summary>
public class SensorFrameLaws
{
    private static readonly SensorKind[] Kinds = Enum.GetValues<SensorKind>();
    private static readonly DeviceKind[] Devices = Enum.GetValues<DeviceKind>();

    /// <summary>Случайный сырой кадр: повторы кодов и имён, нули, NaN, пороги, null.</summary>
    private static List<SensorReading?> RawFrame(Random r)
    {
        var n = r.Next(0, 40);
        var list = new List<SensorReading?>();
        for (var i = 0; i < n; i++)
        {
            if (r.Next(30) == 0) { list.Add(null); continue; }
            var dev = Devices[r.Next(Devices.Length)];
            var kind = Kinds[r.Next(Kinds.Length)];
            var id = "/" + dev.ToString().ToLowerInvariant() + "/" + kind.ToString().ToLowerInvariant() + "/" + r.Next(4); // часто совпадают
            var name = r.Next(8) == 0 ? "Warning Temperature" : "S" + r.Next(5);
            double? v = r.Next(6) switch
            {
                0 => 0,
                1 => null,
                2 => double.NaN,
                3 => -r.NextDouble() * 10,
                _ => r.NextDouble() * 5000,
            };
            list.Add(new SensorReading(id, "Dev " + dev, dev, name, kind, v));
        }
        return list;
    }

    // А2: без прав LHM отдаёт 0 МГц и 0 Вт у процессора как настоящие значения, окно рисовало графики-нули.
    [Fact]
    public void Ноль_от_датчика_без_прав_это_нет_данных_а_не_число()
    {
        var r = new Random(301);
        for (var run = 0; run < 500; run++)
        {
            var raw = RawFrame(r);
            var outFrame = SensorFrame.Normalize(raw, isAdmin: false);
            foreach (var o in outFrame)
            {
                if (o.Value is not { } v) continue;
                Assert.True(double.IsFinite(v), o.Id);
                if (o.Kind is SensorKind.Temperature or SensorKind.Clock or SensorKind.Power)
                    Assert.True(v > 0, $"{o.Kind} {v} без прав показан числом");
            }
        }
        // Нагрузка 0 % - честное «простаивает», её не прячем; положительные значения не трогаются.
        var f = SensorFrame.Normalize(new SensorReading?[]
        {
            new("/cpu/load/0", "CPU", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 0),
            new("/cpu/clock/1", "CPU", DeviceKind.Cpu, "Core #1", SensorKind.Clock, 3400.5),
            new("/cpu/power/0", "CPU", DeviceKind.Cpu, "Package", SensorKind.Power, 0),
        }, isAdmin: false);
        Assert.Equal(0, f.Single(x => x.Kind == SensorKind.Load).Value);
        Assert.Equal(3400.5, f.Single(x => x.Kind == SensorKind.Clock).Value);
        Assert.Null(f.Single(x => x.Kind == SensorKind.Power).Value);
    }

    // Б2: два разных датчика с одним кодом сливались в одну строку с графиком-пилой.
    [Fact]
    public void Коды_датчиков_в_кадре_уникальны_и_ничего_не_теряется()
    {
        var r = new Random(302);
        for (var run = 0; run < 500; run++)
        {
            var raw = RawFrame(r);
            var admin = r.Next(2) == 0;
            var a = SensorFrame.Normalize(raw, admin);
            var expected = raw.Count(x => x is not null && !SensorRules.IsThreshold(x.Name));
            Assert.Equal(expected, a.Count);
            Assert.Equal(a.Count, a.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
            // Тот же сырой кадр - те же коды (иначе история рвётся каждую секунду).
            var b = SensorFrame.Normalize(raw, admin);
            Assert.Equal(a.Select(x => x.Id), b.Select(x => x.Id));
        }
    }

    // В4: шесть строк «D3D Copy» у видеокарты не различить.
    [Fact]
    public void Имена_датчиков_одного_устройства_и_типа_различимы()
    {
        var r = new Random(303);
        for (var run = 0; run < 500; run++)
        {
            var a = SensorFrame.Normalize(RawFrame(r), r.Next(2) == 0);
            foreach (var g in a.GroupBy(x => (x.Device, x.Kind)))
                Assert.Equal(g.Count(), g.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count());
        }
        var copies = Enumerable.Range(0, 6).Select(i => (SensorReading?)new SensorReading("/gpu/load/" + (10 + i), "GPU", DeviceKind.Gpu, "D3D Copy", SensorKind.Load, i));
        var names = SensorFrame.Normalize(copies, true).Select(x => x.Name).ToList();
        Assert.Equal(new[] { "D3D Copy 1", "D3D Copy 2", "D3D Copy 3", "D3D Copy 4", "D3D Copy 5", "D3D Copy 6" }, names);
    }

    // А2: плашка обещает «частоту процессора по данным Windows» - значит без прав она есть всегда, когда Windows её знает.
    [Fact]
    public void Без_прав_частота_процессора_берётся_у_Windows()
    {
        var r = new Random(304);
        for (var run = 0; run < 300; run++)
        {
            var mhz = 800 + r.NextDouble() * 5000;
            var cores = r.Next(1, 17);
            var raw = new List<SensorReading?> { new("/amdcpu/0/load/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 12) };
            for (var i = 0; i < cores; i++)
                raw.Add(new SensorReading($"/amdcpu/0/clock/{i}", "AMD Ryzen 7 5700X", DeviceKind.Cpu, $"Core #{i + 1}", SensorKind.Clock, r.Next(2) == 0 ? 0 : null));
            var f = SensorFrame.Normalize(raw, isAdmin: false, windowsCpuMhz: mhz);
            var clocks = f.Where(x => x.DeviceKind == DeviceKind.Cpu && x.Kind == SensorKind.Clock && x.Value is not null).ToList();
            var w = Assert.Single(clocks);
            Assert.Equal(SensorFrame.WindowsCpuClockId, w.Id);
            Assert.Equal(mhz, w.Value!.Value, 6);
            Assert.Equal("AMD Ryzen 7 5700X", w.Device);
        }
        // Библиотека сама знает частоты (от администратора) - второй строки от Windows нет.
        var admin = SensorFrame.Normalize(new SensorReading?[]
        {
            new("/cpu/clock/1", "CPU", DeviceKind.Cpu, "Core #1", SensorKind.Clock, 4100),
        }, isAdmin: true, windowsCpuMhz: 3900);
        Assert.DoesNotContain(admin, x => x.Id == SensorFrame.WindowsCpuClockId);
        // Windows частоту не отдал (0, NaN) - ничего не выдумываем.
        foreach (var bad in new double?[] { null, 0, -5, double.NaN, double.PositiveInfinity })
            Assert.DoesNotContain(SensorFrame.Normalize(new SensorReading?[] { new("/cpu/load/0", "CPU", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 3) }, false, bad),
                x => x.Kind == SensorKind.Clock);
    }
}
