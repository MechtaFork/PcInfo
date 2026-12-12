namespace PcInfo.Core.Tasks;

/// <summary>
/// Сырой снимок процесса (этап 12): PID, родитель, имя, путь, время ЦП (100 нс), память (частный рабочий набор), чтение и
/// запись (байт с запуска), потоки, дескрипторы, сеанс, приоритет. Источник - PcInfo.Platform (NtQuerySystemInformation),
/// в законах - свои ряды.
/// </summary>
public sealed record ProcSample(int Pid, int ParentPid, string Name, string? Path, long CpuTime100ns, long PrivateBytes, long WorkingSet,
    long IoReadBytes, long IoWriteBytes, int Threads, int Handles, int SessionId, int BasePriority, DateTime StartUtc);

/// <summary>Снимок всех процессов в момент времени (секунды по монотонным часам).</summary>
public sealed record ProcSnapshot(double Time, IReadOnlyList<ProcSample> Items, int LogicalCpus);

/// <summary>Строка таблицы процессов: снимок + скорости за интервал (ЦП %, диск Б/с).</summary>
public sealed record ProcRow(ProcSample S, double CpuPercent, double DiskBps, ProcGroup Group, double GpuPercent = 0, string? GpuEngine = null)
{
    public int Pid => S.Pid;
    public string Name => S.Name;
}

/// <summary>Группа как в Диспетчере задач: приложения (есть окно), фоновые, процессы Windows.</summary>
public enum ProcGroup { App, Background, Windows }

/// <summary>Колонка сортировки.</summary>
public enum ProcSort { Name, Pid, Cpu, Memory, Disk, Threads, Handles, Gpu }

/// <summary>Приоритет как в Диспетчере задач (значения - классы приоритета Windows).</summary>
public enum ProcPriority { Idle = 0x40, BelowNormal = 0x4000, Normal = 0x20, AboveNormal = 0x8000, High = 0x80, Realtime = 0x100 }

/// <summary>Управление процессами (Platform): снять задачу, дерево, приоритет, сходство. Ошибка доступа - исключение.</summary>
public interface IProcessControl
{
    void Kill(int pid);
    ProcPriority GetPriority(int pid);
    void SetPriority(int pid, ProcPriority p);
    ulong GetAffinity(int pid);
    void SetAffinity(int pid, ulong mask);
}

/// <summary>
/// Расчёты таблицы процессов: ЦП % по двум снимкам (время ЦП / (интервал × логических ядер)), диск Б/с, группы,
/// устойчивая сортировка, дерево потомков для «завершить дерево», системные процессы с предупреждением.
/// </summary>
public static class ProcessMath
{
    /// <summary>Процессы, снятие которых роняет Windows (предупреждение как в Диспетчере задач).</summary>
    public static readonly IReadOnlySet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "csrss", "wininit", "winlogon", "lsass", "smss", "services", "System", "Registry", "svchost", "dwm", "fontdrvhost", "Memory Compression", "Secure System", "LsaIso",
    };

    public static bool IsCritical(ProcSample s) => s.Pid is 0 or 4 || Critical.Contains(StripExe(s.Name));

    private static string StripExe(string n) => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;

    /// <summary>Строки по двум снимкам; процесс, которого не было в прошлом (или PID переиспользован), - 0 %.</summary>
    public static List<ProcRow> Rows(ProcSnapshot? prev, ProcSnapshot cur, Func<int, bool> hasWindow)
    {
        var old = prev?.Items.ToDictionary(p => p.Pid) ?? new Dictionary<int, ProcSample>();
        var dt = prev is null ? 0 : cur.Time - prev.Time;
        var cpus = Math.Max(1, cur.LogicalCpus);
        var rows = new List<ProcRow>(cur.Items.Count);
        foreach (var s in cur.Items)
        {
            double cpu = 0, disk = 0;
            if (dt > 0 && old.TryGetValue(s.Pid, out var o) && o.StartUtc == s.StartUtc)
            {
                cpu = Math.Clamp((s.CpuTime100ns - o.CpuTime100ns) / 1e7 / (dt * cpus) * 100, 0, 100);
                disk = Math.Max(0, (s.IoReadBytes + s.IoWriteBytes - o.IoReadBytes - o.IoWriteBytes) / dt);
            }
            rows.Add(new ProcRow(s, cpu, disk, GroupOf(s, hasWindow)));
        }
        return rows;
    }

    public static ProcGroup GroupOf(ProcSample s, Func<int, bool> hasWindow)
    {
        if (s.SessionId == 0 || IsCritical(s) || (s.Path is { } p && p.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase) && !hasWindow(s.Pid)))
            return ProcGroup.Windows;
        return hasWindow(s.Pid) ? ProcGroup.App : ProcGroup.Background;
    }

    /// <summary>Устойчивая сортировка: равные по ключу остаются в порядке PID (не прыгают при обновлении).</summary>
    public static List<ProcRow> Sort(IEnumerable<ProcRow> rows, ProcSort by, bool desc)
    {
        Func<ProcRow, IComparable> key = by switch
        {
            ProcSort.Name => r => r.Name.ToLowerInvariant(),
            ProcSort.Pid => r => r.Pid,
            ProcSort.Cpu => r => r.CpuPercent,
            ProcSort.Memory => r => r.S.PrivateBytes,
            ProcSort.Disk => r => r.DiskBps,
            ProcSort.Threads => r => r.S.Threads,
            ProcSort.Gpu => r => r.GpuPercent,
            _ => r => r.S.Handles,
        };
        var ordered = desc ? rows.OrderByDescending(key) : rows.OrderBy(key);
        return ordered.ThenBy(r => r.Pid).ToList();
    }

    /// <summary>Потомки процесса (для «завершить дерево»): по родителю, без петель (PID переиспользуется - время запуска).</summary>
    public static List<int> Tree(IReadOnlyList<ProcSample> items, int pid)
    {
        var byPid = items.ToDictionary(p => p.Pid);
        var kids = items.GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.ToList());
        var res = new List<int>();
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(pid);
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            if (!seen.Add(p)) continue;
            res.Add(p);
            if (!kids.TryGetValue(p, out var list) || !byPid.TryGetValue(p, out var parent)) continue;
            foreach (var k in list)
                if (k.Pid != p && k.StartUtc >= parent.StartUtc) stack.Push(k.Pid); // ребёнок не старше родителя - иначе PID чужой
        }
        res.Reverse(); // сначала дети, потом родитель
        return res;
    }

    /// <summary>Поиск по списку: имя, PID или путь (без регистра).</summary>
    public static bool Matches(ProcRow r, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        return r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Pid.ToString() == q || (r.S.Path?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
