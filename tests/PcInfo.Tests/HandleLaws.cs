using System.Diagnostics;
using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Ports;
using PcInfo.Platform;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Хэндлы ядра (ревью 30.10, В10: +2-3 за каждое окно с настоящими источниками). Каждый источник 20 раз подряд:
/// число хэндлов процесса после прогрева не растёт.
/// </summary>
[Collection("memory")]
public class HandleLaws
{
    private static int Handles()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var p = Process.GetCurrentProcess();
        return p.HandleCount;
    }

    private static (int Warm, int Last, string Trace) Measure(Action once, int n = 20)
    {
        var list = new List<int>();
        for (var i = 0; i < n; i++)
        {
            once();
            list.Add(Handles());
        }
        return (list[2], list[^1], string.Join(",", list));
    }

    public static IEnumerable<object[]> Sources() => new[]
    {
        new object[] { "hardware" }, new object[] { "lhm" }, new object[] { "cpuclock" }, new object[] { "usb" }, new object[] { "ports" },
    };

    // С настоящими источниками ПК (LHM открывает драйвер): идёт вместе с настоящими запусками, не в покрытии CI -
    // после 20 открытий LHM сборщик покрытия терял счёт PcInfo.Platform.
    [Theory]
    [Trait("Kind", "Launch")]
    [MemberData(nameof(Sources))]
    public void Источник_этого_ПК_двадцать_раз_хэндлы_не_растут(string name)
    {
        Action once = name switch
        {
            "hardware" => () => HardwareCollector.Collect(RealSources.Hardware()),
            "lhm" => () => { using var s = new LhmSensorSource(false); s.Read(); s.Read(); },
            "cpuclock" => () => { using var c = new WindowsCpuClock(); c.ReadMhz(); },
            "usb" => () => { var u = new UsbSource(); u.Devices(); u.FreePorts(); },
            _ => () => PortList.Listening(new IpHelperPortSource(), new ProcessInfoSource(), Lang.Ru),
        };
        var (warm, last, trace) = Measure(once);
        var dump = Environment.GetEnvironmentVariable("PCINFO_HANDLES_DUMP");
        if (!string.IsNullOrEmpty(dump)) File.AppendAllText(dump, name + ": " + trace + Environment.NewLine);
        Assert.True(last - warm <= 6, $"{name}: хэндлы {trace}");
    }
}
