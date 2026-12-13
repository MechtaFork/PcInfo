using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PcInfo.Core.Tasks;

namespace PcInfo.Platform;

/// <summary>
/// Снимок всех процессов одним вызовом NtQuerySystemInformation(SystemProcessInformation) - как Диспетчер задач, без
/// открытия каждого процесса. Путь к файлу - QueryFullProcessImageName (кешируется по PID и времени запуска).
/// </summary>
public sealed class ProcessSource
{
    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private readonly Dictionary<(int, long), string?> _paths = new();
    private int _size = 1 << 20;

    public ProcSnapshot Take()
    {
        while (true)
        {
            var buf = Marshal.AllocHGlobal(_size);
            try
            {
                var st = NtQuerySystemInformation(5, buf, _size, out var ret);
                if (st == unchecked((int)0xC0000004)) { _size = Math.Max(_size * 2, ret + (1 << 16)); continue; } // мал буфер
                if (st != 0) throw new InvalidOperationException($"NtQuerySystemInformation 0x{st:X8}");
                return new ProcSnapshot(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, Parse(buf, ret), Environment.ProcessorCount);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    private List<ProcSample> Parse(IntPtr buf, int len)
    {
        var list = new List<ProcSample>(400);
        var alive = new HashSet<(int, long)>();
        var off = 0;
        while (off + 256 <= len)
        {
            var p = buf + off;
            var next = Marshal.ReadInt32(p);
            var threads = Marshal.ReadInt32(p, 4);
            var create = Marshal.ReadInt64(p, 32);
            var cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
            var nameLen = (ushort)Marshal.ReadInt16(p, 56);
            var namePtr = Marshal.ReadIntPtr(p, 64);
            var basePrio = Marshal.ReadInt32(p, 72);
            var pid = (int)Marshal.ReadIntPtr(p, 80);
            var ppid = (int)Marshal.ReadIntPtr(p, 88);
            var handles = Marshal.ReadInt32(p, 96);
            var session = Marshal.ReadInt32(p, 100);
            var ws = Marshal.ReadInt64(p, 144);
            var priv = Marshal.ReadInt64(p, 8); // частный рабочий набор - как «Память» в Диспетчере задач
            var read = Marshal.ReadInt64(p, 232);
            var write = Marshal.ReadInt64(p, 240);
            var name = pid == 0 ? "System Idle Process" : namePtr != IntPtr.Zero && nameLen > 0 ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : "?";
            var start = create > 0 ? DateTime.FromFileTimeUtc(create) : DateTime.MinValue;
            alive.Add((pid, create));
            list.Add(new ProcSample(pid, ppid, name, PathOf(pid, create), cpu, priv, ws, read, write, threads, handles, session, basePrio, start));
            if (next <= 0) break;
            off += next;
        }
        foreach (var k in _paths.Keys.Where(k => !alive.Contains(k)).ToList()) _paths.Remove(k); // кеш не растёт
        return list;
    }

    private string? PathOf(int pid, long create)
    {
        if (pid is 0 or 4) return null;
        if (_paths.TryGetValue((pid, create), out var cached)) return cached;
        string? path = null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                var size = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString(0, size);
            }
            finally { CloseHandle(h); }
        }
        _paths[(pid, create)] = path;
        return path;
    }
}

/// <summary>Действия над процессом через System.Diagnostics.Process: только по указанному PID.</summary>
public sealed class ProcessControl : IProcessControl
{
    public void Kill(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill(entireProcessTree: false);
        p.WaitForExit(5000);
    }

    public ProcPriority GetPriority(int pid)
    {
        using var p = Process.GetProcessById(pid);
        return (ProcPriority)(int)p.PriorityClass;
    }

    public void SetPriority(int pid, ProcPriority prio)
    {
        using var p = Process.GetProcessById(pid);
        p.PriorityClass = (ProcessPriorityClass)(int)prio;
    }

    public ulong GetAffinity(int pid)
    {
        using var p = Process.GetProcessById(pid);
        return (ulong)p.ProcessorAffinity;
    }

    public void SetAffinity(int pid, ulong mask)
    {
        using var p = Process.GetProcessById(pid);
        p.ProcessorAffinity = (IntPtr)(long)mask;
    }
}
