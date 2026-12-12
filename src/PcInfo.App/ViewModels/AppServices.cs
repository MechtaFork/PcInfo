using System.IO;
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

    /// <summary>Файловая система для анализа диска (в законах - временные папки или поддельная в памяти).</summary>
    public PcInfo.Core.DiskUsage.IFileWalker DiskWalker { get; init; } = new PcInfo.Core.DiskUsage.RealFileWalker();

    /// <summary>Корзина: удаление только туда (в законах - поддельная, записывает, что просили).</summary>
    public PcInfo.Core.DiskUsage.IRecycler? Recycler { get; init; }

    /// <summary>Сколько в Корзине (байт, объектов); не узнать - null.</summary>
    public Func<(long Bytes, long Files)?> RecycleBinSize { get; init; } = () => null;

    /// <summary>Переменные окружения для мест кеша (в законах - свои, указывают во временную папку).</summary>
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>Быстрый скан целого диска по MFT (администратор, NTFS); не подходит - null, тогда обычный обход.</summary>
    public Func<string, IProgress<PcInfo.Core.DiskUsage.ScanProgress>?, CancellationToken, PcInfo.Core.DiskUsage.ScanResult?>? FastScan { get; init; }

    /// <summary>Папка кеша сканов (null - не кешировать: законы и кадры).</summary>
    public string? DiskCacheDir { get; init; }

    /// <summary>Диски для выбора (корни «C:\», ...).</summary>
    public Func<IReadOnlyList<string>> Drives { get; init; } = () => DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable).Select(d => d.RootDirectory.FullName).ToList();

    /// <summary>Диспетчер задач (этап 12): процессы, автозагрузка, службы, сеансы, движки видеокарты.</summary>
    public PcInfo.Core.Tasks.ITaskSource Tasks { get; init; } = new PcInfo.Core.Tasks.NoTaskSource();

    /// <summary>Действия над процессом по PID (null - только просмотр).</summary>
    public PcInfo.Core.Tasks.IProcessControl? ProcControl { get; init; }

    /// <summary>Остальные действия диспетчера задач (null - только просмотр; в законах - запись вызовов).</summary>
    public PcInfo.Core.Tasks.ITaskActions? TaskActions { get; init; }

    /// <summary>История папок (этап 13): живой реестр текущего пользователя (null - нет).</summary>
    public PcInfo.Core.ShellBags.IShellBagSource? ShellBags { get; init; }

    /// <summary>Очистка истории папок (null - только просмотр; в законах - запись вызовов).</summary>
    public PcInfo.Core.ShellBags.IBagCleaner? BagCleaner { get; init; }

    /// <summary>Куда класть копии .reg перед очисткой.</summary>
    public string BagBackupDir { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcInfo", "shellbags-backup");

    /// <summary>Есть ли папка (история папок: «папки уже нет»); в законах - свой ответ.</summary>
    public Func<string, bool> FolderExists { get; init; } = Directory.Exists;

    /// <summary>Корень диска - съёмный (флешка) или его нет сейчас.</summary>
    public Func<string, bool> IsRemovableRoot { get; init; } = root =>
    {
        var d = new DriveInfo(root);
        return !d.IsReady || d.DriveType == DriveType.Removable;
    };

    /// <summary>Поиск файлов (этап 14): папка индекса и настроек (null - ничего не сохранять: законы и кадры).</summary>
    public string? SearchDir { get; init; }

    /// <summary>Обход папок для индекса поиска (в законах - временные папки).</summary>
    public PcInfo.Core.Search.IEntryWalker SearchWalker { get; init; } = new PcInfo.Core.Search.RealEntryWalker();

    /// <summary>Готовый индекс (кадры и законы вида - демо); null - сохранённый с диска или построить.</summary>
    public Func<PcInfo.Core.Search.FileIndex?>? SearchIndex { get; init; }

    /// <summary>Следить ли за изменениями файлов (наблюдатель); в кадрах с демо-индексом - нет.</summary>
    public bool SearchWatch { get; init; }

    /// <summary>Открыть файл или папку программой по умолчанию (в законах - запись вызовов).</summary>
    public Func<string, bool> ShellOpen { get; init; } = _ => false;

    /// <summary>Открыть папку с выделенным файлом (Проводник /select).</summary>
    public Func<string, bool> ShellSelect { get; init; } = _ => false;

    /// <summary>Контекстное меню Проводника для пути в точке экрана (окно, путь, x, y); null или false - своё меню.</summary>
    public Func<IntPtr, string, int, int, bool>? ShellMenu { get; init; }

    /// <summary>Окно «Свойства» Проводника.</summary>
    public Func<IntPtr, string, bool>? ShellProperties { get; init; }

    /// <summary>Прочитать файл (предпросмотр, поиск по содержимому); нет доступа - null или исключение ввода-вывода.</summary>
    public Func<string, Stream?> ReadFile { get; init; } = p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Папка Windows (по ней узнаётся системный диск для предупреждения теста диска).</summary>
    public string SystemFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
}
