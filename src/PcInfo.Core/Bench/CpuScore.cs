using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace PcInfo.Core.Bench;

/// <summary>Один тест счёта: имя, единица работы за вызов и эталон (единиц в секунду) для балла 1000.</summary>
public sealed record ScoreTest(string Id, Func<int, long> RunOnce, double ReferencePerSecond);

/// <summary>Балл теста: на 1 ядре и на всех, разброс трёх повторов (%).</summary>
public sealed record ScoreResult(string Id, double SingleScore, double MultiScore, double SingleSpread, double MultiSpread);

/// <summary>
/// Счёт процессора как AnTuTu/AIDA64 (этап 7): целые, дробные, сжатие Deflate, AES, SHA-256, сортировка - на 1 ядре
/// и на всех. Балл - от ПОСТОЯННОГО эталона в коде (1000 = скорость эталона), а не от «этого ПК», поэтому прогоны
/// можно сравнивать между собой (решение 25.10). Каждый тест - 3 повтора, балл - медиана, разброс - (max-min)/медиана.
/// </summary>
public static class CpuScore
{
    /// <summary>
    /// Эталон - постоянный: скорость одного ядра Ryzen 7 5700X (сборка Release, 30.10.2026) = балл 1000 на 1 ядре,
    /// единиц в секунду. Менять нельзя - иначе старые прогоны в истории перестанут сравниваться.
    /// </summary>
    public static IReadOnlyList<ScoreTest> Tests { get; } = new[]
    {
        new ScoreTest("int", IntOnce, 4.6e8),
        new ScoreTest("float", FloatOnce, 1.15e10),
        new ScoreTest("deflate", DeflateOnce, 2.4e8),
        new ScoreTest("aes", AesOnce, 1.05e9),
        new ScoreTest("sha256", ShaOnce, 2.3e9),
        new ScoreTest("sort", SortOnce, 2.3e7),
    };

    /// <summary>Балл: работа / время относительно эталона × 1000. Быстрее (меньше времени на ту же работу) - больше балл.</summary>
    public static double Score(double units, double seconds, double referencePerSecond) =>
        units > 0 && seconds > 0 && referencePerSecond > 0 && double.IsFinite(units) && double.IsFinite(seconds)
            ? units / seconds / referencePerSecond * 1000
            : 0;

    /// <summary>Медиана и разброс ((max - min) / медиана, %) трёх повторов.</summary>
    public static (double Median, double SpreadPercent) MedianSpread(IReadOnlyList<double> v)
    {
        if (v.Count == 0) return (0, 0);
        var sorted = v.OrderBy(x => x).ToList();
        var med = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
        return (med, med > 0 ? (sorted[^1] - sorted[0]) / med * 100 : 0);
    }

    /// <summary>Сколько единиц работы за <paramref name="seconds"/> на <paramref name="threads"/> потоках.</summary>
    public static double Measure(ScoreTest t, int threads, double seconds, IClock clock, CancellationToken ct)
    {
        long total = 0;
        double elapsed = 0;
        var start = clock.Seconds;
        if (threads <= 1)
        {
            var i = 0;
            do
            {
                ct.ThrowIfCancellationRequested();
                total += t.RunOnce(++i);
                elapsed = clock.Seconds - start;
            } while (elapsed < seconds);
            return Score(total, elapsed, t.ReferencePerSecond);
        }
        var stop = 0;
        var workers = Enumerable.Range(0, threads).Select(w => new Thread(() =>
        {
            var i = w * 1_000_000;
            long mine = 0;
            while (Volatile.Read(ref stop) == 0 && !ct.IsCancellationRequested) mine += t.RunOnce(++i);
            Interlocked.Add(ref total, mine);
        }) { IsBackground = true }).ToList();
        foreach (var w in workers) w.Start();
        try
        {
            while ((elapsed = clock.Seconds - start) < seconds && !ct.IsCancellationRequested) Thread.Sleep(5);
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            foreach (var w in workers) w.Join();
        }
        ct.ThrowIfCancellationRequested();
        elapsed = clock.Seconds - start;
        return Score(Interlocked.Read(ref total), elapsed, t.ReferencePerSecond);
    }

    /// <summary>Все тесты: 3 повтора на 1 ядре и на всех.</summary>
    public static IReadOnlyList<ScoreResult> Run(IReadOnlyList<ScoreTest> tests, int threads, double secondsPerRun, IClock clock,
        IProgress<BenchProgress>? progress, CancellationToken ct, int repeats = 3)
    {
        var list = new List<ScoreResult>();
        for (var i = 0; i < tests.Count; i++)
        {
            var t = tests[i];
            progress?.Report(new BenchProgress("Score." + t.Id, (double)i / tests.Count));
            var single = Enumerable.Range(0, repeats).Select(_ => Measure(t, 1, secondsPerRun, clock, ct)).ToList();
            var multi = Enumerable.Range(0, repeats).Select(_ => Measure(t, threads, secondsPerRun, clock, ct)).ToList();
            var s = MedianSpread(single);
            var m = MedianSpread(multi);
            list.Add(new ScoreResult(t.Id, s.Median, m.Median, s.SpreadPercent, m.SpreadPercent));
        }
        progress?.Report(new BenchProgress("Score.Done", 1));
        return list;
    }

    /// <summary>Общий балл - среднее геометрическое баллов тестов (один слабый тест не обнуляет).</summary>
    public static double Total(IEnumerable<double> scores)
    {
        var v = scores.Where(x => x > 0 && double.IsFinite(x)).ToList();
        return v.Count == 0 ? 0 : Math.Exp(v.Average(Math.Log));
    }

    // ---------- Работа тестов ----------

    private static ulong _sink;

    private static long IntOnce(int seed)
    {
        Volatile.Write(ref _sink, StressSession.IntegerChunk((ulong)seed));
        return 200_000;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static long FloatOnce(int seed)
    {
        var v = new double[256];
        for (var i = 0; i < v.Length; i++) v[i] = 1 + (seed + i) * 1e-9;
        var w = Vector<double>.Count;
        var a = new Vector<double>(0.9999999);
        var b = new Vector<double>(1e-9);
        for (var round = 0; round < 400; round++)
            for (var i = 0; i + w <= v.Length; i += w)
            {
                var x = new Vector<double>(v, i);
                x = x * a + b;
                x = x * a + b;
                x.CopyTo(v, i);
            }
        GC.KeepAlive(v);
        return 400L * v.Length * 2; // умножений-сложений
    }

    private static readonly byte[] CompressInput = MakeText(256 * 1024);

    private static byte[] MakeText(int n)
    {
        var words = "процессор память диск видеокарта датчик порт тест отчёт the quick brown fox jumps over lazy dog 0123456789".Split(' ');
        var r = new Random(5);
        var ms = new MemoryStream(n + 64);
        var w = new StreamWriter(ms);
        while (ms.Length < n) { w.Write(words[r.Next(words.Length)]); w.Write(' '); w.Flush(); }
        return ms.ToArray()[..n];
    }

    private static long DeflateOnce(int seed)
    {
        using var outStream = new MemoryStream(CompressInput.Length);
        using (var z = new DeflateStream(outStream, CompressionLevel.Fastest, leaveOpen: true)) z.Write(CompressInput);
        return CompressInput.Length;
    }

    private static readonly byte[] AesKey = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();
    private static readonly byte[] AesData = new byte[1 << 20];

    private static long AesOnce(int seed)
    {
        using var aes = Aes.Create();
        aes.Key = AesKey;
        var iv = new byte[16];
        iv[0] = (byte)seed;
        var outBuf = new byte[AesData.Length + 16];
        aes.EncryptCbc(AesData, iv, outBuf, PaddingMode.None);
        return AesData.Length;
    }

    private static readonly byte[] ShaData = Enumerable.Range(0, 1 << 20).Select(i => (byte)(i * 31)).ToArray();

    private static long ShaOnce(int seed)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(ShaData, hash);
        return ShaData.Length;
    }

    private static long SortOnce(int seed)
    {
        var r = new Random(seed);
        var a = new int[64 * 1024];
        for (var i = 0; i < a.Length; i++) a[i] = r.Next();
        Array.Sort(a);
        return a.Length;
    }
}
