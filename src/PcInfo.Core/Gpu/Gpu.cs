namespace PcInfo.Core.Gpu;

/// <summary>Видеокарта для тестов: номер у DXGI, имя, видеопамять, программная ли (WARP, «Microsoft Basic Render»).</summary>
public sealed record GpuAdapterInfo(int Index, string Name, long VramBytes, bool IsSoftware);

/// <summary>Средний FPS, «1 % низких» (FPS по самым медленным 1 % кадров), кадров, секунд.</summary>
public sealed record FrameStats(double AvgFps, double Low1Fps, int Frames, double Seconds);

/// <summary>Сцена 3D-теста: FPS и балл.</summary>
public sealed record GpuSceneResult(string Scene, FrameStats Stats, double Score);

/// <summary>Вычисления (как AIDA64 GPGPU): FP32 и FP64 в ГФлопс (FP64 null - карта не умеет), память видеокарты ГБ/с.</summary>
public sealed record GpuComputeResult(double Fp32Gflops, double? Fp64Gflops, double MemoryGBps);

/// <summary>Нет видеокарты для DirectX 11 (или она не создалась) - понятное сообщение вместо падения.</summary>
public sealed class GpuUnavailableException(string message) : Exception(message);

/// <summary>
/// Тест видеокарты DirectX 11 (этап 8, Vortice). Рисует в текстуру без окна (на экран ничего не выводится);
/// в законах - программное устройство WARP (номер <see cref="Warp"/>).
/// </summary>
public interface IGpuBench
{
    public const int Warp = -1;

    IReadOnlyList<GpuAdapterInfo> Adapters();

    /// <summary>
    /// Рисовать сцену <paramref name="scene"/> (0..2) <paramref name="seconds"/> секунд; времена кадров в мс.
    /// <paramref name="load"/> - во сколько раз больше слоёв в кадре (стресс: тяжёлые кадры, видеокарта занята вся).
    /// </summary>
    IReadOnlyList<double> RenderScene(int adapter, int scene, double seconds, CancellationToken ct, Action<double>? onFrame = null, int load = 1);

    GpuComputeResult Compute(int adapter, double secondsPerTest, CancellationToken ct);

    /// <summary>Проверка вычислений: y = x; k раз y = y * a + b - на видеокарте (для закона «совпадает с процессором»).</summary>
    float[] ComputeCheck(int adapter, float[] x, float a, float b, int iterations);
}

public static class GpuMath
{
    public static readonly string[] Scenes = { "objects", "lighting", "effects" };

    /// <summary>
    /// Эталон FPS сцен (балл 1000) - RTX 5060 Ti на 1280×720 (замер 30.10.2026), постоянный: прогоны сравнимы между собой.
    /// </summary>
    public static readonly double[] ReferenceFps = { 7500, 5250, 3300 };

    /// <summary>FPS по временам кадров (мс). Пусто или мусор - нули.</summary>
    public static FrameStats Frames(IReadOnlyList<double>? frameMs)
    {
        var v = frameMs?.Where(x => double.IsFinite(x) && x > 0).ToList() ?? new List<double>();
        if (v.Count == 0) return new FrameStats(0, 0, 0, 0);
        var total = v.Sum();
        var slow = v.OrderByDescending(x => x).Take(Math.Max(1, (int)Math.Ceiling(v.Count * 0.01))).Average();
        return new FrameStats(v.Count / (total / 1000), 1000 / slow, v.Count, total / 1000);
    }

    public static double SceneScore(int scene, FrameStats s) =>
        scene >= 0 && scene < ReferenceFps.Length && s.AvgFps > 0 ? s.AvgFps / ReferenceFps[scene] * 1000 : 0;

    /// <summary>То же, что считает видеокарта в <see cref="IGpuBench.ComputeCheck"/>, - на процессоре.</summary>
    public static float[] CpuCheck(float[] x, float a, float b, int iterations)
    {
        var y = (float[])x.Clone();
        for (var i = 0; i < y.Length; i++)
        {
            var v = y[i];
            for (var k = 0; k < iterations; k++) v = MathF.FusedMultiplyAdd(v, a, b);
            y[i] = v;
        }
        return y;
    }
}
