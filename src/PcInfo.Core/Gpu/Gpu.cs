namespace PcInfo.Core.Gpu;

/// <summary>Видеокарта для тестов: номер у DXGI, имя, видеопамять, программная ли (WARP, «Microsoft Basic Render»).</summary>
public sealed record GpuAdapterInfo(int Index, string Name, long VramBytes, bool IsSoftware);

/// <summary>Средний FPS, «1 % низких» (FPS по самым медленным 1 % кадров), кадров, секунд.</summary>
public sealed record FrameStats(double AvgFps, double Low1Fps, int Frames, double Seconds);

/// <summary>Сцена 3D-теста в одном разрешении: FPS, баллы (кадры × мегапиксели × вес сцены).</summary>
public sealed record GpuSceneResult(string Scene, string Resolution, FrameStats Stats, double Score);

/// <summary>Вычисления (как AIDA64 GPGPU): FP32 и FP64 в ГФлопс (FP64 null - карта не умеет), память видеокарты ГБ/с.</summary>
public sealed record GpuComputeResult(double Fp32Gflops, double? Fp64Gflops, double MemoryGBps);

/// <summary>Что рисовать: сцена (0..2 - <see cref="GpuMath.Scenes"/>), разрешение, срок, во сколько раз тяжелее (стресс).</summary>
public sealed record SceneRequest(int Scene, int Width, int Height, double Seconds, int Load = 1);

/// <summary>
/// Окно, в котором видно сцену (этап 10, Алексей 30.10: «тест видеокарты молча - плохо»): HWND для показа, открыто ли
/// ещё (закрыли - тест идёт дальше без показа) и текст поверх (FPS и время кадра).
/// </summary>
public interface ISceneView
{
    nint Hwnd { get; }
    bool IsOpen { get; }
    string Overlay(double fps, double frameMs);
}

/// <summary>Окно сцены со стороны программы: подпись сцены и закрытие после теста.</summary>
public interface ISceneHost : ISceneView
{
    void SetTitle(string title);
    void Close();
}

/// <summary>Нет видеокарты для DirectX 11 (или она не создалась) - понятное сообщение вместо падения.</summary>
public sealed class GpuUnavailableException(string message) : Exception(message);

/// <summary>
/// Тест видеокарты DirectX 11 (этапы 8, 10, Vortice). Рисует в текстуру; показ в окне - по выбору;
/// в законах - программное устройство WARP (номер <see cref="Warp"/>).
/// </summary>
public interface IGpuBench
{
    public const int Warp = -1;

    IReadOnlyList<GpuAdapterInfo> Adapters();

    /// <summary>
    /// Рисовать сцену <paramref name="req"/> в текстуру нужного разрешения; времена кадров в мс. С <paramref name="view"/>
    /// кадр копируется в окно не чаще 60 раз в секунду (работа видеокарты та же, баллы с показом и без - в пределах 5 %).
    /// </summary>
    IReadOnlyList<double> RenderScene(int adapter, SceneRequest req, CancellationToken ct, Action<double>? onFrame = null, ISceneView? view = null);

    /// <summary>Трассировка лучей той же сцены, что <see cref="RayTracer.RenderCpu"/>, - вычислительным шейдером.</summary>
    RayResult RayTrace(int adapter, RayRequest req, CancellationToken ct, Action<RayImage>? onImage = null);

    GpuComputeResult Compute(int adapter, double secondsPerTest, CancellationToken ct);

    /// <summary>Проверка вычислений: y = x; k раз y = y * a + b - на видеокарте (для закона «совпадает с процессором»).</summary>
    float[] ComputeCheck(int adapter, float[] x, float a, float b, int iterations);
}

public static class GpuMath
{
    /// <summary>Сцены реального времени (этап 10): ночной город с машинами, поле кубиков Рубика, частицы и свет.</summary>
    public static readonly string[] Scenes = { "city", "cubes", "particles" };

    /// <summary>FPS по временам кадров (мс). Пусто или мусор - нули.</summary>
    public static FrameStats Frames(IReadOnlyList<double>? frameMs)
    {
        var v = frameMs?.Where(x => double.IsFinite(x) && x > 0).ToList() ?? new List<double>();
        if (v.Count == 0) return new FrameStats(0, 0, 0, 0);
        var total = v.Sum();
        var slow = v.OrderByDescending(x => x).Take(Math.Max(1, (int)Math.Ceiling(v.Count * 0.01))).Average();
        return new FrameStats(v.Count / (total / 1000), 1000 / slow, v.Count, total / 1000);
    }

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
