using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Core.Settings;

namespace PcInfo.App.ViewModels;

/// <summary>Вариант размера («256 МБ»).</summary>
public sealed partial class SizeOption(int mb, string text) : ObservableObject
{
    public int Mb { get; } = mb;
    public string Text { get; } = text;
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Тест диска и тест памяти. Отмена - в любой момент; временный файл удаляет ядро.</summary>
public sealed partial class TestsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<AppSettings> _settings;
    private readonly Action<AppSettings> _save;
    private CancellationTokenSource? _cts;

    public static readonly int[] MemSizes = { 256, 512, 1024, 2048 };

    public TestsViewModel(AppServices services, Func<AppSettings> settings, Action<AppSettings> save)
    {
        _services = services;
        _settings = settings;
        _save = save;
        var s = settings();
        _folder = s.DiskFolder ?? DefaultFolder();
        DiskSizes = AppSettings.DiskSizes.Select(mb => new SizeOption(mb, Units.Bytes((long)mb << 20, Loc.Instance.Lang))).ToList();
        foreach (var o in DiskSizes) o.IsChecked = o.Mb == s.DiskSizeMb;
        MemOptions = MemSizes.Select(mb => new SizeOption(mb, Units.Bytes((long)mb << 20, Loc.Instance.Lang))).ToList();
        MemOptions[1].IsChecked = true;
    }

    public static string DefaultFolder() => System.IO.Path.GetTempPath();

    public IReadOnlyList<SizeOption> DiskSizes { get; }
    public IReadOnlyList<SizeOption> MemOptions { get; }

    [ObservableProperty] private string _folder;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private IReadOnlyList<InfoRow> _diskRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<InfoRow> _memRows = Array.Empty<InfoRow>();
    [ObservableProperty] private string _diskStatus = "";
    [ObservableProperty] private string _memStatus = "";
    [ObservableProperty] private bool _memFailed;

    public DiskResult? LastDisk { get; private set; }
    public MemResult? LastMem { get; private set; }

    public int SelectedDiskMb => DiskSizes.FirstOrDefault(o => o.IsChecked)?.Mb ?? 256;
    public int SelectedMemMb => MemOptions.FirstOrDefault(o => o.IsChecked)?.Mb ?? 512;

    [RelayCommand]
    public async Task RunDiskAsync()
    {
        if (IsRunning) return;
        var lang = Loc.Instance.Lang;
        var folder = Folder.Trim();
        var mb = SelectedDiskMb;
        _save(_settings() with { DiskFolder = folder, DiskSizeMb = mb });
        _cts = new CancellationTokenSource();
        IsRunning = true;
        DiskStatus = "";
        DiskRows = Array.Empty<InfoRow>();
        var progress = new Progress<BenchProgress>(p => { Progress = p.Fraction; StageText = Strings.F("Tests.Running", Loc.Instance.Lang, Strings.T(p.StageKey, Loc.Instance.Lang)); });
        try
        {
            var token = _cts.Token;
            var result = await Task.Run(() => DiskBenchmark.Run(_services.BenchFs, folder, new DiskOptions((long)mb << 20), progress, token), token);
            LastDisk = result;
            DiskRows = DiskResultRows(result, lang);
            DiskStatus = Strings.T("Tests.Done", lang);
        }
        catch (OperationCanceledException) { DiskStatus = Strings.T("Tests.Cancelled", lang); }
        catch (NotEnoughSpaceException e) { DiskStatus = Strings.F("Tests.Disk.NoSpace", lang, Units.Bytes(e.Need, lang), Units.Bytes(e.Free, lang)); }
        catch (Exception e) { DiskStatus = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
            Progress = 0;
        }
    }

    public static IReadOnlyList<InfoRow> DiskResultRows(DiskResult r, Lang lang) => new[]
    {
        new InfoRow(Strings.T("Tests.SeqWrite", lang), Units.Rate(r.SeqWrite, lang)),
        new InfoRow(Strings.T("Tests.SeqRead", lang), Units.Rate(r.SeqRead, lang)),
        new InfoRow(Strings.T("Tests.RndWrite", lang), $"{Units.Rate(r.RndWrite, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndWriteIops, 0, lang))})"),
        new InfoRow(Strings.T("Tests.RndRead", lang), $"{Units.Rate(r.RndRead, lang)} ({Strings.F("Tests.Iops", lang, Units.Number(r.RndReadIops, 0, lang))})"),
    };

    [RelayCommand]
    public async Task RunMemoryAsync()
    {
        if (IsRunning) return;
        var lang = Loc.Instance.Lang;
        var mb = SelectedMemMb;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        MemStatus = "";
        MemRows = Array.Empty<InfoRow>();
        var progress = new Progress<BenchProgress>(p => { Progress = p.Fraction; StageText = Strings.F("Tests.Running", Loc.Instance.Lang, Strings.T(p.StageKey, Loc.Instance.Lang)); });
        try
        {
            var token = _cts.Token;
            var r = await Task.Run(() => MemoryBenchmark.Run(mb, progress, token), token);
            LastMem = r;
            MemRows = MemResultRows(r, lang);
            MemFailed = r.Errors > 0;
            MemStatus = Strings.T("Tests.Done", lang);
        }
        catch (OperationCanceledException) { MemStatus = Strings.T("Tests.Cancelled", lang); }
        catch (OutOfMemoryException) { MemStatus = Strings.F("Tests.Failed", lang, "OutOfMemory"); }
        catch (Exception e) { MemStatus = Strings.F("Tests.Failed", lang, e.Message); }
        finally
        {
            IsRunning = false;
            StageText = "";
            Progress = 0;
        }
    }

    public static IReadOnlyList<InfoRow> MemResultRows(MemResult r, Lang lang) => new[]
    {
        new InfoRow(Strings.T("Tests.Mem.Read", lang), Units.Rate(r.ReadBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Write", lang), Units.Rate(r.WriteBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Copy", lang), Units.Rate(r.CopyBps, lang)),
        new InfoRow(Strings.T("Tests.Mem.Latency", lang), Units.Number(r.LatencyNs, 1, lang) + (lang == Lang.Ru ? " нс" : " ns")),
        new InfoRow(Strings.T("Tests.Mem.Check", lang), r.Errors == 0
            ? Strings.F("Tests.Mem.CheckOk", lang, Units.Bytes(r.CheckedBytes, lang))
            : Strings.F("Tests.Mem.CheckBad", lang, r.Errors)),
    };

    [RelayCommand]
    public void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void SelectDisk(SizeOption o)
    {
        foreach (var x in DiskSizes) x.IsChecked = x == o;
    }

    [RelayCommand]
    private void SelectMem(SizeOption o)
    {
        foreach (var x in MemOptions) x.IsChecked = x == o;
    }
}
