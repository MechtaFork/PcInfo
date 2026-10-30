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

    /// <summary>
    /// Пачка случайных запросов с глубиной очереди <paramref name="depth"/> (QD32 - 32 запроса сразу). По умолчанию -
    /// по одному; настоящий файл открывает depth своих дескрипторов и шлёт запросы параллельно.
    /// </summary>
    void RandomBatch(IReadOnlyList<long> offsets, int count, bool write, int depth)
    {
        foreach (var o in offsets)
            if (write) Write(o, count);
            else Read(o, count);
    }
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

public sealed record DiskResult(double SeqWrite, double SeqRead, double RndWrite, double RndRead, double RndWriteIops, double RndReadIops,
    double RndWriteQ32 = 0, double RndReadQ32 = 0, double RndWriteQ32Iops = 0, double RndReadQ32Iops = 0);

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
            // Этап 7: 4 КБ с глубиной очереди 32 (как CrystalDiskMark RND4K Q32).
            var (rw32, rw32Ops) = Batched(file, o, slots, rnd, clock, ct, progress, "Tests.RndWriteQ32", write: true);
            file.Flush();
            var (rr32, rr32Ops) = Batched(file, o, slots, rnd, clock, ct, progress, "Tests.RndReadQ32", write: false);
            return new DiskResult(seqWrite, seqRead, rw, rr, rwOps, rrOps, rw32, rr32, rw32Ops, rr32Ops);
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

    /// <summary>Глубина очереди теста QD32.</summary>
    public const int QueueDepth = 32;

    private static (double Rate, double Iops) Batched(IBenchFile file, DiskOptions o, long slots, Random rnd, IClock clock,
        CancellationToken ct, IProgress<BenchProgress>? progress, string stage, bool write)
    {
        var t0 = clock.Seconds;
        long ops = 0;
        double elapsed;
        var batch = new long[QueueDepth * 8];
        do
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < batch.Length; i++) batch[i] = rnd.NextInt64(slots) * o.RndBlock;
            file.RandomBatch(batch, o.RndBlock, write, QueueDepth);
            ops += batch.Length;
            elapsed = clock.Seconds - t0;
            progress?.Report(new BenchProgress(stage, Math.Min(1, elapsed / o.RndSeconds)));
        } while (elapsed < o.RndSeconds && ops < o.RndMaxOps);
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

/// <summary>Свободной памяти мало для выбранного размера (нужно размер + запас <see cref="MemoryPlan.Reserve"/>).</summary>
public sealed class NotEnoughMemoryException(long need, long free) : Exception($"need {need}, free {free}")
{
    public long Need { get; } = need;
    public long Free { get; } = free;
}

/// <summary>
/// Сколько памяти берёт тест: ВСЕГО не больше выбранного размера (ревью 30.10, Б4: «2 ГБ» брали 3,5 ГБ).
/// Буфер задержки - четверть, но не больше 64 МБ (L3 у настольных процессоров до 32-96 МБ), остальное - основной
/// буфер; копирование идёт внутри него (первая половина во вторую), отдельного массива нет.
/// </summary>
public readonly record struct MemoryPlan(long MainLongs, int LatencyInts)
{
    /// <summary>Сколько оставить системе свободным сверх теста.</summary>
    public const long Reserve = 1L << 30;

    /// <summary>Служебные выделения сверх буферов (замыкания, прогресс) - для закона «не больше заявленного».</summary>
    public const long Margin = 4L << 20;

    public long TotalBytes => MainLongs * sizeof(long) + (long)LatencyInts * sizeof(int);

    public static MemoryPlan For(long bytes)
    {
        bytes = Math.Max(bytes, 1L << 20);
        var latency = Math.Min(bytes / 4, 64L << 20);
        var ints = (int)Math.Max(16, latency / sizeof(int));
        var main = (bytes - (long)ints * sizeof(int)) / sizeof(long);
        main -= main % 2; // ровно пополам для копирования
        return new MemoryPlan(main, ints);
    }
}

/// <summary>
/// Буфер теста вне кучи .NET: сборщик мусора держал освобождённые сегменты у процесса (после трёх прогонов -
/// 1,16 ГБ, ревью 30.10, Б4), а такой буфер отдаётся системе сразу при Dispose. Счётчики живых и наибольших
/// байт - для закона «тест не берёт больше заявленного».
/// </summary>
public sealed unsafe class NativeBuffer<T> : IDisposable where T : unmanaged
{
    private void* _p;

    public NativeBuffer(long count)
    {
        if (count <= 0 || count > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(count));
        Length = (int)count;
        Bytes = count * sizeof(T);
        _p = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)Bytes);
        BenchMemory.Add(Bytes);
    }

    public int Length { get; }
    public long Bytes { get; }

    public Span<T> Span => _p is null ? throw new ObjectDisposedException(nameof(NativeBuffer<T>)) : new Span<T>(_p, Length);

    public void Dispose()
    {
        if (_p is null) return;
        System.Runtime.InteropServices.NativeMemory.Free(_p);
        _p = null;
        BenchMemory.Add(-Bytes);
    }
}

/// <summary>Счёт байт во всех буферах тестов: сейчас и наибольшее.</summary>
public static class BenchMemory
{
    private static long _live, _peak;

    /// <summary>Сейчас занято всеми буферами тестов, байт.</summary>
    public static long LiveBytes => Interlocked.Read(ref _live);

    /// <summary>Наибольшее занятое с последнего <see cref="ResetPeak"/>.</summary>
    public static long PeakBytes => Interlocked.Read(ref _peak);

    public static void ResetPeak() => Interlocked.Exchange(ref _peak, Interlocked.Read(ref _live));

    internal static void Add(long bytes)
    {
        var live = Interlocked.Add(ref _live, bytes);
        long peak;
        while (live > (peak = Interlocked.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, live, peak) != peak) { }
    }
}

/// <summary>
/// Тест памяти: скорость чтения, записи и копирования своего буфера, задержка
/// случайного доступа (переход по цепочке индексов) и проверка буфера двумя узорами.
/// Это НЕ полный тест памяти: проверяется только свой буфер, а не вся память.
/// </summary>
public static class MemoryBenchmark
{
    public static MemResult Run(int sizeMb, IProgress<BenchProgress>? progress, CancellationToken ct, IClock? clock = null,
        double secondsPerTest = 0.4, int latencySteps = 2_000_000, long? freeBytes = null)
    {
        if (sizeMb < 1) throw new ArgumentOutOfRangeException(nameof(sizeMb));
        var bytes = (long)sizeMb << 20;
        if (freeBytes is { } free && free < bytes + MemoryPlan.Reserve) throw new NotEnoughMemoryException(bytes + MemoryPlan.Reserve, free);
        clock ??= new StopwatchClock();
        var plan = MemoryPlan.For(bytes);
        var main = new NativeBuffer<long>(plan.MainLongs);
        var cycle = new NativeBuffer<int>(plan.LatencyInts);
        try
        {
            var buf = main;
            var half = buf.Length / 2;
            progress?.Report(new BenchProgress("Tests.Mem.Write", 0));
            var write = Measure(clock, secondsPerTest, ct, () => buf.Span.Fill(0x5A5A5A5A5A5A5A5A), buf.Bytes);
            progress?.Report(new BenchProgress("Tests.Mem.Read", 0.2));
            long sink = 0;
            var read = Measure(clock, secondsPerTest, ct, () => sink ^= Sum(buf.Span), buf.Bytes);
            progress?.Report(new BenchProgress("Tests.Mem.Copy", 0.4));
            // Скорость копирования - по скопированному объёму, как у AIDA64 (ревью 30.10, В7).
            var copy = Measure(clock, secondsPerTest, ct, () => buf.Span[..half].CopyTo(buf.Span[half..]), (long)half * 8);
            progress?.Report(new BenchProgress("Tests.Mem.Latency", 0.6));
            var latency = Latency(cycle.Span, clock, ct, latencySteps);
            progress?.Report(new BenchProgress("Tests.Mem.Check", 0.8));
            long errors = 0;
            foreach (var invert in new[] { false, true })
            {
                ct.ThrowIfCancellationRequested();
                Fill(buf.Span, 0x9E3779B97F4A7C15UL, invert);
                errors += Verify(buf.Span, 0x9E3779B97F4A7C15UL, invert);
            }
            progress?.Report(new BenchProgress("Tests.Mem.Check", 1));
            GC.KeepAlive(sink);
            return new MemResult(copy, read, write, latency, buf.Bytes, errors);
        }
        finally
        {
            main.Dispose(); // буферы вне кучи .NET - отдаются системе сразу
            cycle.Dispose();
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static long Sum(Span<long> span)
    {
        long s = 0;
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

    public static void Fill(long[] a, ulong seed, bool invert) => Fill(a.AsSpan(), seed, invert);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    public static void Fill(Span<long> a, ulong seed, bool invert)
    {
        for (var i = 0; i < a.Length; i++) a[i] = Pattern(seed, i, invert);
    }

    /// <summary>Число ячеек, где не тот узор.</summary>
    public static long Verify(long[] a, ulong seed, bool invert) => Verify(a.AsSpan(), seed, invert);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    public static long Verify(Span<long> a, ulong seed, bool invert)
    {
        long errors = 0;
        for (var i = 0; i < a.Length; i++)
            if (a[i] != Pattern(seed, i, invert)) errors++;
        return errors;
    }

    /// <summary>Задержка: шаги по случайному циклу из <paramref name="cells"/> ячеек, нс на шаг.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    public static double Latency(Span<int> next, IClock clock, CancellationToken ct, int steps = 2_000_000)
    {
        Cycle(next, new Random(7));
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
        var next = new int[n];
        Cycle(next, rnd);
        return next;
    }

    /// <summary>Алгоритм Саттоло прямо на массиве переходов: один массив, а не два (ревью 30.10, Б4).</summary>
    public static void Cycle(Span<int> next, Random rnd)
    {
        for (var i = 0; i < next.Length; i++) next[i] = i;
        for (var i = next.Length - 1; i > 0; i--)
        {
            var j = rnd.Next(i);
            (next[i], next[j]) = (next[j], next[i]);
        }
    }
}
