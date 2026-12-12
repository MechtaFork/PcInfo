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

    /// <summary>Часы на стене (время выбранной точки графика); в законах и кадрах - постоянные.</summary>
    public Func<DateTime> WallClock { get; init; } = () => DateTime.Now;

    /// <summary>Счётчики Windows для «Обзора» (память, диски, сеть).</summary>
    public Func<PcInfo.Core.Overview.ISystemStatsSource> Stats { get; init; } = () => new PcInfo.Core.Overview.NoSystemStats();

    /// <summary>Запускать ли опрос датчиков таймером (в снимках окна - нет, кадр задаётся руками).</summary>
    public bool LiveSensors { get; init; } = true;

    /// <summary>Свободная память системы, байт (тест памяти не начинается, если её мало); не узнать - null.</summary>
    public Func<long?> FreeMemory { get; init; } = () => null;

    /// <summary>Часы тестов производительности (в законах - поддельные, у поддельного диска свои).</summary>
    public PcInfo.Core.Bench.IClock? BenchClock { get; init; }

    /// <summary>Сколько секунд длится каждый случайный замер диска (в законах - доли секунды).</summary>
    public double DiskRandomSeconds { get; init; } = 3;

    /// <summary>Сколько секунд мерить каждую скорость памяти (в законах - доли секунды).</summary>
    public double MemorySecondsPerTest { get; init; } = 0.4;

    /// <summary>Файл истории прогонов тестов (null - история только в памяти: законы и кадры).</summary>
    public string? BenchHistoryPath { get; init; }

    /// <summary>Тест видеокарты DirectX 11 (null - видеокарты нет: понятное сообщение).</summary>
    public PcInfo.Core.Gpu.IGpuBench? Gpu { get; init; }

    /// <summary>DPC драйверов через ETW (от администратора; null - не умеем).</summary>
    public PcInfo.Core.Bench.IDpcSource? Dpc { get; init; }

    /// <summary>Тест видео Media Foundation (null - нет: понятное сообщение).</summary>
    public PcInfo.Core.Video.IVideoBench? Video { get; init; }

    /// <summary>Папка Windows (по ней узнаётся системный диск для предупреждения теста диска).</summary>
    public string SystemFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
}
