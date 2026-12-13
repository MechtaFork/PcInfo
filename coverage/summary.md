# Покрытие по ветвям

Считает `tools/coverage.py` (coverlet, cobertura). Поддельные источники `Core/Demo` исключены.

| Часть | Ветвей покрыто | Процент | Порог |
|---|---|---|---|
| Ядро (PcInfo.Core) | 4808 из 5096 | 94.3 % | >= 90 % |
| Источники Windows (PcInfo.Platform) | 688 из 912 | 75.4 % | - |
| Логика окон (PcInfo.App.ViewModels) | 1384 из 1682 | 82.3 % | - |
| Весь код без окон (Core + Platform + ViewModels) | 6880 из 7690 | 89.5 % | >= 80 % |

Меньше всего покрыто (классы от 6 ветвей):

- PcInfo.App.ViewModels.OverviewViewModel/<ReadStatsAndApplyAsync>d__32: 0 из 8 (0 %)
- PcInfo.Core.Bench.IBenchFile: 0 из 8 (0 %)
- PcInfo.Platform.MemoryStatus: 2 из 8 (25 %)
- PcInfo.Core.Settings.WindowPlacement/Area: 10 из 20 (50 %)
- PcInfo.Platform.WindowsCpuClock: 32 из 60 (53 %)
- PcInfo.App.ViewModels.PerfViewModel/<RunCacheAsync>d__74: 20 из 32 (62 %)
- PcInfo.Core.Bench.NativeBuffer`1: 10 из 16 (62 %)
- PcInfo.Platform.IpHelperPortSource: 20 из 32 (62 %)
