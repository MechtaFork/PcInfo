# PcInfo

**Version 1.0.0, not released yet** (waiting for review). A Windows utility that shows what is inside the PC:
graphics, processor, memory sticks, disks with SMART, motherboard, monitors and Windows; temperatures and load
as live charts with an overheat warning; USB devices and open network ports with the program that holds each
one; quick disk and memory tests; a "my PC" report without serial numbers.

[![Status](https://img.shields.io/badge/status-not_released-orange)](#) [![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE) [![WPF](https://img.shields.io/badge/.NET_8_WPF-512BD4?logo=dotnet&logoColor=white)](https://learn.microsoft.com/dotnet/desktop/wpf/) [![Built with Claude Code](https://img.shields.io/badge/Built_with-Claude_Code-D97757?logo=claude&logoColor=white)](https://claude.com/claude-code)

Code, tests and docs are written by Claude (Anthropic) in Claude Code. Ideas, testing and decisions - Alexey.

[Русская версия](README.ru.md)

![Hardware](docs/images/hardware.png)

## What it shows

| Page | What |
|---|---|
| Hardware | Processor (cores, threads, clocks, cache), graphics (video memory as in Task Manager, driver, display mode), memory (total, slots, every stick: size, speed, type, maker), disks (type, bus, health, SMART: temperature, wear, power-on hours), board and BIOS, monitors from EDID (model, diagonal, native resolution, refresh), Windows |
| Sensors | Temperatures, load, clocks, fans, power; a chart of the chosen sensor and small charts for 5 minutes; an overheat warning once per episode; limits for CPU, GPU, disks and board |
| Ports and devices | USB tree: controller - hub - device, speed, power, problems; listening network ports (TCP/UDP, address, PID, program and path); connections on demand. View only: nothing is closed |
| Tests | Disk: sequential and random read and write on a temporary file without the Windows cache (always deleted, even when cancelled). Memory: bandwidth, latency and a check of its own buffer - not a full memtest |
| Report | "My PC" as a PNG image and Markdown text without serial numbers, MAC, UUID, user or computer name |

| Sensors | Ports and devices |
|---|---|
| ![Sensors](docs/images/sensors.png) | ![Ports](docs/images/ports.png) |
| **Tests** | **Light theme** |
| ![Tests](docs/images/tests.png) | ![Light theme](docs/images/light.png) |

The report as an image (for the made-up laptop from the tests): [docs/images/report.png](docs/images/report.png).
Narrow window: [docs/images/narrow.png](docs/images/narrow.png). The screenshots show the Russian interface;
English is one click away.

## Administrator rights and the sensor driver

The app runs with user rights. Without administrator rights disk SMART and some sensors (CPU core and board
temperatures, fans) are hidden - the app says so and offers "Restart as administrator". CPU and board
temperatures are read by LibreHardwareMonitor through the [PawnIO](https://pawnio.eu) driver; the app does not
install it, it only shows whether it is installed.

## Build

`tools/build.ps1` (needs .NET 8 SDK and Inno Setup 6) puts `PcInfo.exe` (single file),
`PcInfo-1.0.0-portable.zip` and `PcInfo-Setup-1.0.0.exe` into `dist/`. There are no GitHub releases yet.

## Layout

- `src/PcInfo.Core` - the core without WPF: parsing WMI, DXGI, registry and EDID answers, units, sections,
  sensor history and overheat, port tables, USB tree, disk and memory tests, the report and the privacy check.
- `src/PcInfo.Platform` - real Windows sources: WMI/CIM, DXGI, registry, display modes, LibreHardwareMonitorLib,
  IP Helper, Configuration Manager and USB hubs, the unbuffered file.
- `src/PcInfo.App` - the WPF window: five Paint Pro themes, Russian and English, a narrow layout, the window
  remembers its size and place.

## Checks

155 xUnit laws: random and broken WMI answers never crash collection, EDID and port tables round-trip, units
and rounding, two hours of accelerated sensor history do not grow, one overheat warning per episode, the test
file is always deleted, the report has nothing private; the window is checked by off-screen renders in all
five themes, wide and narrow, in two languages (font size, WCAG AA contrast of what is drawn, clipping,
overlaps, broken words); 20 real launches in a row without handle growth.
Branch coverage: [coverage/summary.md](coverage/summary.md) (core >= 90 %, all non-UI code >= 80 %),
mutants: [coverage/mutants.md](coverage/mutants.md).

```
dotnet test tests/PcInfo.Tests          # all laws
py -3.13 tools/coverage.py              # coverage with thresholds
py -3.13 tools/mutate.py                # mutants
```

## License

MIT, see [LICENSE](LICENSE). Sensors - [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).
