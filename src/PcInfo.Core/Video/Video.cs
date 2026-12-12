namespace PcInfo.Core.Video;

/// <summary>Кодек теста видео.</summary>
public enum VideoCodec { H264, Hevc }

/// <summary>Кто кодирует или декодирует: процессор (программный кодек Windows) или видеоблок видеокарты (NVENC, DXVA).</summary>
public enum VideoEngine { Cpu, Gpu }

/// <summary>Что умеет этот ПК: имена аппаратных кодировщиков и декодеров Windows (пусто - нет) и есть ли программный HEVC.</summary>
public sealed record VideoCaps(IReadOnlyList<string> HwEncodersH264, IReadOnlyList<string> HwEncodersHevc,
    IReadOnlyList<string> HwDecodersH264, IReadOnlyList<string> HwDecodersHevc, bool SwEncoderHevc)
{
    public bool HasHwEncoder(VideoCodec c) => (c == VideoCodec.H264 ? HwEncodersH264 : HwEncodersHevc).Count > 0;
    public bool HasHwDecoder(VideoCodec c) => (c == VideoCodec.H264 ? HwDecodersH264 : HwDecodersHevc).Count > 0;
}

/// <summary>Заказ кодирования: кодек, кто кодирует, размер кадра, частота, сколько кадров, куда писать файл.</summary>
public sealed record EncodeRequest(VideoCodec Codec, VideoEngine Engine, int Width, int Height, int Fps, int Frames, string OutPath);

/// <summary>Итог кодирования: кадров, секунд, кадров в секунду, размер файла.</summary>
public sealed record EncodeResult(int Frames, double Seconds, long Bytes)
{
    public double Fps => Seconds > 0 ? Frames / Seconds : 0;
}

/// <summary>Сведения о ролике: кодек, размер, частота кадров (для «успевает ли показывать вживую»).</summary>
public sealed record VideoInfo(string Codec, int Width, int Height, double Fps);

/// <summary>Итог декодирования: сколько потоков, кадров на каждый поток в секунду, загрузка видеоблока (если Windows её отдаёт).</summary>
public sealed record DecodeResult(int Streams, IReadOnlyList<double> FpsPerStream, double Seconds, double? EngineLoadPercent)
{
    public double MinFps => FpsPerStream.Count == 0 ? 0 : FpsPerStream.Min();
    public double TotalFps => FpsPerStream.Sum();
}

/// <summary>Нет кодека или ролик не открылся - понятное сообщение вместо падения.</summary>
public sealed class VideoUnavailableException(string message) : Exception(message);

/// <summary>
/// Тест видео (этап 10, Алексей 30.10): воспроизведение 4K аппаратным декодером Media Foundation в 1, 4 и 9 потоках
/// (успевает ли показывать вживую, сколько кадров пропало бы) и кодирование процессором и видеоблоком (NVENC у NVIDIA).
/// Нет аппаратного кодировщика или декодера - честная пометка, тест не падает.
/// </summary>
public interface IVideoBench
{
    VideoCaps Caps();
    EncodeResult Encode(EncodeRequest req, CancellationToken ct, IProgress<double>? progress = null);
    VideoInfo Probe(string path);
    DecodeResult Decode(string path, int streams, VideoEngine engine, double seconds, CancellationToken ct);
}

public static class VideoMath
{
    /// <summary>Потоки декодирования в тесте: 1, 4 и 9 окон (Алексей 30.10).</summary>
    public static readonly int[] StreamCounts = { 1, 4, 9 };

    /// <summary>
    /// Доля кадров, которые пропали бы при показе вживую: поток декодирует <paramref name="fps"/> кадров в секунду, а
    /// ролик идёт с частотой <paramref name="sourceFps"/>. Успевает - 0 %; вдвое медленнее - 50 %.
    /// </summary>
    public static double DroppedPercent(double fps, double sourceFps)
    {
        if (!(sourceFps > 0) || !double.IsFinite(fps)) return 0;
        if (fps <= 0) return 100;
        return Math.Clamp((1 - fps / sourceFps) * 100, 0, 100);
    }

    /// <summary>Метрики одного прогона декодирования для истории: video.dec.{cpu|gpu}.{n}.fps / .drop.</summary>
    public static Dictionary<string, double> DecodeMetrics(VideoEngine engine, DecodeResult r, double sourceFps)
    {
        var e = engine == VideoEngine.Gpu ? "gpu" : "cpu";
        var m = new Dictionary<string, double>
        {
            [$"video.dec.{e}.{r.Streams}.fps"] = r.MinFps,
            [$"video.dec.{e}.{r.Streams}.drop"] = DroppedPercent(r.MinFps, sourceFps),
        };
        if (r.EngineLoadPercent is { } l && double.IsFinite(l)) m[$"video.dec.{e}.{r.Streams}.load"] = Math.Clamp(l, 0, 100);
        return m;
    }

    /// <summary>Ключ метрики кодирования: video.enc.{h264|hevc}.{cpu|gpu}.</summary>
    public static string EncodeKey(VideoCodec c, VideoEngine e) =>
        $"video.enc.{(c == VideoCodec.H264 ? "h264" : "hevc")}.{(e == VideoEngine.Gpu ? "gpu" : "cpu")}";
}
