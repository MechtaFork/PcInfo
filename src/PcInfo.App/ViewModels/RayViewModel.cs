using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Gpu;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Трассировка лучей «как Blender» (этап 10, Алексей 30.10): сцена со светом, отражениями и стеклом проявляется на
/// глазах - сначала все ядра процессора (как Cinebench), потом видеокарта (вычислительный шейдер той же сцены).
/// Балл - миллионы сэмплов в секунду; в истории - одна запись на оба устройства.
/// </summary>
public sealed partial class RayViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly BenchHistory _history;
    private readonly Func<int> _adapter;
    private CancellationTokenSource? _cts;

    public RayViewModel(AppServices services, BenchHistory history, Func<int> adapter)
    {
        _services = services;
        _history = history;
        _adapter = adapter;
    }

    public const string GateName = "ray";

    private TestGate? _testGate;

    public TestGate? Gate
    {
        get => _testGate;
        set { _testGate = value; if (value is not null) value.Changed += () => OnPropertyChanged(nameof(CanStart)); }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanStart))] private bool _isRunning;
    public bool CanStart => !IsRunning && (Gate?.CanStart(GateName) ?? true);

    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private string _liveText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private WriteableBitmap? _image;

    /// <summary>Секунд на процессор и на видеокарту (законы - доли секунды, полный прогон - по 10).</summary>
    public double CpuSeconds { get; set; } = 15;
    public double GpuSeconds { get; set; } = 15;
    public int CpuWidth { get; set; } = 640;
    public int CpuHeight { get; set; } = 360;
    public int GpuWidth { get; set; } = 1920;
    public int GpuHeight { get; set; } = 1080;
    public int Threads { get; set; } = Environment.ProcessorCount;

    public RayResult? LastCpu { get; private set; }
    public RayResult? LastGpu { get; private set; }

    private void Show(RayImage im, double msps)
    {
        if (Image is null || Image.PixelWidth != im.Width || Image.PixelHeight != im.Height)
            Image = new WriteableBitmap(im.Width, im.Height, 96, 96, PixelFormats.Bgra32, null);
        Image.WritePixels(new Int32Rect(0, 0, im.Width, im.Height), im.Bgra, im.Width * 4, 0);
        var lang = Loc.Instance.Lang;
        LiveText = Strings.F("Ray.Live", lang, im.SamplesPerPixel, Units.Number(msps, msps < 100 ? 1 : 0, lang));
    }

    [RelayCommand]
    public async Task RunAsync()
    {
        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;
        var lang = Loc.Instance.Lang;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsRunning = true;
        Status = "";
        LastCpu = LastGpu = null;
        var ui = Application.Current?.Dispatcher;
        var metrics = new Dictionary<string, double>();
        try
        {
            StageText = Strings.T("Ray.StageCpu", lang);
            var started = DateTime.UtcNow;
            void OnCpu(RayImage im)
            {
                var sec = Math.Max((DateTime.UtcNow - started).TotalSeconds, 1e-3);
                var msps = (double)im.SamplesPerPixel * im.Width * im.Height / sec / 1e6;
                void Do() { Show(im, msps); Progress = Math.Min(1, sec / Math.Max(CpuSeconds, 1e-3)) * 0.5; }
                if (ui is null || ui.CheckAccess()) Do(); else ui.BeginInvoke(Do);
            }
            var cpu = await Task.Run(() => RayTracer.RenderCpu(new RayRequest(CpuWidth, CpuHeight, CpuSeconds, 1 << 20), Threads, token, OnCpu), token);
            LastCpu = cpu;
            metrics["rt.cpu.msps"] = cpu.MSamplesPerSecond;
            metrics["rt.cpu.seconds"] = cpu.Seconds;
            if (_services.Gpu is { } gpu)
            {
                StageText = Strings.T("Ray.StageGpu", lang);
                started = DateTime.UtcNow;
                var adapter = _adapter();
                void OnGpu(RayImage im)
                {
                    var sec = Math.Max((DateTime.UtcNow - started).TotalSeconds, 1e-3);
                    var msps = (double)im.SamplesPerPixel * im.Width * im.Height / sec / 1e6;
                    void Do() { Show(im, msps); Progress = 0.5 + Math.Min(1, sec / Math.Max(GpuSeconds, 1e-3)) * 0.5; }
                    if (ui is null || ui.CheckAccess()) Do(); else ui.BeginInvoke(Do);
                }
                try
                {
                    var g = await Task.Run(() => gpu.RayTrace(adapter, new RayRequest(GpuWidth, GpuHeight, GpuSeconds, 1 << 20), token, OnGpu), token);
                    LastGpu = g;
                    metrics["rt.gpu.msps"] = g.MSamplesPerSecond;
                    metrics["rt.gpu.seconds"] = g.Seconds;
                }
                catch (GpuUnavailableException e) { Status = Strings.F("Gpu.Failed", lang, e.Message); }
            }
            _history.Add(new BenchRecord("rt", _services.WallClock(), metrics, Points.Derive(metrics).GetValueOrDefault("pts.rt.cpu") + Points.Derive(metrics).GetValueOrDefault("pts.rt.gpu")));
            if (Status.Length == 0) Status = Strings.T("Tests.Done", lang);
        }
        catch (OperationCanceledException) { Status = Strings.T("Tests.Cancelled", lang); }
        catch (Exception e) { Status = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
            Progress = 0;
        }
    }

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();
}
