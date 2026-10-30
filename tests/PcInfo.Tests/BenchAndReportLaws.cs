using System.Text.RegularExpressions;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using PcInfo.Core.Hardware;
using PcInfo.Core.Report;
using PcInfo.Core.Sources;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

public class DiskBenchLaws
{
    private static DiskOptions Small => new(8L << 20, SeqBlock: 1 << 20, RndBlock: 4096, RndSeconds: 0.05, RndMaxOps: 2000);

    [Fact]
    public void Временный_файл_удаляется_всегда_при_конце_отмене_и_сбое()
    {
        var r = new Random(71);
        for (var run = 0; run < 300; run++)
        {
            var fs = new FakeBenchFileSystem();
            var mode = r.Next(3);
            using var cts = new CancellationTokenSource();
            if (mode == 1) fs.FailAtOp = r.Next(1, 3000);
            var cancelAt = mode == 2 ? r.Next(1, 40) : -1;
            var progress = new SyncProgress(p => { if (cancelAt > 0 && --cancelAt == 0) cts.Cancel(); });
            try
            {
                DiskBenchmark.Run(fs, @"C:\Temp", Small, progress, cts.Token, fs, seed: run);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            Assert.Single(fs.Created);
            Assert.Empty(fs.Existing);
            Assert.StartsWith(@"C:\Temp\" + DiskBenchmark.FilePrefix, fs.Created[0]);
            Assert.EndsWith(".tmp", fs.Created[0]);
        }
    }

    private sealed class SyncProgress(Action<BenchProgress> a) : IProgress<BenchProgress>
    {
        public void Report(BenchProgress value) => a(value);
    }

    [Fact]
    public void Скорость_на_поддельном_диске_в_разумных_пределах()
    {
        var r = new Random(72);
        for (var run = 0; run < 50; run++)
        {
            var fs = new FakeBenchFileSystem { BytesPerSecond = r.Next(50, 7000) * 1e6, OpLatency = r.Next(10, 200) * 1e-6 };
            var res = DiskBenchmark.Run(fs, "D:\\", Small, null, CancellationToken.None, fs);
            // Последовательно: блок 1 МБ, задержка мала - почти паспортная скорость.
            var seqExpected = (1 << 20) / ((1 << 20) / fs.BytesPerSecond + fs.OpLatency);
            Assert.InRange(res.SeqWrite, seqExpected * 0.98, seqExpected * 1.02);
            Assert.InRange(res.SeqRead, seqExpected * 0.98, seqExpected * 1.02);
            // Случайно: 4 КБ, IOPS ограничены задержкой.
            var iops = 1 / (4096 / fs.BytesPerSecond + fs.OpLatency);
            Assert.InRange(res.RndReadIops, iops * 0.95, iops * 1.05);
            Assert.InRange(res.RndWrite, res.RndWriteIops * 4096 * 0.99, res.RndWriteIops * 4096 * 1.01);
            Assert.True(res.SeqRead > res.RndRead);
            Assert.All(new[] { res.SeqWrite, res.SeqRead, res.RndWrite, res.RndRead }, v => Assert.True(double.IsFinite(v) && v > 0));
        }
    }

    [Fact]
    public void Мало_места_тест_не_начинается_и_файла_нет()
    {
        var fs = new FakeBenchFileSystem { Free = 10L << 20 };
        var e = Assert.Throws<NotEnoughSpaceException>(() => DiskBenchmark.Run(fs, "C:\\", Small, null, CancellationToken.None, fs));
        Assert.Equal(10L << 20, e.Free);
        Assert.Empty(fs.Created);
        Assert.Throws<ArgumentException>(() => DiskBenchmark.Run(fs, "C:\\", new DiskOptions(100), null, CancellationToken.None, fs));
    }

    [Fact]
    public void Нулевое_время_не_даёт_бесконечности() => Assert.Equal(1e6, DiskBenchmark.Rate(1, 0), 3);
}

public class MemoryBenchLaws
{
    [Fact]
    public void Проверка_буфера_находит_ровно_подложенные_ошибки()
    {
        var r = new Random(81);
        for (var run = 0; run < 100; run++)
        {
            var a = new long[r.Next(1, 5000)];
            var seed = (ulong)r.NextInt64();
            var invert = r.Next(2) == 0;
            MemoryBenchmark.Fill(a, seed, invert);
            Assert.Equal(0, MemoryBenchmark.Verify(a, seed, invert));
            var bad = new HashSet<int>();
            for (var k = r.Next(0, 10); k > 0; k--)
            {
                var i = r.Next(a.Length);
                a[i] ^= 1L << r.Next(64); // один перевёрнутый бит
                if (!bad.Add(i)) { a[i] = MemoryBenchmark.Pattern(seed, i, invert); bad.Remove(i); }
            }
            Assert.Equal(bad.Count, MemoryBenchmark.Verify(a, seed, invert));
        }
    }

    [Fact]
    public void Цепочка_задержки_проходит_все_ячейки_одним_кругом()
    {
        var r = new Random(82);
        for (var run = 0; run < 200; run++)
        {
            var n = r.Next(2, 3000);
            var next = MemoryBenchmark.Cycle(n, r);
            var seen = new bool[n];
            var p = 0;
            for (var i = 0; i < n; i++)
            {
                Assert.False(seen[p]);
                seen[p] = true;
                p = next[p];
            }
            Assert.Equal(0, p);
            Assert.All(seen, Assert.True);
        }
    }

    [Fact]
    public void Короткий_тест_даёт_конечные_числа_и_ноль_ошибок()
    {
        var res = MemoryBenchmark.Run(8, null, CancellationToken.None, secondsPerTest: 0.02);
        Assert.Equal(0, res.Errors);
        Assert.Equal(MemoryPlan.For(8L << 20).MainLongs * 8, res.CheckedBytes); // буфер, а не буфер × 2 прохода (ревью 30.10, Б4)
        Assert.All(new[] { res.CopyBps, res.ReadBps, res.WriteBps, res.LatencyNs }, v => Assert.True(double.IsFinite(v) && v > 0));
        Assert.InRange(res.ReadBps, 100e6, 2e12);
        Assert.InRange(res.LatencyNs, 0.05, 10_000);
    }

    [Fact]
    public void Отмена_прерывает_тест_памяти()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MemoryBenchmark.Run(8, null, cts.Token, secondsPerTest: 0.02));
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryBenchmark.Run(0, null, CancellationToken.None));
    }
}

/// <summary>Отчёт «мой ПК»: ни серийников, ни MAC, ни UUID, ни имени ПК и пользователя.</summary>
public class ReportPrivacyLaws
{
    private static IEnumerable<HardwareSnapshot> Snapshots()
    {
        yield return HardwareCollector.Collect(Synthetic.Sources());
        yield return HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
    }

    [Fact]
    public void Отчёт_на_снимках_не_содержит_ни_одного_запрещённого_поля()
    {
        var secrets = Synthetic.Secrets.Concat(Privacy.LocalSecrets()).ToList();
        foreach (var s in Snapshots())
            foreach (var lang in new[] { Lang.Ru, Lang.En })
            {
                var md = ReportBuilder.Markdown(s, lang, "1.0.0", new DateTime(2026, 10, 25), Privacy.LocalSecrets());
                Assert.Empty(Privacy.Find(md, secrets));
                Assert.Contains("# " + Strings.T("Report.Title", lang), md);
                Assert.Contains("1.0.0", md);
            }
    }

    [Fact]
    public void Подложенное_личное_в_данных_вычищается_и_находится()
    {
        // Даже если имя ПК окажется в модели (бывает: «DESKTOP-ABC» в имени платы у сборщиков).
        var f = Synthetic.Laptop();
        f.Wmi[Fixture.Key(@"root\cimv2", "Win32_BaseBoard")] = WmiResult.Ok(new[]
            { new WmiRow(("Manufacturer", Synthetic.PcName), ("Product", "Board " + Synthetic.Mac + " " + Synthetic.Uuid)) });
        var s = HardwareCollector.Collect(new FixtureSources(f).All());
        var md = ReportBuilder.Markdown(s, Lang.Ru, "1.0.0", DateTime.Today, new[] { Synthetic.PcName });
        Assert.Empty(Privacy.Find(md, Synthetic.Secrets));
        Assert.Contains("***", md);

        Assert.Contains("MAC", Privacy.Find("адрес 00-1A-2B-3C-4D-5E"));
        Assert.Contains("UUID", Privacy.Find(Synthetic.Uuid));
        Assert.Contains("Serial", Privacy.Find("Serial Number: 123"));
        Assert.Contains("Serial", Privacy.Find("Серийный номер: 123"));
        Assert.Contains("ProductKey", Privacy.Find("ABCDE-12345-FGHIJ-67890-KLMNO"));
        Assert.Contains("IPv4", Privacy.Find("gitea.local"));
        Assert.Contains("UserPath", Privacy.Find(@"C:\Users\alexey\Desktop"));
        Assert.Single(Privacy.Find("имя ALEXEY-SECRET-PC", new[] { Synthetic.PcName }));
        Assert.Empty(Privacy.Find(Strings.T("Report.Intro", Lang.Ru) + Strings.T("Report.Intro", Lang.En)));
    }

    [Fact]
    public void Имя_пользователя_из_обычного_слова_не_портит_подписи()
    {
        // На ПК Алексея пользователь - «User»: без защиты слово «user» вырезалось из подписи отчёта.
        var s = HardwareCollector.Collect(Synthetic.Sources());
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var md = ReportBuilder.Markdown(s, lang, "1.0.0", DateTime.Today, new[] { "User", "Windows", "Intel" });
            Assert.Contains(Strings.T("Report.Intro", lang), md);
            Assert.Contains("Windows 10 Pro", md);
        }
        Assert.False(Privacy.IsSecret("user"));
        Assert.False(Privacy.IsSecret("abc"));
        Assert.True(Privacy.IsSecret("ALEXEY-SECRET-PC"));
    }

    [Fact]
    public void Разметка_в_значениях_экранируется()
    {
        Assert.Equal(@"a\*b\_c\#d\|e", ReportBuilder.Escape("a*b_c#d|e"));
        Assert.Equal("x y", ReportBuilder.Escape("x\ny"));
    }

    [Fact]
    public void Снимки_fixtures_не_содержат_личного()
    {
        var host = Environment.MachineName;
        var userPath = new Regex(@"\\Users\\" + Regex.Escape(Environment.UserName) + @"\\", RegexOptions.IgnoreCase);
        foreach (var name in Fixtures.All())
        {
            var text = Fixtures.Text(name);
            Assert.DoesNotContain(host, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(userPath, text);
            Assert.DoesNotMatch(new Regex("\"(SerialNumber|UUID|ProcessorId|MACAddress|UniqueId|ObjectId|CSName|UserName)\"", RegexOptions.IgnoreCase), text);
            var f = Fixture.FromJson(text);
            foreach (var (_, v) in f.Registry)
                if (v is byte[] edid && Edid.Parse(edid) is not null)
                    Assert.Equal(new byte[4], edid[12..16]);
        }
    }

    [Fact]
    public void Вычистка_строки_WMI_убирает_серийники_и_имена()
    {
        var row = new WmiRow(("Name", Synthetic.PcName), ("SerialNumber", Synthetic.Serial), ("Model", "XPS"), ("UUID", Synthetic.Uuid),
            ("Description", "PC of " + Synthetic.PcName), ("Path", @"C:\Users\" + Synthetic.PcName + @"\x"));
        var clean = Fixture.Scrub("Win32_ComputerSystem", row, new[] { Synthetic.PcName });
        Assert.Equal(new[] { "Model", "Path" }, clean.Values.Keys.OrderBy(k => k).ToArray());
        Assert.DoesNotContain(Synthetic.PcName, clean.Str("Path"));
        // У процессора «Name» - модель, она остаётся.
        Assert.Equal("Ryzen", Fixture.Scrub("Win32_Processor", new WmiRow(("Name", "Ryzen")), Array.Empty<string>()).Str("Name"));
    }

    [Fact]
    public void Снимок_туда_и_обратно_через_JSON()
    {
        var f = Synthetic.Laptop();
        var back = Fixture.FromJson(f.ToJson());
        var a = HardwareCollector.Collect(new FixtureSources(f).All());
        var b = HardwareCollector.Collect(new FixtureSources(back).All());
        Assert.Equal(InfoSections.ToText(InfoSections.Build(a, Lang.Ru)), InfoSections.ToText(InfoSections.Build(b, Lang.Ru)));
        Assert.Throws<FormatException>(() => Fixture.FromJson("[1,2]"));
    }
}
