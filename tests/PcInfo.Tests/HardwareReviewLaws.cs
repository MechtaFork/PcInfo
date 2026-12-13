using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Sources;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Находки ревью 30.10 в блоке «Железо»: Б3, В1, В2.</summary>
public class HardwareReviewLaws
{
    private static HardwareSnapshot WithModes(int wmiHz, params DisplayMode[] modes)
    {
        var f = Synthetic.Laptop();
        var key = Fixture.Key(WmiNs.Cimv2, "Win32_VideoController");
        var rows = f.Wmi[key].Rows!.Select(r => r.Str("Name")!.Contains("Intel")
            ? new WmiRow(r.Values.Where(p => p.Key != "CurrentRefreshRate").Append(new KeyValuePair<string, object?>("CurrentRefreshRate", (uint)wmiHz))) : r).ToArray();
        f.Wmi[key] = WmiResult.Ok(rows);
        f.Displays.Clear();
        f.Displays.AddRange(modes);
        return HardwareCollector.Collect(new FixtureSources(f).All());
    }

    private static int? IntelHz(HardwareSnapshot s) => s.Gpus.Single(g => g.Name.Contains("Intel")).RefreshHz;

    // Б3: у видеокарты «239 Гц» из WMI от отключённого монитора, а подключённый DELL работает на 60 Гц.
    [Fact]
    public void Частота_экрана_видеокарты_из_режима_экрана_а_WMI_только_запасом()
    {
        var on60 = WithModes(239, new DisplayMode(@"\\.\DISPLAY1", @"\\?\DISPLAY#DELA1F4#x", 2560, 1600, 60, true));
        Assert.Equal(60, IntelHz(on60));
        // Режима с таким разрешением нет (экран отключён) - частоту не выдумываем из WMI.
        var other = WithModes(239, new DisplayMode(@"\\.\DISPLAY1", @"\\?\DISPLAY#DELA1F4#x", 1920, 1080, 60, true));
        Assert.Null(IntelHz(other));
        // Режимов не узнать вовсе - тогда WMI.
        Assert.Equal(239, IntelHz(WithModes(239)));
        // Два экрана одного разрешения - главный.
        var two = WithModes(239,
            new DisplayMode(@"\\.\DISPLAY2", "b", 2560, 1600, 75, false),
            new DisplayMode(@"\\.\DISPLAY1", "a", 2560, 1600, 144, true));
        Assert.Equal(144, IntelHz(two));
        var text = InfoSections.ToText(InfoSections.Build(on60, Lang.Ru));
        Assert.DoesNotContain("239", text);
    }

    // В1: «Текущая частота» из Win32_Processor.CurrentClockSpeed у AMD всегда равна базовой - неправда рядом с живой.
    // В2: «SMART: нужен запуск от администратора» дважды в одной карточке.
    [Fact]
    public void Нет_строки_частоты_WMI_и_пометка_SMART_одна()
    {
        var s = HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var secs = InfoSections.Build(s, lang);
            var cpu = secs.Single(x => x.Id == HardwareCollector.Sections.Cpu);
            Assert.DoesNotContain(cpu.Groups.SelectMany(g => g.Rows), r => r.Label == Strings.T("Row.CurClock", lang));
            var disks = secs.Single(x => x.Id == HardwareCollector.Sections.Disks);
            var needs = Strings.T("Note.NeedsAdmin", lang);
            var count = disks.Notes.Count(n => n.Contains(needs)) + disks.Groups.SelectMany(g => g.Rows).Count(r => r.Value.Contains(needs));
            Assert.Equal(1, count);
        }
    }
}

/// <summary>Частота процессора у Windows (PDH) - на настоящем ПК, без прав.</summary>
public class WindowsCpuClockLaws
{
    [Fact]
    public void Счётчик_Windows_даёт_правдоподобную_частоту_и_закрывается()
    {
        for (var i = 0; i < 20; i++)
        {
            using var c = new PcInfo.Platform.WindowsCpuClock();
            double? v = null;
            for (var k = 0; k < 3 && v is null; k++)
            {
                Thread.Sleep(120);
                v = c.ReadMhz();
            }
            Assert.True(v is null or (> 100 and < 10000), $"{v}");
            if (i == 0) Assert.NotNull(v); // на Windows 10/11 счётчик есть всегда
        }
    }
}

/// <summary>Счётчики Windows для «Обзора» на настоящем ПК, без прав.</summary>
public class SystemStatsLaws
{
    [Fact]
    public void Память_диски_и_сеть_этого_ПК()
    {
        using var src = new PcInfo.Platform.SystemStatsSource();
        src.Read();
        Thread.Sleep(300);
        var s = src.Read();
        Assert.True(s.MemTotal > 1L << 30 && s.MemFree > 0 && s.MemFree < s.MemTotal);
        Assert.NotEmpty(s.Disks);
        Assert.Contains(s.Disks, d => d.Name.Contains("C:"));
        Assert.All(s.Disks, d => Assert.True(d.ActivePercent is null or (>= 0 and <= 100)));
        Assert.All(s.Nets, n => Assert.True(n.RxBps is null or >= 0));
        var items = PcInfo.Core.Overview.OverviewBuilder.Build(s, Array.Empty<PcInfo.Core.Sensors.SensorReading>(), PcInfo.Core.Lang.Ru);
        Assert.NotNull(items.Single(i => i.Kind == PcInfo.Core.Overview.OverviewKind.Memory).Percent);
        var dump = Environment.GetEnvironmentVariable("PCINFO_STATS_DUMP");
        if (!string.IsNullOrEmpty(dump))
            File.WriteAllLines(dump, items.Select(i => i.Title + " | " + PcInfo.App.ViewModels.OverviewViewModel.ShortValue(i, PcInfo.Core.Lang.Ru)));
    }
}
