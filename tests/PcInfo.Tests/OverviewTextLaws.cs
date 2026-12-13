using PcInfo.Core;
using PcInfo.Core.Overview;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Сводка «Обзора» текстом для бота n8n (/pc, Алексей 04.11): тот же OverviewBuilder, всё, что видно в окне, есть в
/// тексте, «нет данных» не выдаётся за ноль, длина влезает в одно сообщение Telegram.
/// </summary>
public class OverviewTextLaws
{
    private static readonly DateTime When = new(2026, 11, 29, 21, 5, 0);

    private static OverviewItem Item(OverviewKind k, string id, double? pct = 40, double? temp = 55, double? mhz = 4520,
        long? used = 22L << 30, long? total = 32L << 30, double? inB = 1000, double? outB = 2000, string? model = "M") =>
        new(id, k, k.ToString(), model, pct, temp, mhz, used, total, inB, outB);

    private static IReadOnlyList<OverviewItem> All() => new[]
    {
        Item(OverviewKind.Cpu, OverviewBuilder.CpuId, model: "AMD Ryzen 7 5700X"),
        Item(OverviewKind.Memory, OverviewBuilder.MemoryId, model: null),
        Item(OverviewKind.Disk, "ov/disk/0", model: null),
        Item(OverviewKind.Gpu, "ov/gpu/g", model: "RTX"),
        Item(OverviewKind.Network, "ov/net/e", model: null),
    };

    [Fact]
    public void Every_item_becomes_one_line_with_its_title_and_numbers()
    {
        var text = OverviewText.Format(All(), Lang.Ru, true, When);
        var lines = text.Split('\n');
        Assert.Equal(6, lines.Length);
        Assert.StartsWith("🖥 Сведения о ПК 21:05", lines[0]);
        Assert.Contains("Cpu (AMD Ryzen 7 5700X): 40 %, 55 °C, 4,52 ГГц", lines[1]);
        Assert.Contains("Memory: 40 %, 22 ГБ / 32 ГБ", lines[2]);
        Assert.Contains("активность 40 %", lines[3]);
        Assert.Contains("занято 22 ГБ / 32 ГБ", lines[3]);
        Assert.Contains("видеопамять 22 ГБ / 32 ГБ", lines[4]);
        Assert.Contains("55 °C", lines[4]);
        Assert.Contains("↓ " + Units.Rate(1000, Lang.Ru) + " ↑ " + Units.Rate(2000, Lang.Ru), lines[5]);
    }

    [Fact]
    public void English_has_no_russian_words()
    {
        var text = OverviewText.Format(All(), Lang.En, false, When);
        Assert.StartsWith("🖥 PC info 21:05", text);
        Assert.DoesNotMatch("[а-яА-ЯёЁ]", text);
        Assert.Contains("VRAM", text);
    }

    [Fact]
    public void Missing_cpu_temperature_without_admin_says_why_and_with_admin_is_a_dash()
    {
        var items = new[] { Item(OverviewKind.Cpu, OverviewBuilder.CpuId, temp: null) };
        Assert.Contains("нужны права администратора", OverviewText.Format(items, Lang.Ru, false, When));
        var admin = OverviewText.Format(items, Lang.Ru, true, When);
        Assert.DoesNotContain("администратора", admin);
        Assert.Contains(", -, ", admin);
    }

    [Fact]
    public void No_items_says_no_data()
    {
        Assert.Contains("Нет данных", OverviewText.Format(null, Lang.Ru, true, When));
        Assert.Contains("No sensor data", OverviewText.Format(Array.Empty<OverviewItem>(), Lang.En, true, When));
    }

    [Fact]
    public void Law_random_items_never_throw_never_show_zero_for_missing_and_fit_one_message()
    {
        var r = new Random(29);
        for (var n = 0; n < 2000; n++)
        {
            double? D() => r.Next(4) == 0 ? null : r.NextDouble() * 100;
            long? L() => r.Next(4) == 0 ? null : r.NextInt64(1L << 42);
            var items = Enumerable.Range(0, r.Next(0, 60)).Select(i => new OverviewItem("id" + i, (OverviewKind)r.Next(5),
                "T" + i, r.Next(3) == 0 ? null : new string('x', r.Next(0, 300)), D(), D(), D(), L(), L(), D(), D())).ToList();
            var lang = r.Next(2) == 0 ? Lang.Ru : Lang.En;
            var text = OverviewText.Format(items, lang, r.Next(2) == 0, When);
            Assert.True(text.Length <= OverviewText.MaxLength, "длина " + text.Length);
            if (text.Length < OverviewText.MaxLength - 1)
            {
                var lines = text.Split('\n');
                Assert.Equal(Math.Max(items.Count, 1) + 1, lines.Length);
                for (var i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    Assert.Contains(it.Title, lines[i + 1]);
                    if (it.Percent is null && it.Kind is OverviewKind.Cpu or OverviewKind.Memory or OverviewKind.Gpu)
                        Assert.Contains(": -", lines[i + 1]);   // нет данных - прочерк, а не «0 %»
                }
            }
        }
    }

    [Fact]
    public void Built_from_the_same_overview_as_the_window()
    {
        var stats = new SystemStats(32L << 30, 10L << 30, new[] { new DiskStat("0", "C:", 3, 100L << 30, 200L << 30, 0, 0) },
            new[] { new NetStat("e", "Ethernet", 100, 200, 1L << 27) });
        var items = OverviewBuilder.Build(stats, Array.Empty<PcInfo.Core.Sensors.SensorReading>(), Lang.Ru);
        var text = OverviewText.Format(items, Lang.Ru, true, When);
        foreach (var i in items) Assert.Contains(i.Title, text);
        Assert.Contains("22 ГБ / 32 ГБ", text);
    }
}
