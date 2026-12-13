using PcInfo.Core.Bench;
using System.Diagnostics;
using PcInfo.Core.Gpu;
using PcInfo.Platform;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Этап 8: видеокарта DirectX 11. Законы - на программном устройстве WARP (есть в любой Windows и в CI).</summary>
[Collection("memory")]
public class GpuLaws
{
    private static readonly D3D11Bench Bench = new();

    [Fact]
    public void FPS_по_поддельным_временам_кадров()
    {
        var s = GpuMath.Frames(Enumerable.Repeat(10.0, 500).ToList());
        Assert.Equal(100, s.AvgFps, 6);
        Assert.Equal(100, s.Low1Fps, 6);
        Assert.Equal(5, s.Seconds, 6);
        var slow = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(50.0, 10)).ToList();
        var t = GpuMath.Frames(slow);
        Assert.Equal(20, t.Low1Fps, 6);                      // 1 % самых медленных - по 50 мс
        Assert.Equal(1000 / 10.4, t.AvgFps, 6);              // кадров / секунд
        var r = new Random(401);
        for (var i = 0; i < 1000; i++)
        {
            var v = Enumerable.Range(0, r.Next(1, 400)).Select(_ => r.Next(10) == 0 ? double.NaN : r.NextDouble() * 40 + 0.1).ToList();
            var f = GpuMath.Frames(v);
            if (f.Frames == 0) continue;
            Assert.True(f.Low1Fps <= f.AvgFps + 1e-9, $"{f}");
        }
        Assert.Equal(0, GpuMath.Frames(null).AvgFps);
    }

    [Fact]
    public void Вычисления_на_видеокарте_совпадают_с_процессором()
    {
        var r = new Random(402);
        for (var run = 0; run < 5; run++)
        {
            var x = Enumerable.Range(0, r.Next(1, 3000)).Select(_ => (float)(r.NextDouble() * 4 - 2)).ToArray();
            var a = (float)(0.5 + r.NextDouble() * 0.49);
            var b = (float)(r.NextDouble() - 0.5);
            var k = r.Next(0, 300);
            var gpu = Bench.ComputeCheck(IGpuBench.Warp, x, a, b, k);
            var cpu = GpuMath.CpuCheck(x, a, b, k);
            Assert.Equal(cpu.Length, gpu.Length);
            for (var i = 0; i < cpu.Length; i++)
                Assert.True(Math.Abs(cpu[i] - gpu[i]) <= 1e-4f * Math.Max(1, Math.Abs(cpu[i])), $"[{i}] {cpu[i]} vs {gpu[i]} (k={k})");
        }
    }

    [Fact]
    public void Три_сцены_и_вычисления_на_WARP()
    {
        for (var scene = 0; scene < 3; scene++)
        {
            var frames = Bench.RenderScene(IGpuBench.Warp, new SceneRequest(scene, 96, 54, 0.15), CancellationToken.None);
            var s = GpuMath.Frames(frames);
            Assert.True(s.Frames >= 3 && s.AvgFps > 0, $"сцена {scene}: {s}");
        }
        var c = Bench.Compute(IGpuBench.Warp, 0.05, CancellationToken.None);
        Assert.True(c.Fp32Gflops > 0 && c.MemoryGBps > 0, $"{c}");
        Assert.True(c.Fp64Gflops is null or > 0);
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Bench.RenderScene(IGpuBench.Warp, new SceneRequest(1, 64, 36, 5), cts.Token));
        Assert.Throws<ArgumentOutOfRangeException>(() => Bench.RenderScene(IGpuBench.Warp, new SceneRequest(7, 64, 36, 1), CancellationToken.None));
    }

    [Fact]
    public void Нет_видеокарты_понятное_сообщение_а_список_не_падает()
    {
        Assert.Throws<GpuUnavailableException>(() => Bench.RenderScene(9999, new SceneRequest(0, 64, 36, 0.01), CancellationToken.None));
        var list = Bench.Adapters();
        Assert.All(list, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        Assert.Equal(list.Count, list.Select(a => a.Index).Distinct().Count());
    }

    /// <summary>Подбор эталона (не закон): PCINFO_GPU_CALIBRATE=файл - FPS сцен и вычисления первой настоящей видеокарты.</summary>
    [Fact]
    [Trait("Kind", "Calibrate")]
    public void Калибровка_эталона_видеокарты()
    {
        var path = Environment.GetEnvironmentVariable("PCINFO_GPU_CALIBRATE");
        if (string.IsNullOrEmpty(path)) return;
        var gpu = Bench.Adapters().First(a => !a.IsSoftware);
        var lines = new List<string> { gpu.Name };
        foreach (var (res, w, h) in Points.Resolutions)
            for (var scene = 0; scene < 3; scene++)
            {
                var f = GpuMath.Frames(Bench.RenderScene(gpu.Index, new SceneRequest(scene, w, h, 2), CancellationToken.None));
                lines.Add($"{GpuMath.Scenes[scene]} {res}p: {f.AvgFps:F0} fps, 1% {f.Low1Fps:F0}");
            }
        var rt = Bench.RayTrace(gpu.Index, new RayRequest(1920, 1080, 2, 1 << 20), CancellationToken.None);
        lines.Add($"rt gpu {rt.MSamplesPerSecond:F0} Msps; cpu {RayTracer.RenderCpu(new RayRequest(640, 360, 2, 1 << 20), Environment.ProcessorCount, CancellationToken.None).MSamplesPerSecond:F2} Msps");
        var c = Bench.Compute(gpu.Index, 0.5, CancellationToken.None);
        lines.Add($"fp32 {c.Fp32Gflops:F0} GFLOPS, fp64 {c.Fp64Gflops:F0}, mem {c.MemoryGBps:F0} GB/s");
        File.WriteAllLines(path, lines);
    }

    [Fact]
    public void Двадцать_прогонов_освобождают_устройство()
    {
        int Handles()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            using var p = Process.GetCurrentProcess();
            return p.HandleCount;
        }
        var list = new List<int>();
        for (var i = 0; i < 20; i++)
        {
            Bench.RenderScene(IGpuBench.Warp, new SceneRequest(i % 3, 64, 36, 0.01), CancellationToken.None);
            list.Add(Handles());
        }
        Assert.True(list[^1] - list[4] <= 8, "хэндлы: " + string.Join(",", list));
    }
}
