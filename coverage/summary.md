# Покрытие по ветвям

Считает `tools/coverage.py` (coverlet, cobertura). Поддельные источники `Core/Demo` исключены.

| Часть | Ветвей покрыто | Процент | Порог |
|---|---|---|---|
| Ядро (PcInfo.Core) | 3386 из 3588 | 94.4 % | >= 90 % |
| Источники Windows (PcInfo.Platform) | 378 из 484 | 78.1 % | - |
| Весь код без окон (Core + Platform) | 3764 из 4072 | 92.4 % | >= 80 % |

Меньше всего покрыто (классы от 6 ветвей):

- PcInfo.Core.Settings.WindowPlacement/Area: 10 из 20 (50 %)
- PcInfo.Platform.IpHelperPortSource: 20 из 32 (62 %)
- PcInfo.Platform.UsbSource: 146 из 206 (71 %)
- PcInfo.Platform.ProcessInfoSource: 6 из 8 (75 %)
- PcInfo.Core.Sources.Fixture: 204 из 264 (77 %)
- PcInfo.Core.Settings.WindowPlacement: 108 из 136 (79 %)
- PcInfo.Platform.DxgiSource: 26 из 32 (81 %)
- PcInfo.Platform.LhmSensorSource: 78 из 94 (83 %)
