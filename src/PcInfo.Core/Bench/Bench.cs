using System.Diagnostics;

namespace PcInfo.Core.Bench;

public interface IClock
{
    double Seconds { get; }
}

public sealed class StopwatchClock : IClock
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    public double Seconds => _sw.Elapsed.TotalSeconds;
}

/// <summary>
/// Файл теста диска. Буфер держит сам файл: настоящему (без кэша Windows) нужен буфер,
/// выровненный по сектору, а ядру не надо знать, как его выделяют.
/// </summary>
public interface IBenchFile : IDisposable
{
    /// <summary>Заполнить внутренний буфер размером <paramref name="size"/> несжимаемыми данными.</summary>
    void PrepareBuffer(int size, int seed);
    void Write(long offset, int count);
    void Read(long offset, int count);
    void Flush();
}

public interface IBenchFileSystem
{
    IBenchFile Create(string path, long length);
    void Delete(string path);
    bool Exists(string path);
    /// <summary>Свободно байт на диске папки; не узнать - null.</summary>
    long? FreeSpace(string folder);
}

public sealed record DiskOptions(long FileBytes, int SeqBlock = 1 << 20, int RndBlock = 4096, double RndSeconds = 3, int RndMaxOps = 500_000);

public sealed record DiskResult(double SeqWrite, double SeqRead, double RndWrite, double RndRead, double RndWriteIops, double RndReadIops);

public sealed record BenchProgress(string StageKey, double Fraction);

public sealed class NotEnoughSpaceException(long need, long free) : Exception($"need {need}, free {free}")
{
    public long Need { get; } = need;
    public long Free { get; } = free;
}

/// <summary>
/// Тест диска: последовательная запись и чтение блоками по 1 МБ, случайные запись и
/// чтение по 4 КБ. Временный файл «PcInfo-disktest-*.tmp» создаётся в выбранной папке и
/// удаляется в finally - при отмене, исключении и обычном конце (закон DiskBenchLaws).
/// </summary>
public static class DiskBenchmark
{
    public const string FilePrefix = "PcInfo-disktest-";
    public const long SpaceMargin = 64L << 20;

    public static DiskResult Run(IBenchFileSystem fs, string folder, DiskOptions o, IProgress<BenchProgress>? progress,
        CancellationToken ct, IClock? clock = null, int seed = 1)
    {
        if (o.FileBytes < o.SeqBlock || o.SeqBlock <= 0 || o.RndBlock <= 0 || o.FileBytes % o.RndBlock != 0)
            throw new ArgumentException("размер файла и блоков");
        clock ??= new StopwatchClock();
        var free = fs.FreeSpace(folder);
        if (free is { } f && f < o.FileBytes + SpaceMargin) throw new NotEnoughSpaceException(o.FileBytes + SpaceMargin, f);

        var path = Path.Combine(folder, FilePrefix + Guid.NewGuid().ToString("N")[..12] + ".tmp");
        try
        {
            using var file = fs.Create(path, o.FileBytes);
            var rnd = new Random(seed);
            var blocks = o.FileBytes / o.SeqBlock;

            // Последовательная запись
            file.PrepareBuffer(o.SeqBlock, seed);
            var t0 = clock.Seconds;
            for (long i = 0; i < blocks; i++)
            {
                ct.ThrowIfCancellationRequested();
                file.Write(i * o.SeqBlock, o.SeqBlock);
                Report(progress, "Tests.SeqWrite", i + 1, blocks);
            }
            file.Flush();
            var seqWrite = Rate(blocks * o.SeqBlock, clock.Seconds - t0);

            // Последовательное чтение
            t0 = clock.Seconds;
            for (long i = 0; i < blocks; i++)
            {
                ct.ThrowIfCancellationRequested();
                file.Read(i * o.SeqBlock, o.SeqBlock);
                Report(progress, "Tests.SeqRead", i + 1, blocks);
            }
            var seqRead = Rate(blocks * o.SeqBlock, clock.Seconds - t0);

            // Случайные 4 КБ: по времени, но не больше RndMaxOps операций.
            var slots = o.FileBytes / o.RndBlock;
            file.PrepareBuffer(o.RndBlock, seed + 1);
            var (rw, rwOps) = Random(file, o, slots, rnd, clock, ct, progress, "Tests.RndWrite", write: true);
            file.Flush();
            var (rr, rrOps) = Random(file, o, slots, rnd, clock, ct, progress, "Tests.RndRead", write: false);
            return new DiskResult(seqWrite, seqRead, rw, rr, rwOps, rrOps);
        }
        finally
        {
            DeleteQuietly(fs, path);
        }
    }

    private static (double Rate, double Iops) Random(IBenchFile file, DiskOptions o, long slots, Random rnd, IClock clock,
        CancellationToken ct, IProgress<BenchProgress>? progress, string stage, bool write)
    {
        var t0 = clock.Seconds;
        long ops = 0;
        double elapsed;
        do
        {
            ct.ThrowIfCancellationRequested();
            var offset = rnd.NextInt64(slots) * o.RndBlock;
            if (write) file.Write(offset, o.RndBlock);
            else file.Read(offset, o.RndBlock);
            ops++;
            elapsed = clock.Seconds - t0;
            if ((ops & 63) == 0) progress?.Report(new BenchProgress(stage, Math.Min(1, elapsed / o.RndSeconds)));
        } while (elapsed < o.RndSeconds && ops < o.RndMaxOps);
        progress?.Report(new BenchProgress(stage, 1));
        return (Rate(ops * o.RndBlock, elapsed), ops / Math.Max(elapsed, 1e-9));
    }

    private static void Report(IProgress<BenchProgress>? p, string stage, long done, long total)
    {
        if (p is null || (done % 16 != 0 && done != total)) return;
        p.Report(new BenchProgress(stage, (double)done / total));
    }

    /// <summary>Скорость байт/с; нулевое или отрицательное время - как одна микросекунда.</summary>
    public static double Rate(long bytes, double seconds) => bytes / Math.Max(seconds, 1e-6);

    private static void DeleteQuietly(IBenchFileSystem fs, string path)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!fs.Exists(path)) return;
                fs.Delete(path);
                return;
            }
            catch (Exception) when (attempt < 4)
            {
                Thread.Sleep(50 * (attempt + 1));
            }
            catch (Exception)
            {
                return;
            }
        }
    }
}

public sealed record MemResult(double CopyBps, double ReadBps, double WriteBps, double LatencyNs, long CheckedBytes, long Errors);

/// <summary>
/// Тест памяти: скорость чтения, записи и копирования своего буфера, задержка
/// случайного доступа (переход по цепочке индексов) и проверка буфера двумя узорами.
/// Это НЕ полный тест памяти: проверяется только свой буфер, а не вся память.
/// </summary>
public static class MemoryBenchmark
{
    public static MemResult Run(int sizeMb, IProgress<BenchProgress>? progress, CancellationToken ct, IClock? clock = null, double secondsPerTest = 0.4)
    {
        if (sizeMb < 1) throw new ArgumentOutOfRangeException(nameof(sizeMb));
        clock ??= new StopwatchClock();
        var count = (long)sizeMb * 1024 * 1024 / sizeof(long);
        var a = GC.AllocateUninitializedArray<long>((int)count);
        var b = GC.AllocateUninitializedArray<long>((int)(count / 2));
        try
        {
            progress?.Report(new BenchProgress("Tests.Mem.Write", 0));
            var write = Measure(clock, secondsPerTest, ct, () => a.AsSpan().Fill(0x5A5A5A5A5A5A5A5A), a.LongLength * 8);
            progress?.Report(new BenchProgress("Tests.Mem.Read", 0.2));
            long sink = 0;
            var read = Measure(clock, secondsPerTest, ct, () => sink ^= Sum(a), a.LongLength * 8);
            progress?.Report(new BenchProgress("Tests.Mem.Copy", 0.4));
            var copy = Measure(clock, secondsPerTest, ct, () => a.AsSpan(0, b.Length).CopyTo(b), b.LongLength * 8 * 2);
            progress?.Report(new BenchProgress("Tests.Mem.Latency", 0.6));
            var latency = Latency(Math.Min(sizeMb, 256), clock, ct);
            progress?.Report(new BenchProgress("Tests.Mem.Check", 0.8));
            long errors = 0;
            foreach (var invert in new[] { false, true })
            {
                ct.ThrowIfCancellationRequested();
                Fill(a, 0x9E3779B97F4A7C15UL, invert);
                errors += Verify(a, 0x9E3779B97F4A7C15UL, invert);
            }
            progress?.Report(new BenchProgress("Tests.Mem.Check", 1));
            GC.KeepAlive(sink);
            return new MemResult(copy, read, write, latency, a.LongLength * 8 * 2, errors);
        }
        finally
        {
            a = null!;
            b = null!;
            GC.Collect(2, GCCollectionMode.Forced, blocking: false);
        }
    }

    private static long Sum(long[] a)
    {
        long s = 0;
        var span = a.AsSpan();
        for (var i = 0; i < span.Length; i++) s += span[i];
        return s;
    }

    private static double Measure(IClock clock, double seconds, CancellationToken ct, Action pass, long bytesPerPass)
    {
        pass(); // прогрев: первые касания страниц не меряем
        var t0 = clock.Seconds;
        long passes = 0;
        double elapsed;
        do
        {
            ct.ThrowIfCancellationRequested();
            pass();
            passes++;
            elapsed = clock.Seconds - t0;
        } while (elapsed < seconds && passes < 1000);
        return DiskBenchmark.Rate(passes * bytesPerPass, elapsed);
    }

    /// <summary>Значение узора в ячейке i: перемешанное число, а не повтор (ловит залипшие биты адреса).</summary>
    public static long Pattern(ulong seed, long i, bool invert)
    {
        var x = seed ^ (ulong)i * 0xBF58476D1CE4E5B9UL;
        x ^= x >> 31;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 29;
        return invert ? (long)~x : (long)x;
    }

    public static void Fill(long[] a, ulong seed, bool invert)
    {
        for (long i = 0; i < a.LongLength; i++) a[i] = Pattern(seed, i, invert);
    }

    /// <summary>Число ячеек, где не тот узор.</summary>
    public static long Verify(long[] a, ulong seed, bool invert)
    {
        long errors = 0;
        for (long i = 0; i < a.LongLength; i++)
            if (a[i] != Pattern(seed, i, invert)) errors++;
        return errors;
    }

    /// <summary>Задержка: шаги по случайному циклу через весь буфер, нс на шаг.</summary>
    public static double Latency(int sizeMb, IClock clock, CancellationToken ct, int steps = 2_000_000)
    {
        var n = Math.Max(16, sizeMb * 1024 * 1024 / sizeof(int));
        var next = Cycle(n, new Random(7));
        var p = 0;
        for (var i = 0; i < 100_000; i++) p = next[p]; // прогрев
        var t0 = clock.Seconds;
        for (var i = 0; i < steps; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            p = next[p];
        }
        var elapsed = clock.Seconds - t0;
        GC.KeepAlive(p);
        return Math.Max(elapsed, 1e-9) / steps * 1e9;
    }

    /// <summary>Случайный цикл, проходящий через все n ячеек ровно один раз (алгоритм Саттоло).</summary>
    public static int[] Cycle(int n, Random rnd)
    {
        var order = new int[n];
        for (var i = 0; i < n; i++) order[i] = i;
        for (var i = n - 1; i > 0; i--)
        {
            var j = rnd.Next(i);
            (order[i], order[j]) = (order[j], order[i]);
        }
        var next = new int[n];
        for (var i = 0; i < n; i++) next[order[i]] = order[(i + 1) % n];
        return next;
    }
}
