using System.Globalization;
using System.Text.RegularExpressions;

namespace PcInfo.Core.Tasks;

/// <summary>Строка вкладки «Процессы»: приложение и все его процессы одной строкой (как группировка Диспетчера задач).</summary>
public sealed record ProcAppGroup(string Name, ProcGroup Group, IReadOnlyList<ProcRow> Members)
{
    public double CpuPercent => Math.Min(100, Members.Sum(m => m.CpuPercent));
    public long Memory => Members.Sum(m => m.S.PrivateBytes);
    public double DiskBps => Members.Sum(m => m.DiskBps);
    public double GpuPercent => Math.Min(100, Members.Sum(m => m.GpuPercent));
    public string? GpuEngine => Members.Where(m => m.GpuEngine is not null).OrderByDescending(m => m.GpuPercent).ThenBy(m => m.Pid).FirstOrDefault()?.GpuEngine;
    public int MinPid => Members.Min(m => m.Pid);
    public PowerLevel Power => TaskMath.Power(CpuPercent, GpuPercent, DiskBps);
}

/// <summary>Сводка вкладки «Пользователи»: сеанс и сумма его процессов.</summary>
public sealed record UserRow(int SessionId, string User, string State, int Processes, double CpuPercent, long Memory, double DiskBps);

/// <summary>Строка «Журнала приложений»: приложение и сколько оно потратило с запуска своих процессов.</summary>
public sealed record AppHistoryRow(string Name, int Processes, double CpuSeconds, long ReadBytes, long WriteBytes, DateTime FirstStartUtc);

/// <summary>
/// Расчёты диспетчера задач без Windows: движки видеокарты, энергопотребление словами, группы приложений, пользователи,
/// журнал приложений, флаг автозагрузки StartupApproved, маска сходства с ЦП. Чистые функции - законы на случайных входах.
/// </summary>
public static class TaskMath
{
    private static readonly Regex Instance = new(@"^pid_(\d+)_luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)$", RegexOptions.CultureInvariant);

    /// <summary>Экземпляр счётчика «GPU Engine» -> отсчёт; чужое имя или плохое число - null.</summary>
    public static GpuEngineSample? ParseEngine(string? name, double value)
    {
        if (name is null || !double.IsFinite(value)) return null;
        var m = Instance.Match(name);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            || !int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var eng)) return null;
        var type = m.Groups[5].Value.Trim();
        return new GpuEngineSample(pid, "luid_" + m.Groups[2].Value.ToLowerInvariant() + "_phys_" + m.Groups[3].Value, eng, type.Length == 0 ? "?" : type,
            Math.Clamp(value, 0, 100));
    }

    /// <summary>
    /// Загрузка по типу движка у каждого адаптера, как график Диспетчера задач: у движка - сумма всех процессов (не больше
    /// 100), у типа - самый занятый движок этого типа.
    /// </summary>
    public static Dictionary<(string Adapter, string Type), double> EngineTypes(IEnumerable<GpuEngineSample> samples)
    {
        var perEngine = samples.GroupBy(s => (s.Adapter, s.Engine, s.EngineType))
            .Select(g => (g.Key, Value: Math.Min(100, g.Sum(s => s.Percent))));
        return perEngine.GroupBy(e => (e.Key.Adapter, e.Key.EngineType))
            .ToDictionary(g => (g.Key.Adapter, g.Key.EngineType), g => g.Max(e => e.Value));
    }

    /// <summary>ГП процесса: самый занятый его движок (процент и подпись «ГП 0 - 3D»), как колонки Диспетчера задач.</summary>
    public static Dictionary<int, (double Percent, string Engine)> PerProcess(IEnumerable<GpuEngineSample> samples)
    {
        var adapters = new Dictionary<string, int>();
        var res = new Dictionary<int, (double, string)>();
        foreach (var g in samples.GroupBy(s => (s.Pid, s.Adapter, s.Engine, s.EngineType)))
        {
            if (!adapters.TryGetValue(g.Key.Adapter, out var n)) adapters[g.Key.Adapter] = n = adapters.Count;
            var v = Math.Min(100, g.Sum(s => s.Percent));
            if (!res.TryGetValue(g.Key.Pid, out var old) || v > old.Item1)
                res[g.Key.Pid] = (v, $"GPU {n} - {g.Key.EngineType}");
        }
        return res;
    }

    /// <summary>Строки с ГП из движков (процесса нет в движках - 0 %).</summary>
    public static List<ProcRow> WithGpu(IEnumerable<ProcRow> rows, IReadOnlyDictionary<int, (double Percent, string Engine)> gpu) =>
        rows.Select(r => gpu.TryGetValue(r.Pid, out var g) ? r with { GpuPercent = g.Percent, GpuEngine = g.Percent > 0 ? g.Engine : null } : r).ToList();

    /// <summary>
    /// Энергопотребление словами из ЦП %, ГП % и диска (байт/с). Монотонно по каждому входу: больше нагрузки - не ниже уровня.
    /// </summary>
    public static PowerLevel Power(double cpu, double gpu, double diskBps)
    {
        static double Ok(double v) => double.IsFinite(v) && v > 0 ? v : 0;
        var score = Ok(cpu) + Ok(gpu) * 0.6 + Math.Min(Ok(diskBps) / 10e6, 20);
        return score switch
        {
            < 0.5 => PowerLevel.VeryLow,
            < 3 => PowerLevel.Low,
            < 10 => PowerLevel.Moderate,
            < 25 => PowerLevel.High,
            _ => PowerLevel.VeryHigh,
        };
    }

    /// <summary>
    /// Приложения: процессы с одним именем - одна строка, внутри - каждый процесс (как Диспетчер задач: у браузера окно есть
    /// только у главного процесса, а его помощники всё равно под ним). Строка - в самой «старшей» группе своих процессов:
    /// есть окно хоть у одного - «Приложения».
    /// </summary>
    public static List<ProcAppGroup> Groups(IEnumerable<ProcRow> rows) =>
        rows.GroupBy(r => r.Name.ToLowerInvariant())
            .Select(g => new ProcAppGroup(g.OrderBy(r => r.Pid).First().Name, g.Min(r => r.Group), g.OrderBy(r => r.Pid).ToList()))
            .ToList();

    /// <summary>Сортировка групп: внутри каждой группы (приложения, фоновые, Windows), устойчиво (равные - по меньшему PID).</summary>
    public static List<ProcAppGroup> SortGroups(IEnumerable<ProcAppGroup> groups, ProcSort by, bool desc)
    {
        Func<ProcAppGroup, IComparable> key = by switch
        {
            ProcSort.Name => g => g.Name.ToLowerInvariant(),
            ProcSort.Pid => g => g.MinPid,
            ProcSort.Cpu => g => g.CpuPercent,
            ProcSort.Memory => g => g.Memory,
            ProcSort.Disk => g => g.DiskBps,
            ProcSort.Threads => g => g.Members.Sum(m => m.S.Threads),
            ProcSort.Gpu => g => g.GpuPercent,
            _ => g => g.Members.Sum(m => m.S.Handles),
        };
        var list = groups.ToList();
        var ordered = desc ? list.OrderBy(g => g.Group).ThenByDescending(key) : list.OrderBy(g => g.Group).ThenBy(key);
        return ordered.ThenBy(g => g.MinPid).ToList();
    }

    /// <summary>Пользователи: каждый сеанс и сумма его процессов; процессы без сеанса из списка не попадают.</summary>
    public static List<UserRow> Users(IEnumerable<ProcRow> rows, IEnumerable<UserSession> sessions)
    {
        var bySession = rows.GroupBy(r => r.S.SessionId).ToDictionary(g => g.Key, g => g.ToList());
        return sessions.GroupBy(s => s.SessionId).Select(g => g.First()).OrderBy(s => s.SessionId).Select(s =>
        {
            var list = bySession.GetValueOrDefault(s.SessionId) ?? new List<ProcRow>();
            return new UserRow(s.SessionId, s.User, s.State, list.Count, Math.Min(100, list.Sum(r => r.CpuPercent)), list.Sum(r => r.S.PrivateBytes), list.Sum(r => r.DiskBps));
        }).ToList();
    }

    /// <summary>Журнал приложений: время ЦП и чтение/запись процессов одного имени с их запуска; больше ЦП - выше.</summary>
    public static List<AppHistoryRow> History(IEnumerable<ProcSample> items) =>
        items.Where(s => s.Pid is not (0 or 4)).GroupBy(s => s.Name.ToLowerInvariant())
            .Select(g => new AppHistoryRow(g.OrderBy(s => s.Pid).First().Name, g.Count(), g.Sum(s => Math.Max(0, s.CpuTime100ns)) / 1e7,
                g.Sum(s => Math.Max(0, s.IoReadBytes)), g.Sum(s => Math.Max(0, s.IoWriteBytes)), g.Min(s => s.StartUtc)))
            .OrderByDescending(r => r.CpuSeconds).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Флаг StartupApproved (Explorer\StartupApproved\Run): нет значения - включён; младший бит первого байта 0 - включён
    /// (02, 06), 1 - выключен (03, 07; дальше время выключения FILETIME).
    /// </summary>
    public static bool StartupEnabled(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    /// <summary>Значение StartupApproved, как пишет Диспетчер задач: 12 байт, у выключенного - время выключения.</summary>
    public static byte[] StartupValue(bool enabled, DateTime utc)
    {
        var b = new byte[12];
        b[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(utc.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    /// <summary>Маска сходства из номеров ЦП (0..63); пустая или вне числа ЦП - 0 (такую не ставим).</summary>
    public static ulong AffinityMask(IEnumerable<int> cpus, int count)
    {
        ulong m = 0;
        foreach (var c in cpus)
        {
            if (c < 0 || c >= Math.Min(64, count)) return 0;
            m |= 1UL << c;
        }
        return m;
    }

    /// <summary>Номера ЦП в маске (не больше числа ЦП).</summary>
    public static List<int> AffinityCpus(ulong mask, int count) =>
        Enumerable.Range(0, Math.Clamp(count, 0, 64)).Where(i => (mask >> i & 1) != 0).ToList();

    /// <summary>Интервал обновления по скорости (секунды; пауза - null).</summary>
    public static double? Interval(RefreshSpeed s) => s switch
    {
        RefreshSpeed.High => 0.5,
        RefreshSpeed.Normal => 1,
        RefreshSpeed.Low => 4,
        _ => null,
    };
}
