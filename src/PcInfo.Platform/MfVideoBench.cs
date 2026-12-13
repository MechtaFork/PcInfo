using System.Diagnostics;
using System.Runtime.InteropServices;
using PcInfo.Core.Video;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
using VideoInfo = PcInfo.Core.Video.VideoInfo;

namespace PcInfo.Platform;

/// <summary>
/// Тест видео на Media Foundation (Windows, ничего не ставит): кодирование SinkWriter (процессор - программный кодек
/// Windows, видеоблок - аппаратный MFT, у NVIDIA это NVENC) и декодирование SourceReader (видеоблок - DXVA через
/// D3D11, процессор - без устройства). Кадры для кодирования - свой движущийся узор NV12, без чужих файлов.
/// </summary>
public sealed class MfVideoBench : IVideoBench
{
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid Hevc = new("43564548-0000-0010-8000-00AA00389B71");
    private static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private const long Tick = 10_000_000; // 100 нс в секунде

    private static int _started;

    private static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        try { MediaFactory.MFStartup(false).CheckError(); }
        catch (Exception e) { _started = 0; throw new VideoUnavailableException("MFStartup: " + e.Message); }
    }

    private static Guid Codec(VideoCodec c) => c == VideoCodec.H264 ? H264 : Hevc;

    private static IReadOnlyList<string> Enum(Guid category, bool output, Guid subtype)
    {
        var list = new List<string>();
        try
        {
            Start();
            var info = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = subtype };
            var flags = (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter);
            MediaFactory.MFTEnumEx(category, flags, output ? null : info, output ? info : null, out var ptr, out var count);
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var p = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                    using var a = new IMFActivate(p);
                    try { list.Add(a.GetAllocatedString(TransformAttributeKeys.MftFriendlyNameAttribute).Trim()); }
                    catch { list.Add("?"); }
                }
            }
            finally { if (ptr != 0) Marshal.FreeCoTaskMem(ptr); }
        }
        catch (Exception) { /* нет MF - пустой список */ }
        return list;
    }

    public VideoCaps Caps()
    {
        var swHevc = false;
        try
        {
            Start();
            var info = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = Hevc };
            MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), null, info, out var ptr, out var count);
            for (var i = 0; i < count; i++) Marshal.Release(Marshal.ReadIntPtr(ptr, i * IntPtr.Size));
            if (ptr != 0) Marshal.FreeCoTaskMem(ptr);
            swHevc = count > 0;
        }
        catch (Exception) { swHevc = false; }
        var (decH264, decHevc) = Dxva();
        return new VideoCaps(Enum(TransformCategoryGuids.VideoEncoder, true, H264), Enum(TransformCategoryGuids.VideoEncoder, true, Hevc),
            decH264, decHevc, swHevc);
    }

    private static readonly Guid DxvaH264 = new("1b81be68-a0c7-11d3-b984-00c04f2e73c5"), DxvaHevc = new("5b11d51b-2f4c-4452-bcc3-09f2a1160cc0");

    /// <summary>
    /// Аппаратные декодеры: видеокарты, у которых DirectX Video Acceleration знает профиль H.264 / HEVC Main (NVIDIA
    /// декодирует через декодер Windows с DXVA, отдельного MFT декодера у неё нет).
    /// </summary>
    private static (IReadOnlyList<string> H264, IReadOnlyList<string> Hevc) Dxva()
    {
        var h264 = new List<string>();
        var hevc = new List<string>();
        try
        {
            using var factory = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
                using (adapter)
                {
                    var d = adapter.Description1;
                    if ((d.Flags & Vortice.DXGI.AdapterFlags.Software) != 0) continue;
                    if (D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.VideoSupport, new[] { FeatureLevel.Level_11_0 },
                            out ID3D11Device? dev, out ID3D11DeviceContext? ctx).Failure || dev is null) continue;
                    ctx?.Dispose();
                    using (dev)
                    using (var video = dev.QueryInterfaceOrNull<ID3D11VideoDevice>())
                    {
                        if (video is null) continue;
                        var profiles = Enumerable.Range(0, (int)video.VideoDecoderProfileCount).Select(k => video.GetVideoDecoderProfile((uint)k)).ToHashSet();
                        var name = d.Description.Trim() + " (DXVA)";
                        if (profiles.Contains(DxvaH264)) h264.Add(name);
                        if (profiles.Contains(DxvaHevc)) hevc.Add(name);
                    }
                }
        }
        catch (Exception) { /* без DXGI - пусто */ }
        return (h264, hevc);
    }

    private static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    /// <summary>Кадр NV12 узора: плавный градиент с бегущими полосами - кодеку есть что сжимать, но не пусто.</summary>
    private static byte[] Frame(int w, int h, int index)
    {
        var buf = new byte[w * h * 3 / 2];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++) buf[row + x] = (byte)((x + index * 6) * 255 / w + ((y + index * 3) / 32 % 2) * 40);
        }
        var uv = w * h;
        for (var y = 0; y < h / 2; y++)
            for (var x = 0; x < w / 2; x++)
            {
                buf[uv + y * w + x * 2] = (byte)(128 + 60 * Math.Sin((x + index) * 0.02));
                buf[uv + y * w + x * 2 + 1] = (byte)(128 + 60 * Math.Cos((y - index) * 0.03));
            }
        return buf;
    }

    public EncodeResult Encode(EncodeRequest req, CancellationToken ct, IProgress<double>? progress = null)
    {
        Start();
        int w = req.Width & ~1, h = req.Height & ~1, fps = Math.Max(1, req.Fps), frames = Math.Max(1, req.Frames);
        using var attrs = MediaFactory.MFCreateAttributes(2);
        attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, req.Engine == VideoEngine.Gpu ? 1u : 0u);
        attrs.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        IMFSinkWriter writer;
        try { writer = MediaFactory.MFCreateSinkWriterFromURL(req.OutPath, null!, attrs); }
        catch (Exception e) { throw new VideoUnavailableException("SinkWriter: " + e.Message); }
        // заготовка кадров: 8 разных, по кругу (рисовать 4K на лету - мерить процессор, а не кодек)
        var pool = Enumerable.Range(0, 8).Select(i => Frame(w, h, i * 7)).ToArray();
        var sw = Stopwatch.StartNew();
        try
        {
            using var outType = MediaFactory.MFCreateMediaType();
            outType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            outType.Set(MediaTypeAttributeKeys.Subtype, Codec(req.Codec));
            outType.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)Math.Min(uint.MaxValue, (long)w * h * fps / 8));
            outType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
            outType.Set(MediaTypeAttributeKeys.FrameSize, Pack(w, h));
            outType.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
            outType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
            int stream;
            try { stream = writer.AddStream(outType); }
            catch (Exception e) { throw new VideoUnavailableException("encoder: " + e.Message); }
            using var inType = MediaFactory.MFCreateMediaType();
            inType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            inType.Set(MediaTypeAttributeKeys.Subtype, Nv12);
            inType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
            inType.Set(MediaTypeAttributeKeys.FrameSize, Pack(w, h));
            inType.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
            inType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
            try { writer.SetInputMediaType(stream, inType, null!); }
            catch (Exception e) { throw new VideoUnavailableException("encoder input: " + e.Message); }
            writer.BeginWriting();
            sw.Restart();
            for (var i = 0; i < frames; i++)
            {
                ct.ThrowIfCancellationRequested();
                var data = pool[i % pool.Length];
                using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
                buffer.Lock(out var p, out _, out _);
                Marshal.Copy(data, 0, p, data.Length);
                buffer.Unlock();
                buffer.CurrentLength = data.Length;
                using var sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(buffer);
                sample.SampleTime = i * Tick / fps;
                sample.SampleDuration = Tick / fps;
                writer.WriteSample(stream, sample);
                if (i % 10 == 0) progress?.Report((double)i / frames);
            }
            writer.Finalize();
            var seconds = sw.Elapsed.TotalSeconds;
            progress?.Report(1);
            return new EncodeResult(frames, seconds, new FileInfo(req.OutPath).Length);
        }
        finally { writer.Dispose(); }
    }

    public VideoInfo Probe(string path)
    {
        Start();
        IMFSourceReader reader;
        try { reader = MediaFactory.MFCreateSourceReaderFromURL(path, null!); }
        catch (Exception e) { throw new VideoUnavailableException("open: " + e.Message); }
        using (reader)
        {
            using var t = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
            var sub = t.GetGUID(MediaTypeAttributeKeys.Subtype);
            var size = t.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            var rate = t.GetUInt64(MediaTypeAttributeKeys.FrameRate);
            double num = rate >> 32, den = Math.Max(1, (uint)rate);
            var codec = sub == H264 ? "H.264" : sub == Hevc ? "H.265" : sub.ToString()[..8];
            return new VideoInfo(codec, (int)(size >> 32), (int)(uint)size, num / den);
        }
    }

    public DecodeResult Decode(string path, int streams, VideoEngine engine, double seconds, CancellationToken ct)
    {
        Start();
        streams = Math.Clamp(streams, 1, 16);
        ID3D11Device? device = null;
        IMFDXGIDeviceManager? manager = null;
        try
        {
            if (engine == VideoEngine.Gpu)
            {
                var r = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.VideoSupport | DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device? dev, out ID3D11DeviceContext? ctx);
                device = dev;
                ctx?.Dispose();
                if (r.Failure || device is null) throw new VideoUnavailableException("D3D11 video device");
                using (var mt = device.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
                manager = MediaFactory.MFCreateDXGIDeviceManager();
                manager.ResetDevice(device).CheckError();
            }
            var counts = new double[streams];
            using var load = engine == VideoEngine.Gpu ? new GpuEngineLoad("VideoDecode") : null;
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            var sw = Stopwatch.StartNew();
            var threads = Enumerable.Range(0, streams).Select(i => new Thread(() =>
            {
                try { counts[i] = DecodeOne(path, manager, seconds, ct); }
                catch (Exception e) { errors.Enqueue(e); }
            }) { IsBackground = true }).ToList();
            foreach (var t in threads) t.Start();
            double? engineLoad = null;
            var loads = new List<double>();
            while (threads.Any(t => t.IsAlive))
            {
                Thread.Sleep(250);
                if (load?.Read() is { } l) loads.Add(l);
            }
            ct.ThrowIfCancellationRequested();
            if (errors.TryDequeue(out var err)) throw err is VideoUnavailableException ? err : new VideoUnavailableException(err.Message);
            if (loads.Count > 0) engineLoad = loads.Skip(loads.Count > 2 ? 1 : 0).Average();
            var elapsed = Math.Max(sw.Elapsed.TotalSeconds, 1e-3);
            return new DecodeResult(streams, counts.Select(c => c / elapsed).ToList(), elapsed, engineLoad);
        }
        finally
        {
            manager?.Dispose();
            device?.Dispose();
        }
    }

    /// <summary>Один поток: читать кадры как можно быстрее <paramref name="seconds"/> секунд, ролик по кругу. Кадров всего.</summary>
    private static double DecodeOne(string path, IMFDXGIDeviceManager? manager, double seconds, CancellationToken ct)
    {
        using var attrs = MediaFactory.MFCreateAttributes(3);
        if (manager is not null)
        {
            attrs.Set(SourceReaderAttributeKeys.D3DManager, manager);
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        }
        IMFSourceReader reader;
        try { reader = MediaFactory.MFCreateSourceReaderFromURL(path, attrs); }
        catch (Exception e) { throw new VideoUnavailableException("open: " + e.Message); }
        using (reader)
        {
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            using (var t = MediaFactory.MFCreateMediaType())
            {
                t.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                t.Set(MediaTypeAttributeKeys.Subtype, Nv12);
                try { reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, t); }
                catch (Exception e) { throw new VideoUnavailableException("decoder: " + e.Message); }
            }
            var frames = 0.0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                ct.ThrowIfCancellationRequested();
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if ((flags & SourceReaderFlag.EndOfStream) != 0) { reader.SetCurrentPosition(0); continue; }
                if ((flags & SourceReaderFlag.Error) != 0) throw new VideoUnavailableException("decode error");
                if (sample is not null) frames++;
            }
            return frames;
        }
    }
}

/// <summary>Загрузка движка видеокарты (Video Decode / Video Encode) из счётчиков Windows «GPU Engine» - как в Диспетчере задач.</summary>
public sealed class GpuEngineLoad : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200, PdhMoreData = 0x800007D2;
    private readonly IntPtr _query, _counter;
    private readonly bool _ok;

    public GpuEngineLoad(string engine)
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
            _ok = PdhAddEnglishCounterW(_query, $@"\GPU Engine(*engtype_{engine})\Utilization Percentage", IntPtr.Zero, out _counter) == 0;
            if (_ok) PdhCollectQueryData(_query);
        }
        catch (Exception) { _ok = false; }
    }

    /// <summary>Наибольшая загрузка движка этого типа среди адаптеров (%), null - счётчиков нет.</summary>
    public double? Read()
    {
        if (!_ok) return null;
        try
        {
            if (PdhCollectQueryData(_query) != 0) return null;
            uint size = 0, count = 0;
            if (PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, ref count, IntPtr.Zero) != PdhMoreData || size == 0) return null;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, ref count, buf) != 0) return null;
                // сумма по процессам одного движка (luid_..._phys_N_eng_M); берём наибольший движок
                var byEngine = new Dictionary<string, double>();
                var itemSize = IntPtr.Size + 16; // PDH_FMT_COUNTERVALUE_ITEM_W: имя + (статус, пад, значение)
                for (var i = 0; i < count; i++)
                {
                    var item = buf + i * itemSize;
                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                    var value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + IntPtr.Size + 8));
                    var at = name.IndexOf("_phys_", StringComparison.Ordinal);
                    var key = at >= 0 ? name[at..] : name;
                    byEngine[key] = byEngine.GetValueOrDefault(key) + value;
                }
                return byEngine.Count == 0 ? 0 : Math.Min(100, byEngine.Values.Max());
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception) { return null; }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) try { PdhCloseQuery(_query); } catch { /* выход */ }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
