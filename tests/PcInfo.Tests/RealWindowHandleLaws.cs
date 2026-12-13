using System.Diagnostics;
using PcInfo.App;
using PcInfo.App.ViewModels;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Ревью 30.10, В10: «хэндлы ядра ползут на 2-3 за окно» с настоящими источниками. Проба показала прогрев пула
/// потоков (первые 5-6 окон), дальше ровно. Закон: 16 окон с настоящими LHM, WMI, USB и портами - после прогрева
/// хэндлы и потоки не растут. Идёт вместе с настоящими запусками (Kind=Launch), не в покрытии CI.
/// </summary>
// Без соседей: параллельные настоящие запуски и пробы источников меняют число хэндлов процесса и мешают замеру.
[Collection("memory")]
public class RealWindowHandleLaws
{
    [Fact]
    [Trait("Kind", "Launch")]
    public void Шестнадцать_окон_с_настоящими_источниками_хэндлы_не_растут()
    {
        var list = new List<string>();
        var handles = new List<int>();
        for (var i = 0; i < 16; i++)
        {
            MainWindow? w = null;
            WpfRunner.Run(() =>
            {
                var vm = new MainViewModel(RealServices.Create("PcInfo.exe"), AppSettings.Default);
                w = new MainWindow(vm, persistPlacement: false);
                vm.Sensors.Start();
                _ = vm.Hardware.LoadAsync();
                _ = vm.Ports.RefreshAsync();
            });
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 20 && !WpfRunner.Invoke(() => w!.ViewModel.Hardware.Snapshot is not null && w.ViewModel.Ports.Loaded && w.ViewModel.Sensors.History.SeriesCount > 0))
                Thread.Sleep(100);
            WpfRunner.Run(() => w!.Close());
            Thread.Sleep(300); // 12.12 q3: под нагрузкой фоновые чтения закрытого окна ещё доживали - мерили их хэндлы
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var p = Process.GetCurrentProcess();
            list.Add($"{p.HandleCount}/{p.Threads.Count}/{ThreadPool.ThreadCount}");
            handles.Add(p.HandleCount);
        }
        // утечка хэндла на окно даёт +10 за последние десять; шум соседей - отдельные всплески: меньшее из трёх последних против
        // большего из трёх после разогрева
        // q4 12.12: пул потоков дорос на поток (6 -> 7) посреди серии - ступенька +7 и дальше ровно (1305 x4). Утечка на окно
        // растёт и в конце, поэтому ступенька до 12 прощается, только если последние пять окон ровные (разброс <= 1).
        var growth = handles.TakeLast(3).Min() - handles.Skip(3).Take(3).Max();
        var tailFlat = handles.TakeLast(5).Max() - handles.TakeLast(5).Min() <= 1;
        Assert.True(growth <= 6 || (growth <= 12 && tailFlat), "хэндлы/потоки/пул: " + string.Join(", ", list));
    }
}
