using System.Numerics;
using System.Runtime.CompilerServices;

namespace PcInfo.Core.Bench;

/// <summary>Вид нагрузки стресса: целые, дробные (векторами AVX2, если процессор умеет), смешанный.</summary>
public enum StressKind { Integer, Float, Mixed }

/// <summary>
/// Стресс процессора (этап 6): N своих потоков крутят вычисления до «Стоп» или до конца срока. Защиты по
/// температуре нет - решение Алексея 25.10 («только кнопка Стоп»). Стоп останавливает все потоки за доли
/// секунды: каждый поток проверяет флаг после короткой порции работы (около миллисекунды), закон StressLaws.
/// Потоки - свои (не пул), фоновые: закрытие программы их не ждёт.
/// </summary>
public sealed class StressSession : IDisposable
{
    private readonly List<Thread> _threads = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private long _ops;
    private int _alive;

    public StressSession(StressKind kind, int threads, TimeSpan? duration = null, ThreadPriority priority = ThreadPriority.Normal)
    {
        if (threads < 1 || threads > 1024) throw new ArgumentOutOfRangeException(nameof(threads));
        Kind = kind;
        ThreadCount = threads;
        Duration = duration is { } d && d > TimeSpan.Zero ? d : null;
        Priority = priority;
    }

    public StressKind Kind { get; }
    public int ThreadCount { get; }
    public TimeSpan? Duration { get; }
    public ThreadPriority Priority { get; }

    /// <summary>Сделано порций работы всеми потоками (для «операций в секунду»).</summary>
    public long Ops => Interlocked.Read(ref _ops);

    /// <summary>Сколько потоков стресса сейчас живо.</summary>
    public int AliveThreads => Volatile.Read(ref _alive);

    public TimeSpan Elapsed => _clock.Elapsed;
    public bool IsRunning => AliveThreads > 0;
    public bool Finished => _clock.IsRunning == false && _threads.Count > 0;

    /// <summary>Векторные дробные вычисления идут ширинами AVX2 (256 бит), если процессор умеет.</summary>
    public static bool HasAvx2 => System.Runtime.Intrinsics.X86.Avx2.IsSupported;

    public void Start()
    {
        if (_threads.Count > 0) throw new InvalidOperationException("уже запущен");
        _clock.Start();
        var token = _cts.Token;
        var deadline = Duration;
        for (var i = 0; i < ThreadCount; i++)
        {
            var seed = i + 1;
            var t = new Thread(() => Worker(seed, token, deadline)) { IsBackground = true, Priority = Priority, Name = "PcInfo stress " + i };
            Interlocked.Increment(ref _alive);
            _threads.Add(t);
            t.Start();
        }
    }

    private void Worker(int seed, CancellationToken token, TimeSpan? deadline)
    {
        try
        {
            ulong x = (ulong)seed * 0x9E3779B97F4A7C15UL;
            var v = new double[64];
            for (var i = 0; i < v.Length; i++) v[i] = 1.0 + i * 1e-3 + seed * 1e-6;
            var step = 0;
            while (!token.IsCancellationRequested && (deadline is null || _clock.Elapsed < deadline))
            {
                switch (Kind)
                {
                    case StressKind.Integer: x = IntegerChunk(x); break;
                    case StressKind.Float: FloatChunk(v); break;
                    default:
                        if ((step++ & 1) == 0) x = IntegerChunk(x);
                        else FloatChunk(v);
                        break;
                }
                Interlocked.Increment(ref _ops);
            }
            GC.KeepAlive(x);
        }
        finally
        {
            Interlocked.Decrement(ref _alive);
        }
    }

    /// <summary>Порция целых: xorshift и умножения, ~0,5 мс.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ulong IntegerChunk(ulong x)
    {
        for (var i = 0; i < 200_000; i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            x = x * 0x2545F4914F6CDD1DUL + (ulong)i;
        }
        return x;
    }

    /// <summary>Порция дробных: умножения-сложения векторами (Vector&lt;double&gt; - 4 числа на AVX2), ~0,5 мс.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void FloatChunk(double[] v)
    {
        var w = Vector<double>.Count;
        var a = new Vector<double>(0.999999);
        var b = new Vector<double>(1e-7);
        for (var round = 0; round < 1500; round++)
            for (var i = 0; i + w <= v.Length; i += w)
            {
                var x = new Vector<double>(v, i);
                x = x * a + b;
                x = x * a + b;
                x = x * a + b;
                x = x * a + b;
                x.CopyTo(v, i);
            }
    }

    /// <summary>Остановить все потоки и дождаться их (не дольше <paramref name="timeout"/>). true - все остановились.</summary>
    public bool Stop(TimeSpan? timeout = null)
    {
        _cts.Cancel();
        var limit = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        foreach (var t in _threads)
        {
            var left = limit - DateTime.UtcNow;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            t.Join(left);
        }
        _clock.Stop();
        return AliveThreads == 0;
    }

    /// <summary>Подождать конца срока (или Стоп): true - потоки закончили.</summary>
    public bool Wait(TimeSpan timeout)
    {
        var limit = DateTime.UtcNow + timeout;
        foreach (var t in _threads)
        {
            var left = limit - DateTime.UtcNow;
            if (left < TimeSpan.Zero || !t.Join(left)) return false;
        }
        _clock.Stop();
        return true;
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
    }
}
