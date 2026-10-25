using PcInfo.Core.Bench;
using PcInfo.Core.Ports;
using PcInfo.Core.Sensors;
using PcInfo.Core.Sources;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Откуда окно берёт данные. Настоящие источники - <see cref="Real"/>; тесты и кадры
/// README подставляют снимок и поддельные датчики (PcInfo.Core.Demo), окно о разнице не знает.
/// </summary>
public sealed record AppServices(
    Func<HardwareSources> Hardware,
    Func<ISensorSource> Sensors,
    IPortSource Ports,
    IProcessInfoSource Processes,
    IUsbSource Usb,
    IBenchFileSystem BenchFs,
    Func<bool> IsAdmin,
    string ExePath)
{
    /// <summary>Интервал опроса датчиков.</summary>
    public TimeSpan SensorInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Часы для датчиков (в тестах - ускоренные).</summary>
    public Func<double> Clock { get; init; } = () => Environment.TickCount64 / 1000.0;

    /// <summary>Запускать ли опрос датчиков таймером (в снимках окна - нет, кадр задаётся руками).</summary>
    public bool LiveSensors { get; init; } = true;
}
