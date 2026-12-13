using PcInfo.Core.Demo;
using PcInfo.Core.Tasks;

namespace PcInfo.Tests.Support;

/// <summary>Управление процессами в законах: ничего настоящего не трогает, записывает вызовы; можно «отказать в доступе».</summary>
internal sealed class FakeProcessControl : IProcessControl
{
    public DemoTaskSource? Source { get; set; }
    public List<string> Calls { get; } = new();
    public HashSet<int> Denied { get; } = new();
    public Dictionary<int, ProcPriority> Priorities { get; } = new();
    public Dictionary<int, ulong> Affinity { get; } = new();

    private void Check(int pid)
    {
        if (Denied.Contains(pid)) throw new UnauthorizedAccessException("denied " + pid);
    }

    public void Kill(int pid)
    {
        Check(pid);
        Calls.Add("kill " + pid);
        Source?.Gone.Add(pid);
    }

    public ProcPriority GetPriority(int pid) => Priorities.GetValueOrDefault(pid, ProcPriority.Normal);

    public void SetPriority(int pid, ProcPriority p)
    {
        Check(pid);
        Calls.Add($"priority {pid} {p}");
        Priorities[pid] = p;
    }

    public ulong GetAffinity(int pid) => Affinity.GetValueOrDefault(pid, 0xFFFFUL);

    public void SetAffinity(int pid, ulong mask)
    {
        Check(pid);
        Calls.Add($"affinity {pid} {mask}");
        Affinity[pid] = mask;
    }
}

/// <summary>Остальные действия диспетчера задач в законах: запись вызовов; Deny - отказ в доступе; ElevateResult - ответ UAC.</summary>
internal sealed class FakeTaskActions : ITaskActions
{
    public List<string> Calls { get; } = new();
    public bool Deny { get; set; }
    public bool ElevateResult { get; set; } = true;

    private void Do(string call)
    {
        if (Deny) throw new UnauthorizedAccessException(call);
        Calls.Add(call);
    }

    public void SetEfficiency(int pid, bool on) => Do($"efficiency {pid} {on}");
    public void SetStartup(StartupItem item, bool enabled) => Do($"startup {item.Name} {enabled}");
    public void StartService(string name) => Do("start " + name);
    public void StopService(string name) => Do("stop " + name);
    public void OpenLocation(string path) => Do("open " + path);
    public void Properties(string path) => Do("props " + path);
    public void SearchOnline(string name) => Do("search " + name);
    public string Dump(int pid, string folder) { Do($"dump {pid}"); return Path.Combine(folder, $"p-{pid}.dmp"); }
    public void RestartExplorer() => Do("explorer");
    public void Run(string command, bool admin) => Do($"run {command} {admin}");

    public bool Elevate(string verb, string arg)
    {
        Calls.Add($"elevate {verb} {arg}");
        return ElevateResult;
    }
}

/// <summary>Очистка истории папок в законах: запись вызовов по порядку (копия должна быть раньше удаления), реестр не трогает.</summary>
internal sealed class FakeBagCleaner : PcInfo.Core.ShellBags.IBagCleaner
{
    public List<string> Calls { get; } = new();
    public bool FailBackup { get; set; }

    public string Backup(string keyPath, string file)
    {
        if (FailBackup) throw new IOException("disk full");
        Calls.Add("backup " + keyPath);
        return file;
    }

    public void Remove(string parentKey, string valueName) => Calls.Add($"remove {parentKey} {valueName}");
}
