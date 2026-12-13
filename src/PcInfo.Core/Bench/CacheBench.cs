using System.Runtime.CompilerServices;

namespace PcInfo.Core.Bench;

/// <summary>Уровень памяти: кэш L1, L2, L3 или оперативная память, и размер его буфера.</summary>
public sealed record CacheLevel(string Id, long Bytes);

/// <summary>Чтение, запись, копирование (байт/с) и задержка (нс) одного уровня.</summary>
public sealed record CacheResult(string Id, long Bytes, double ReadBps, double WriteBps, double CopyBps, double LatencyNs);

/// <summary>
/// «Кэш и память» как AIDA64 Cache &amp; Memory (этап 7): чтение/запись/копирование и задержка на буферах размером с
/// L1, L2, L3 (половина кэша - чтобы точно поместиться) и с оперативную память (больше L3 в 8 раз, но не больше
/// свободной памяти минус запас). Размеры кэшей - из WMI (Win32_Processor), L1 - 32 КБ, если неизвестно.
/// Буферы вне кучи .NET и отдаются сразу (как у теста памяти).
/// </summary>
public static class CacheBench
{
    public static IReadOnlyList<CacheLevel> Plan(long? l1Bytes, long? l2Bytes, long? l3Bytes, long? freeBytes, long ramBytes = 512L << 20)
    {
        var levels = new List<CacheLevel>();
        long prev = 0;
        void Add(string id, long? size)
        {
            if (size is not { } s || s <= 0) return;
            var b = Math.Max(4096, s / 2 / 64 * 64);
            if (b <= prev) return;
            levels.Add(new CacheLevel(id, b));
            prev = b;
        }
        Add("L1", l1Bytes ?? 32 * 1024);
        Add("L2", l2Bytes);
        Add("L3", l3Bytes);
        var ram = Math.Max(ramBytes, (l3Bytes ?? 0) * 2); // заметно больше L3, чтобы мерить память, а не кэш
        if (freeBytes is { } free) ram = Math.Min(ram, free - MemoryPlan.Reserve);
        ram = ram / 64 * 64;
        if (ram > prev && ram >= 16L << 20) levels.Add(new CacheLevel("RAM", ram));
        return levels;
    }

    public static IReadOnlyList<CacheResult> Run(IReadOnlyList<CacheLevel> levels, double secondsPerTest, IClock clock,
        IProgress<BenchProgress>? progress, CancellationToken ct, int latencySteps = 2_000_000)
    {
        var list = new List<CacheResult>();
        for (var i = 0; i < levels.Count; i++)
        {
            var l = levels[i];
            progress?.Report(new BenchProgress("Cache." + l.Id, (double)i / levels.Count));
            using var buf = new NativeBuffer<long>(Math.Max(16, l.Bytes / 8));
            var bytes = buf.Bytes;
            var half = buf.Length / 2;
            long sink = 0;
            var write = Measure(clock, secondsPerTest, ct, () => buf.Span.Fill(0x1234), bytes);
            var read = Measure(clock, secondsPerTest, ct, () => sink ^= Sum(buf.Span), bytes);
            var copy = Measure(clock, secondsPerTest, ct, () => buf.Span[..half].CopyTo(buf.Span[half..]), (long)half * 8);
            double latency;
            using (var cycle = new NativeBuffer<int>(Math.Max(16, l.Bytes / 8))) // цикл задержки - половина размера уровня
                latency = MemoryBenchmark.Latency(cycle.Span, clock, ct, latencySteps);
            GC.KeepAlive(sink);
            list.Add(new CacheResult(l.Id, l.Bytes, read, write, copy, latency));
        }
        progress?.Report(new BenchProgress("Cache.Done", 1));
        return list;
    }

    /// <summary>Мерить проход по буферу, пока не наберётся время (маленький кэш - тысячи проходов).</summary>
    private static double Measure(IClock clock, double seconds, CancellationToken ct, Action pass, long bytesPerPass)
    {
        pass();
        var t0 = clock.Seconds;
        long passes = 0;
        double elapsed;
        do
        {
            ct.ThrowIfCancellationRequested();
            for (var k = 0; k < 16; k++) pass();
            passes += 16;
            elapsed = clock.Seconds - t0;
        } while (elapsed < seconds && passes < 10_000_000);
        return DiskBenchmark.Rate(passes * bytesPerPass, elapsed);
    }

    /// <summary>
    /// Сумма буфера - проход чтения. Векторами (AVX2: 4 числа за загрузку), четыре независимые суммы и без проверок границ:
    /// Алексей 30.10 заметил, что чтение L1/L2 (32/36 ГБ/с) меньше записи (124/93) - запись шла векторным Fill, а чтение
    /// скалярным циклом с проверкой индекса, то есть мерился цикл, а не кэш. У Zen 3 чтение L1 не медленнее записи.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static long Sum(Span<long> s)
    {
        var v = System.Runtime.InteropServices.MemoryMarshal.Cast<long, System.Numerics.Vector<long>>(s);
        System.Numerics.Vector<long> a = default, b = default, c = default, d = default;
        ref var r = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(v);
        int i = 0, n = v.Length;
        for (; i + 4 <= n; i += 4)
        {
            a += Unsafe.Add(ref r, i);
            b += Unsafe.Add(ref r, i + 1);
            c += Unsafe.Add(ref r, i + 2);
            d += Unsafe.Add(ref r, i + 3);
        }
        for (; i < n; i++) a += Unsafe.Add(ref r, i);
        var sum = System.Numerics.Vector.Sum(a + b + c + d);
        for (var k = n * System.Numerics.Vector<long>.Count; k < s.Length; k++) sum += s[k];
        return sum;
    }
}

/// <summary>Порча ячеек между записью и проверкой - только для законов («находит подложенную ошибку»).</summary>
public delegate void Corruptor(int pass, Span<long> chunk, long startIndex);

/// <summary>Итог проверки стабильности памяти: сколько проверено, проходов, ошибок.</summary>
public sealed record StabilityResult(long Bytes, int Passes, long Errors, double Seconds, bool Cancelled);

/// <summary>
/// Стабильность памяти (этап 7): часть свободной памяти заполняется узорами (случайный, инверсия, шахматка,
/// бегущая единица) и проверяется; число ошибок. Берётся не больше «свободно минус 1 ГБ» (закон), кусками по
/// 256 МБ. Это НЕ замена MemTest86: проверяется только память, которую дала Windows этой программе.
/// </summary>
public static class MemStability
{
    public const long Chunk = 256L << 20;

    /// <summary>Сколько брать: доля свободной, но не больше «свободно - запас» и не меньше 64 МБ (или ничего).</summary>
    public static long Plan(long? freeBytes, double fraction)
    {
        if (freeBytes is not { } free || !double.IsFinite(fraction) || fraction <= 0) return 0;
        var cap = free - MemoryPlan.Reserve;
        var want = (long)(free * Math.Min(fraction, 1));
        var b = Math.Min(want, cap) / 8 * 8;
        return b >= 64L << 20 ? b : 0;
    }

    /// <summary>Узор прохода <paramref name="pass"/> для ячейки i.</summary>
    public static long Pattern(int pass, long i) => (pass % 4) switch
    {
        0 => MemoryBenchmark.Pattern(0xA5A5_5A5A_DEAD_BEEFUL, i, false),
        1 => MemoryBenchmark.Pattern(0xA5A5_5A5A_DEAD_BEEFUL, i, true),
        2 => (i & 1) == 0 ? 0x5555_5555_5555_5555L : unchecked((long)0xAAAA_AAAA_AAAA_AAAAUL),
        _ => 1L << (int)((i + pass) & 63),
    };

    /// <param name="corrupt">Только для законов: испортить ячейки между записью и проверкой.</param>
    public static StabilityResult Run(long bytes, int passes, IProgress<BenchProgress>? progress, CancellationToken ct,
        Corruptor? corrupt = null)
    {
        if (bytes <= 0 || passes <= 0) return new StabilityResult(0, 0, 0, 0, false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var chunks = new List<NativeBuffer<long>>();
        long errors = 0;
        var done = 0;
        try
        {
            for (long left = bytes; left > 0; left -= Chunk)
                chunks.Add(new NativeBuffer<long>(Math.Min(left, Chunk) / 8));
            for (var pass = 0; pass < passes; pass++)
            {
                long index = 0;
                foreach (var c in chunks)
                {
                    ct.ThrowIfCancellationRequested();
                    Fill(c.Span, pass, index);
                    index += c.Length;
                }
                index = 0;
                for (var k = 0; k < chunks.Count; k++)
                {
                    ct.ThrowIfCancellationRequested();
                    corrupt?.Invoke(pass, chunks[k].Span, index);
                    errors += Verify(chunks[k].Span, pass, index);
                    index += chunks[k].Length;
                    progress?.Report(new BenchProgress("Stab.Check", (pass + (k + 1.0) / chunks.Count) / passes));
                }
                done++;
            }
            return new StabilityResult(bytes, done, errors, sw.Elapsed.TotalSeconds, false);
        }
        catch (OperationCanceledException)
        {
            return new StabilityResult(bytes, done, errors, sw.Elapsed.TotalSeconds, true);
        }
        finally
        {
            foreach (var c in chunks) c.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Fill(Span<long> s, int pass, long start)
    {
        for (var i = 0; i < s.Length; i++) s[i] = Pattern(pass, start + i);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static long Verify(Span<long> s, int pass, long start)
    {
        long e = 0;
        for (var i = 0; i < s.Length; i++) if (s[i] != Pattern(pass, start + i)) e++;
        return e;
    }
}

/// <summary>Задержки: сколько мс опаздывает сон 1 мс (джиттер таймера) и пропуски потока (простои дольше порога).</summary>
public sealed record LatencyResult(double SleepMeanMs, double SleepP99Ms, double SleepMaxMs, int Gaps, double GapMaxUs, double Seconds);

/// <summary>
/// «Задержка и таймеры» как LatencyMon в простом виде (этап 7): сон 1 мс N раз - насколько опаздывает; поток крутит
/// часы и считает простои дольше 100 мкс (его вытеснили - драйверы, прерывания). DPC по ETW нужны права
/// администратора - без них пометка, а не цифры.
/// </summary>
public static class TimerLatency
{
    /// <summary>Простой потока дольше этого (секунды) - пропуск.</summary>
    public const double GapThreshold = 100e-6;

    /// <summary>Среднее, 99-й перцентиль и наибольшее по выборке (мс).</summary>
    public static (double Mean, double P99, double Max) Stats(IReadOnlyList<double> samples)
    {
        var v = samples.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (v.Count == 0) return (0, 0, 0);
        var idx = Math.Clamp((int)Math.Ceiling(0.99 * v.Count) - 1, 0, v.Count - 1);
        return (v.Average(), v[idx], v[^1]);
    }

    /// <summary>Простои: соседние отметки времени (секунды) дальше <paramref name="thresholdSeconds"/>.</summary>
    public static (int Count, double MaxSeconds) Gaps(IReadOnlyList<double> stamps, double thresholdSeconds)
    {
        var count = 0;
        var max = 0.0;
        for (var i = 1; i < stamps.Count; i++)
        {
            var d = stamps[i] - stamps[i - 1];
            if (!double.IsFinite(d) || d <= thresholdSeconds) continue;
            count++;
            if (d > max) max = d;
        }
        return (count, max);
    }

    public static LatencyResult Run(int sleeps, double spinSeconds, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var over = new List<double>(sleeps);
        for (var i = 0; i < sleeps; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = sw.Elapsed.TotalMilliseconds;
            Thread.Sleep(1);
            over.Add(Math.Max(0, sw.Elapsed.TotalMilliseconds - t - 1));
        }
        var (mean, p99, max) = Stats(over);
        // Крутим часы: пропуск между соседними чтениями больше 100 мкс - поток не работал (его вытеснили).
        var end = sw.Elapsed.TotalSeconds + spinSeconds;
        var freq = (double)System.Diagnostics.Stopwatch.Frequency;
        var gaps = 0;
        var gapMax = 0.0;
        var last = System.Diagnostics.Stopwatch.GetTimestamp() / freq;
        for (long n = 0; ; n++)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp() / freq;
            var d = now - last;
            if (d > GapThreshold) { gaps++; gapMax = Math.Max(gapMax, d); }
            last = now;
            if ((n & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (sw.Elapsed.TotalSeconds >= end) break;
            }
        }
        return new LatencyResult(mean, p99, max, gaps, gapMax * 1e6, sw.Elapsed.TotalSeconds);
    }
}
