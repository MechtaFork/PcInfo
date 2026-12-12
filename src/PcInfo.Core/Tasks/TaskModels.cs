namespace PcInfo.Core.Tasks;

/// <summary>Сведения процесса для «Подробностей», которые есть не в общем снимке: пользователь, командная строка, разрядность.</summary>
public sealed record ProcExtra(string? User, string? CommandLine, string? Arch, bool Suspended = false)
{
    public static readonly ProcExtra None = new(null, null, null);
}

/// <summary>Где записан пункт автозагрузки.</summary>
public enum StartupScope { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }

/// <summary>
/// Пункт автозагрузки (как вкладка Диспетчера задач): имя, команда, где записан, включён ли (StartupApproved),
/// издатель (из версии файла). Влияние на загрузку Windows считает по журналу загрузки - мы его не выдумываем.
/// </summary>
public sealed record StartupItem(string Name, string Command, StartupScope Scope, bool Enabled, string? Publisher, string? FilePath)
{
    /// <summary>Пункты машины (HKLM, общая папка) меняются только от администратора.</summary>
    public bool NeedsAdmin => Scope is StartupScope.MachineRun or StartupScope.MachineRun32 or StartupScope.CommonFolder;
}

public enum ServiceState { Stopped, StartPending, StopPending, Running, ContinuePending, PausePending, Paused, Unknown }

public enum ServiceStart { Boot, System, Auto, Manual, Disabled, Unknown }

/// <summary>Служба Windows: имя, отображаемое имя, состояние, тип запуска, PID (у работающей), группа.</summary>
public sealed record ServiceItem(string Name, string Display, ServiceState State, ServiceStart Start, int Pid, string? Group);

/// <summary>Сеанс пользователя (вкладка «Пользователи»): номер, имя, состояние.</summary>
public sealed record UserSession(int SessionId, string User, string State);

/// <summary>
/// Загрузка видеокарты по движкам из счётчиков Windows «GPU Engine»: экземпляр (pid, адаптер, движок, тип) и процент.
/// Имя экземпляра Windows: pid_1234_luid_0x00000000_0x0000D1E2_phys_0_eng_0_engtype_3D.
/// </summary>
public sealed record GpuEngineSample(int Pid, string Adapter, int Engine, string EngineType, double Percent);

/// <summary>Память видеокарты из «GPU Adapter Memory»: выделенная и общая (байт) по адаптеру.</summary>
public sealed record GpuAdapterMemory(string Adapter, long Dedicated, long Shared);

/// <summary>Скорость обновления как в Диспетчере задач (секунды; 0 - пауза).</summary>
public enum RefreshSpeed { High, Normal, Low, Paused }

/// <summary>Энергопотребление процесса словами, как в Диспетчере задач.</summary>
public enum PowerLevel { VeryLow, Low, Moderate, High, VeryHigh }

/// <summary>
/// Источник диспетчера задач (Platform; в законах и кадрах - свои данные): снимки процессов, сведения для «Подробностей»,
/// окна, автозагрузка, службы, сеансы, движки видеокарты. Чего не узнать - пусто, без исключений.
/// </summary>
public interface ITaskSource
{
    ProcSnapshot Take();
    ProcExtra Extra(ProcSample s);
    /// <summary>PID процессов с видимыми окнами верхнего уровня (группа «Приложения»).</summary>
    IReadOnlySet<int> WindowPids();
    IReadOnlyList<StartupItem> Startup();
    IReadOnlyList<ServiceItem> Services();
    IReadOnlyList<UserSession> Sessions();
    IReadOnlyList<GpuEngineSample> GpuEngines();
}

/// <summary>
/// Действия диспетчера задач кроме процессов (Platform; в законах - запись вызовов). Отказ в доступе -
/// UnauthorizedAccessException: окно предлагает «Повторить от администратора» (UAC, не тихо).
/// </summary>
public interface ITaskActions
{
    void SetEfficiency(int pid, bool on);
    void SetStartup(StartupItem item, bool enabled);
    void StartService(string name);
    void StopService(string name);
    void OpenLocation(string path);
    void Properties(string path);
    void SearchOnline(string name);
    string Dump(int pid, string folder);
    void RestartExplorer();
    void Run(string command, bool admin);
    /// <summary>Повторить действие от администратора: PcInfo.exe --task ... через UAC. false - человек отказал.</summary>
    bool Elevate(string verb, string arg);
}

/// <summary>Нет диспетчера задач (старые законы, кадры без процессов): пустые списки.</summary>
public sealed class NoTaskSource : ITaskSource
{
    public ProcSnapshot Take() => new(0, Array.Empty<ProcSample>(), Environment.ProcessorCount);
    public ProcExtra Extra(ProcSample s) => ProcExtra.None;
    public IReadOnlySet<int> WindowPids() => new HashSet<int>();
    public IReadOnlyList<StartupItem> Startup() => Array.Empty<StartupItem>();
    public IReadOnlyList<ServiceItem> Services() => Array.Empty<ServiceItem>();
    public IReadOnlyList<UserSession> Sessions() => Array.Empty<UserSession>();
    public IReadOnlyList<GpuEngineSample> GpuEngines() => Array.Empty<GpuEngineSample>();
}
