using CommunityToolkit.Mvvm.ComponentModel;
using PcInfo.App.Services;
using PcInfo.Core.Bench;

namespace PcInfo.App.ViewModels;

/// <summary>Таблица результатов одной карточки: строится из истории (этот прогон и прошлый) и перестраивается сама.</summary>
public sealed partial class TableSlot : ObservableObject
{
    private readonly BenchHistory _history;

    public TableSlot(TableSpec spec, BenchHistory history)
    {
        Spec = spec;
        _history = history;
        Rebuild();
    }

    public TableSpec Spec { get; }

    [ObservableProperty] private ResultTable? _table;

    public void Rebuild()
    {
        var (cur, prev) = _history.CurrentAndPrevious(Spec.TestId);
        Table = BenchTables.Build(Spec, cur, prev, Loc.Instance.Lang);
    }
}

/// <summary>
/// Все таблицы раздела «Тесты» (этап 10): у каждого теста одинаковая таблица - колонки, числа вправо, единицы в
/// заголовке, прошлый прогон серым. Новый прогон в истории или смена языка - нужные таблицы перестраиваются.
/// </summary>
public sealed class TableBoard : IDisposable
{
    private readonly BenchHistory _history;

    public TableBoard(BenchHistory history)
    {
        _history = history;
        CpuScore = new(BenchTables.CpuScore, history);
        Cache = new(BenchTables.Cache, history);
        Memory = new(BenchTables.Memory, history);
        Stability = new(BenchTables.Stability, history);
        Disk = new(BenchTables.Disk, history);
        Latency = new(BenchTables.Latency, history);
        Stress = new(BenchTables.Stress, history);
        GpuStress = new(BenchTables.GpuStress, history);
        GpuScenes = new(BenchTables.GpuScenes, history);
        GpuCompute = new(BenchTables.GpuCompute, history);
        Ray = new(BenchTables.Ray, history);
        Full = new(BenchTables.Full, history);
        VideoDecode = new(BenchTables.VideoDecode, history);
        VideoEncode = new(BenchTables.VideoEncode, history);
        All = new[] { CpuScore, Cache, Memory, Stability, Disk, Latency, Stress, GpuStress, GpuScenes, GpuCompute, Ray, VideoDecode, VideoEncode, Full };
        history.Added += OnAdded;
        Loc.Instance.Changed += RebuildAll;
    }

    public TableSlot CpuScore { get; }
    public TableSlot Cache { get; }
    public TableSlot Memory { get; }
    public TableSlot Stability { get; }
    public TableSlot Disk { get; }
    public TableSlot Latency { get; }
    public TableSlot Stress { get; }
    public TableSlot GpuStress { get; }
    public TableSlot GpuScenes { get; }
    public TableSlot GpuCompute { get; }
    public TableSlot Ray { get; }
    public TableSlot Full { get; }
    public TableSlot VideoDecode { get; }
    public TableSlot VideoEncode { get; }
    public IReadOnlyList<TableSlot> All { get; }

    private void OnAdded(BenchRecord r)
    {
        foreach (var s in All)
            if (r.TestId == s.Spec.TestId || r.TestId.StartsWith(s.Spec.TestId + ".", StringComparison.Ordinal)) s.Rebuild();
    }

    public void RebuildAll()
    {
        foreach (var s in All) s.Rebuild();
    }

    public void Dispose()
    {
        _history.Added -= OnAdded;
        Loc.Instance.Changed -= RebuildAll;
    }
}
