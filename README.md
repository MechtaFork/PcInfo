# PcInfo

<img src="docs/images/icon.png" width="96" align="right" alt="PcInfo icon">

**Version 1.0.0** ([download](https://github.com/MechtaFork/PcInfo/releases/latest)). A Windows utility that shows what is inside the PC:
graphics, processor, memory sticks, disks with SMART, motherboard, monitors and Windows; temperatures and load
as live charts with an overheat warning; USB devices and open network ports with the program that holds each
one; performance tests like AnTuTu and AIDA64 (CPU and GPU stress and throttling, scores, cache and memory,
disk, memory stability, latency, a full run with a report); a "my PC" report without serial numbers.

[![Release](https://img.shields.io/badge/release-1.0.0-brightgreen)](https://github.com/MechtaFork/PcInfo/releases/latest) [![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE) [![WPF](https://img.shields.io/badge/.NET_8_WPF-512BD4?logo=dotnet&logoColor=white)](https://learn.microsoft.com/dotnet/desktop/wpf/) [![Built with Claude Code](https://img.shields.io/badge/Built_with-Claude_Code-D97757?logo=claude&logoColor=white)](https://claude.com/claude-code)

Code, tests and docs are written by Claude (Anthropic) in Claude Code. Ideas, testing and decisions - Alexey.

[Русская версия](README.ru.md)

![Hardware](docs/images/hardware.png)

## What it shows

| Page | What |
|---|---|
| Overview | Like Performance in Task Manager: processor, memory, every disk, every graphics card, network - a small chart and % for each; the chosen one gets a big chart for 60 s or 5 min, temperature and clock, and "used of total" for memory, disks and video memory |
| Hardware | Processor (cores, threads, clocks, cache), graphics (video memory as in Task Manager, driver, display mode), memory (total, slots, every stick: size, speed, type, maker), disks (type, bus, health, SMART: temperature, wear, power-on hours and a wear forecast at the same rate), board and BIOS, monitors from EDID (model, diagonal, native resolution, refresh), Windows; at the bottom - drivers of all devices by class: version, date, provider, unsigned ones marked |
| Sensors | Temperatures, load, clocks, fans, power, video memory; a chart of the chosen sensor (click the chart for the HH:MM:SS time and value of a point) and small charts for 5 minutes; a "To top" button in the long list; an overheat warning once per episode; limits for CPU, GPU, disks and board. Without administrator rights silent sensors show "-", not "0 MHz", and the CPU clock comes from Windows; a log of all sensors once a second (up to a day) as CSV for Excel A tray icon only for overheating alerts (a switch, off by default) and a mini sensor window over games on a button. |
| Ports and devices | USB tree: controller - hub - device, the name the device reports itself, port and hub ("port 3, hub 2, USB 2.0 port"), free ports, speed, power, problems; listening network ports (TCP/UDP, address, PID, program and path); connections on demand. View only: nothing is closed |
| Disk usage | Like WinDirStat: a multi-threaded scan of a drive or folder (a whole NTFS drive as administrator reads the MFT file table, like WizTree), progress and Stop, inaccessible folders are skipped and marked; a folder tree by size with shares, a treemap (area is size, color is file type, double-click opens a folder), extensions, the largest files and folders, duplicates by SHA-256, the previous scan opens at once. Cache and junk separately: Temp, browser caches, Windows Update, shader caches, npm/pip/NuGet/Gradle, dumps, error reports, old installers in Downloads, logs - each explained; deletion goes to the Recycle Bin only, only what is checked, after a confirmation with the total. CSV and HTML export |
| Task manager | Like Windows Task Manager: processes (apps, background, Windows; an app and its processes in one row; CPU, memory, disk, network, GPU and power with load shading), details (PID, user, priority, affinity, path, command line), startup apps (enable or disable, startup impact), services (start, stop, restart, start type), users, application log. End task, process tree, priority, affinity - by PID only and after confirmation; what needs rights - «Retry as administrator» |
| Folder history | What Windows remembers about folders opened in Explorer (ShellBags): a tree like Explorer and a timeline table, even for deleted folders, USB sticks, network shares and archives; filters by kind and period, details with times and raw bytes, a timeline, offline NTUSER.DAT and UsrClass.dat hives of another profile without loading them, CSV/HTML/JSON export; clearing only the selected entry, after Yes and with a .reg backup |
| File search | Names of all files on all drives are found as you type: an index from the NTFS file table (as administrator) or by walking folders, kept on disk, changes show up live (a watcher). Query language: AND, OR, NOT, phrases, * ?, regular expressions, ext:, size:, dm:/dc:/da: (today, last week), path:, parent:, depth:, attrib:, dupe:, empty:, content:; quick filters (audio, video, images, documents, archives, programs, folders), history and bookmarks; sort by any column without waiting, a million rows without lag, match highlight, text and image preview, the Explorer menu on right-click, drag and drop, open / folder / copy path / to Recycle Bin, CSV/TXT/EFU export, Ctrl+Alt+F brings the window up from any program |
| Tests | Full run with one button (about 10 minutes) and a quick run (30 s stress tests): an overall score card - a big number, CPU / memory / disk / GPU parts as bars and a comparison with the previous run. Scores are absolute, AnTuTu style: a test is work per second × a fixed weight, twice as fast gives twice the points, a part is the sum of its tests, the total is the sum of the parts. Every test has the same card: a note, a run button, a table (columns, numbers right-aligned, units in the header) and the previous run in gray under each number. CPU stress (integer, AVX2, mixed; 2/5/15/30 min or unlimited) with throttling and an explanation of "hotter at the start, then cooler" (fans ramp up late, boost at the start). CPU score on 1 core and all cores. L1/L2/L3 cache and RAM with vector loads. Memory stability. Latency: timer, thread gaps and driver DPCs via ETW (as administrator, per driver). DirectX 11 GPU: 3 real-time scenes (a night city with cars and a wet road, a field of Rubik cubes, a galaxy of 2.5 M particles) at 1080p and 1440p - visible in a window or full screen with FPS on top; FP32/FP64 and memory; GPU stress and combined stress. Blender-style ray tracing on CPU and GPU - one scene and one random generator. Video through Media Foundation: playback of 1/4/9 4K streams on the video engine and the CPU (frames, drops, video engine load), H.264 and H.265 encoding on the CPU and NVENC. Disk 1 MB and 4 KB at queue depth 1 and 32 with IOPS. History and comparison of any two runs; an HTML report with the same tables, and a PNG |
| Report | "My PC" as a PNG image, a PDF and Markdown text without serial numbers, MAC, UUID, user or computer name |

| Sensors | Ports and devices |
|---|---|
| ![Sensors](docs/images/sensors.png) | ![Ports](docs/images/ports.png) |
| **Tests** | **Light theme (Cotton)** |
| ![Tests](docs/images/tests.png) | ![Light theme](docs/images/light.png) |

All 10 themes (the same as in Paint Pro): [docs/images/themes.png](docs/images/themes.png).

The report as an image (for the made-up laptop from the tests): [docs/images/report.png](docs/images/report.png).
Overview: [docs/images/overview.png](docs/images/overview.png). Narrow window: [docs/images/narrow.png](docs/images/narrow.png). The screenshots show the Russian interface;
English is one click away.

## Administrator rights and the sensor driver

The app runs with user rights. Without administrator rights disk SMART and some sensors (CPU temperatures, power
and per-core clocks, board sensors, fans) are hidden - the app says so and offers "Restart as administrator".
Driver time (DPC) in "Latency and timers" is not measured: without rights it is a note, with rights "not measured
in this version". CPU and board
temperatures are read by LibreHardwareMonitor through the [PawnIO](https://pawnio.eu) driver; the app does not
install it, it only shows whether it is installed.

## Build

`tools/build.ps1` (needs .NET 8 SDK and Inno Setup 6) puts `PcInfo.exe` (single file),
`PcInfo-1.0.0-portable.zip` and `PcInfo-Setup-1.0.0.exe` into `dist/`. Ready builds are on the [releases page](https://github.com/MechtaFork/PcInfo/releases/latest).

## Layout

- `src/PcInfo.Core` - the core without WPF: parsing WMI, DXGI, registry and EDID answers, units, sections,
  sensor frame and history, overheat, Overview, port tables, USB tree and names, tests (stress, throttling, scores,
  cache, stability, latency, disk, memory, full run, JSON history), disk usage (tree, treemap, MFT parsing, cache and junk, duplicates), reports and the privacy check.
- `src/PcInfo.Platform` - real Windows sources: WMI/CIM, DXGI, registry, display modes, LibreHardwareMonitorLib,
  PDH counters (CPU clock, disks), IP Helper, Configuration Manager and USB hubs, the unbuffered file (queue depth 32
  through own handles), DirectX 11 through Vortice (rendering into a texture, no window).
- `src/PcInfo.App` - the WPF window: the 10 Paint Pro themes (MechtaFork dark by default; Retro 95, Macintosh 84 and the
  amber terminal change buttons, frames and the font, not only colours; snow and frost of Winter night and terminal
  scanlines can be switched off in the theme menu; the old theme choice moves to the closest new one), Russian and English, a narrow layout, the window
  remembers its size and place.

## Checks

393 xUnit laws: random and broken WMI answers never crash collection, EDID and port tables round-trip, units
and rounding, two hours of accelerated sensor history do not grow, one overheat warning per episode, a zero
from a sensor without rights is "no data", sensor ids are unique, the memory test takes no more than chosen,
stress stops within a fraction of a second, throttling on synthetic series, the history survives a broken file,
comparison is symmetric, GPU compute matches the CPU (on WARP), GPU ray tracing matches the CPU and repeats,
scenes draw a non-empty frame, showing a scene in a window changes FPS by at most 5 %, scores are monotonic and
the total is the sum of the parts, DPCs per driver and percentiles, the stress start temperature explanation,
the test file is always deleted, reports have
nothing private; the window is checked by off-screen renders in all 10 themes, wide and narrow, in two
languages and as whole pages (font size, WCAG AA contrast of what is drawn, clipping, overlaps, broken words);
20 real launches in a row and 16 windows with real sources without handle growth. Test loads in the laws last
fractions of a second on 1-2 threads.
Branch coverage: [coverage/summary.md](coverage/summary.md) (core >= 90 %, all non-UI code >= 80 %),
mutants: [coverage/mutants.md](coverage/mutants.md).

```
dotnet test tests/PcInfo.Tests          # all laws
py -3.13 tools/coverage.py              # coverage with thresholds
py -3.13 tools/mutate.py                # mutants
```

## License

MIT, see [LICENSE](LICENSE). Sensors - [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0),
DirectX 11 - [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (MIT).
