using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Video;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Видео (этап 10, Алексей 30.10): воспроизведение 4K аппаратным декодером (Media Foundation, DXVA) в 1, 4 и 9 потоках -
/// успевает ли показывать вживую и сколько кадров пропало бы, загрузка видеоблока; кодирование 4K процессором и
/// видеоблоком (NVENC у NVIDIA), H.264 и H.265. Ролик - свой (его создаёт тест кодирования) или выбранный файл.
/// Нет аппаратного кодировщика или декодера - честная пометка, строки нет.
/// </summary>
public sealed partial class VideoViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly BenchHistory _history;
    private CancellationTokenSource? _cts;
    private VideoCaps? _caps;

    public VideoViewModel(AppServices services, BenchHistory history)
    {
        _services = services;
        _history = history;
        Folder = Path.Combine(Path.GetTempPath(), "PcInfo-video-" + Environment.ProcessId);
    }

    public const string GateName = "video";

    private TestGate? _testGate;

    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanStart))] private bool _isRunning;
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    [ObservableProperty] private string _runningPart = "";
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _capsText = "";

    /// <summary>Выбранный ролик (null - свой, создаётся тестом кодирования).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SourceText))] private string? _sourcePath;

    /// <summary>Свой ролик последнего кодирования (H.264 4K).</summary>
    public string? OwnClip { get; private set; }

    /// <summary>Папка своих роликов (временная, удаляется при выходе).</summary>
    public string Folder { get; }

    public int Width { get; set; } = 3840;
    public int Height { get; set; } = 2160;
    public int GpuFrames { get; set; } = 240;
    public int CpuFrames { get; set; } = 120;
    public double DecodeSeconds { get; set; } = 5;

    public string SourceText => SourcePath is { } p
        ? Strings.F("Video.SourceFile", Loc.Instance.Lang, Path.GetFileName(p))
        : Strings.T("Video.SourceOwn", Loc.Instance.Lang);

    private IVideoBench? Bench => _services.Video;

    /// <summary>Что есть у ПК: кодировщики и декодеры видеоблока (или честное «нет»).</summary>
    public VideoCaps? LoadCaps()
    {
        if (Bench is not { } b) { CapsText = Strings.T("Video.None", Loc.Instance.Lang); return null; }
        try { _caps = b.Caps(); }
        catch (Exception) { _caps = null; }
        CapsText = CapsLine(_caps, Loc.Instance.Lang);
        return _caps;
    }

    public static string CapsLine(VideoCaps? c, Lang lang)
    {
        if (c is null) return Strings.T("Video.None", lang);
        string L(IReadOnlyList<string> v) => v.Count == 0 ? Strings.T("Video.NoHw", lang) : string.Join(", ", v.Distinct());
        return Strings.F("Video.Caps", lang, L(c.HwEncodersH264), L(c.HwEncodersHevc), L(c.HwDecodersH264), L(c.HwDecodersHevc));
    }

    private async Task<bool> Guard(string part, Func<IVideoBench, CancellationToken, Task> work)
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return false;
        var lang = Loc.Instance.Lang;
        if (Bench is not { } b) { Status = Strings.T("Video.None", lang); return false; }
        _cts = new CancellationTokenSource();
        IsRunning = true;
        RunningPart = part;
        Status = "";
        try
        {
            _caps ??= await Task.Run(b.Caps);
            CapsText = CapsLine(_caps, lang);
            await work(b, _cts.Token);
            return true;
        }
        catch (OperationCanceledException) { Status = Strings.T("Tests.Cancelled", lang); }
        catch (Exception e) { Status = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            RunningPart = "";
            StageText = "";
            Progress = 0;
        }
        return false;
    }

    [RelayCommand]
    public Task<bool> RunEncodeAsync() => Guard("enc", async (b, ct) =>
    {
        var lang = Loc.Instance.Lang;
        Directory.CreateDirectory(Folder);
        var metrics = new Dictionary<string, double>();
        var notes = new List<string>();
        var plan = new[] { (VideoCodec.H264, VideoEngine.Cpu), (VideoCodec.H264, VideoEngine.Gpu), (VideoCodec.Hevc, VideoEngine.Cpu), (VideoCodec.Hevc, VideoEngine.Gpu) };
        for (var i = 0; i < plan.Length; i++)
        {
            var (codec, engine) = plan[i];
            var name = Strings.T(codec == VideoCodec.H264 ? "Video.H264" : "Video.Hevc", lang) + " · " + Strings.T(engine == VideoEngine.Gpu ? "Video.Gpu" : "Video.Cpu", lang);
            if (engine == VideoEngine.Gpu && !_caps!.HasHwEncoder(codec)) { notes.Add(Strings.F("Video.SkipNoHw", lang, name)); continue; }
            if (engine == VideoEngine.Cpu && codec == VideoCodec.Hevc && !_caps!.SwEncoderHevc) { notes.Add(Strings.F("Video.SkipNoSw", lang, name)); continue; }
            StageText = Strings.F("Video.StageEnc", lang, name);
            Progress = (double)i / plan.Length;
            var path = Path.Combine(Folder, $"clip-{codec}-{engine}.mp4".ToLowerInvariant());
            var frames = engine == VideoEngine.Gpu ? GpuFrames : CpuFrames;
            try
            {
                var r = await Task.Run(() => b.Encode(new EncodeRequest(codec, engine, Width, Height, 60, frames, path), ct), ct);
                metrics[VideoMath.EncodeKey(codec, engine)] = r.Fps;
                if (codec == VideoCodec.H264 && (OwnClip is null || engine == VideoEngine.Gpu)) OwnClip = path;
            }
            catch (VideoUnavailableException e) { notes.Add(name + ": " + e.Message); }
        }
        if (metrics.Count > 0) _history.Add(new BenchRecord("video.enc", _services.WallClock(), metrics));
        Status = string.Join(" ", new[] { Strings.T("Tests.Done", lang) }.Concat(notes));
    });

    [RelayCommand]
    public Task<bool> RunDecodeAsync() => Guard("dec", async (b, ct) =>
    {
        var lang = Loc.Instance.Lang;
        var path = SourcePath ?? OwnClip;
        if (path is null || !File.Exists(path))
        {
            // своего ролика ещё нет - сделать короткий (видеоблоком, если есть, иначе процессором)
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, "clip-decode.mp4");
            var engine = _caps!.HasHwEncoder(VideoCodec.H264) ? VideoEngine.Gpu : VideoEngine.Cpu;
            StageText = Strings.T("Video.StageMakeClip", lang);
            await Task.Run(() => b.Encode(new EncodeRequest(VideoCodec.H264, engine, Width, Height, 60, GpuFrames, path), ct), ct);
            OwnClip = path;
        }
        var info = await Task.Run(() => b.Probe(path), ct);
        var hevc = info.Codec.Contains("265", StringComparison.Ordinal);
        var hasHw = hevc ? _caps!.HwDecodersHevc.Count > 0 : _caps!.HwDecodersH264.Count > 0;
        var metrics = new Dictionary<string, double> { ["video.source.fps"] = info.Fps };
        var notes = new List<string> { Strings.F("Video.Source", lang, info.Codec, info.Width, info.Height, Units.Number(info.Fps, 0, lang)) };
        var runs = VideoMath.StreamCounts.Select(n => (n, VideoEngine.Gpu)).Append((1, VideoEngine.Cpu)).ToList();
        for (var i = 0; i < runs.Count; i++)
        {
            var (n, engine) = runs[i];
            if (engine == VideoEngine.Gpu && !hasHw) { if (n == 1) notes.Add(Strings.T("Video.NoHwDecoder", lang)); continue; }
            StageText = Strings.F("Video.StageDec", lang, Strings.T(engine == VideoEngine.Gpu ? "Video.Gpu" : "Video.Cpu", lang), n);
            Progress = (double)i / runs.Count;
            var seconds = DecodeSeconds;
            var r = await Task.Run(() => b.Decode(path, n, engine, seconds, ct), ct);
            foreach (var (k, v) in VideoMath.DecodeMetrics(engine, r, info.Fps)) metrics[k] = v;
        }
        _history.Add(new BenchRecord("video.dec", _services.WallClock(), metrics, Note: info.Codec + " " + info.Width + "x" + info.Height));
        Status = Strings.T("Tests.Done", lang) + ". " + string.Join(" ", notes);
    });

    [RelayCommand]
    public void UseOwnClip() => SourcePath = null;

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    /// <summary>Свои ролики - временные: папка удаляется при выходе (только своя, с номером процесса в имени).</summary>
    public void Dispose()
    {
        _cts?.Cancel();
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception) { /* занято плеером - останется во временной папке */ }
    }
}
