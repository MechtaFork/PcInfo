using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PcInfo.Core.Tasks;

namespace PcInfo.Platform;

/// <summary>
/// Диспетчер задач без прав администратора: снимок процессов (ProcessSource), пользователь, командная строка и разрядность
/// (кеш по PID и времени запуска), окна верхнего уровня, автозагрузка (Run и папки, флаг StartupApproved), службы
/// (EnumServicesStatusEx + тип запуска из реестра), сеансы (WTS), движки видеокарты (счётчики «GPU Engine»).
/// Только чтение; менять - TaskActions.
/// </summary>
public sealed class TaskSource : ITaskSource, IDisposable
{
    private readonly ProcessSource _procs = new();
    private readonly Dictionary<(int, DateTime), ProcExtra> _extra = new();
    private const string EnginePath = @"\GPU Engine(*)\Utilization Percentage";
    private Pdh? _gpu;

    public ProcSnapshot Take()
    {
        var snap = _procs.Take();
        var alive = snap.Items.Select(s => (s.Pid, s.StartUtc)).ToHashSet();
        foreach (var k in _extra.Keys.Where(k => !alive.Contains(k)).ToList()) _extra.Remove(k); // кеш не растёт
        return snap;
    }

    public ProcExtra Extra(ProcSample s)
    {
        if (s.Pid is 0 or 4) return ProcExtra.None with { User = "SYSTEM", Arch = Environment.Is64BitOperatingSystem ? "x64" : "x86" };
        if (_extra.TryGetValue((s.Pid, s.StartUtc), out var e)) return e;
        e = ProcExtra.None;
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, s.Pid);
        if (h != IntPtr.Zero)
        {
            try { e = new ProcExtra(UserOf(h), CommandLineOf(h), ArchOf(h)); }
            catch { /* процесс ушёл или закрыт - без подробностей */ }
            finally { Native.CloseHandle(h); }
        }
        _extra[(s.Pid, s.StartUtc)] = e;
        return e;
    }

    private static string? UserOf(IntPtr h)
    {
        if (!Native.OpenProcessToken(h, 0x0008, out var tok)) return null;
        try
        {
            Native.GetTokenInformation(tok, 1, IntPtr.Zero, 0, out var len);
            if (len <= 0) return null;
            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!Native.GetTokenInformation(tok, 1, buf, len, out _)) return null;
                var sid = Marshal.ReadIntPtr(buf);
                var name = new StringBuilder(256);
                var dom = new StringBuilder(256);
                int n = name.Capacity, d = dom.Capacity;
                return Native.LookupAccountSid(null, sid, name, ref n, dom, ref d, out _) ? name.ToString() : null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { Native.CloseHandle(tok); }
    }

    private static string? CommandLineOf(IntPtr h)
    {
        var size = 4096;
        for (var tries = 0; tries < 3; tries++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var st = Native.NtQueryInformationProcess(h, 60, buf, size, out var ret); // ProcessCommandLineInformation
                if (st == unchecked((int)0xC0000004) && ret > size) { size = ret; continue; }
                if (st != 0) return null;
                var len = (ushort)Marshal.ReadInt16(buf);
                var ptr = Marshal.ReadIntPtr(buf, IntPtr.Size);
                return len == 0 || ptr == IntPtr.Zero ? null : Marshal.PtrToStringUni(ptr, len / 2);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return null;
    }

    private static string? ArchOf(IntPtr h)
    {
        try
        {
            if (!Native.IsWow64Process2(h, out var proc, out var native)) return null;
            var m = proc == 0 ? native : proc;
            return m switch { 0x8664 => "x64", 0x14c => "x86", 0xAA64 => "ARM64", 0x1c4 => "ARM", _ => $"0x{m:X}" };
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public IReadOnlySet<int> WindowPids()
    {
        var set = new HashSet<int>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, 4) != IntPtr.Zero || Native.GetWindowTextLength(hwnd) == 0) return true;
            if (Native.DwmGetWindowAttribute(hwnd, 14, out var cloaked, 4) == 0 && cloaked != 0) return true; // спрятанные окна UWP
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            set.Add((int)pid);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    // ---- Автозагрузка ----

    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static (RegistryKey Hive, string Key, string Approved)? Location(StartupScope s) => s switch
    {
        StartupScope.UserRun => (Registry.CurrentUser, RunKey, ApprovedKey + "Run"),
        StartupScope.MachineRun => (Registry.LocalMachine, RunKey, ApprovedKey + "Run"),
        StartupScope.MachineRun32 => (Registry.LocalMachine, Run32Key, ApprovedKey + "Run32"),
        StartupScope.UserFolder => (Registry.CurrentUser, "", ApprovedKey + "StartupFolder"),
        StartupScope.CommonFolder => (Registry.LocalMachine, "", ApprovedKey + "StartupFolder"),
        _ => null,
    };

    public IReadOnlyList<StartupItem> Startup()
    {
        var list = new List<StartupItem>();
        foreach (var scope in new[] { StartupScope.UserRun, StartupScope.MachineRun, StartupScope.MachineRun32 })
        {
            var (hive, key, appr) = Location(scope)!.Value;
            try
            {
                using var k = hive.OpenSubKey(key);
                using var a = hive.OpenSubKey(appr);
                if (k is null) continue;
                foreach (var name in k.GetValueNames())
                {
                    if (name.Length == 0 || k.GetValue(name) is not string cmd) continue;
                    var path = StartupPath.FileOf(cmd);
                    list.Add(new StartupItem(name, cmd, scope, TaskMath.StartupEnabled(a?.GetValue(name) as byte[]), Publisher(path), path));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { /* ключ закрыт - без него */ }
        }
        foreach (var (scope, folder) in new[] { (StartupScope.UserFolder, Environment.SpecialFolder.Startup), (StartupScope.CommonFolder, Environment.SpecialFolder.CommonStartup) })
        {
            var (hive, _, appr) = Location(scope)!.Value;
            try
            {
                var dir = Environment.GetFolderPath(folder);
                if (!Directory.Exists(dir)) continue;
                using var a = hive.OpenSubKey(appr);
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var name = Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new StartupItem(Path.GetFileNameWithoutExtension(f), f, scope, TaskMath.StartupEnabled(a?.GetValue(name) as byte[]), Publisher(f), f));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { /* папка закрыта */ }
        }
        return list;
    }

    private static string? Publisher(string? path)
    {
        try { return path is not null && File.Exists(path) && !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() is { Length: > 0 } c ? c : null : null; }
        catch { return null; }
    }

    // ---- Службы ----

    public IReadOnlyList<ServiceItem> Services()
    {
        var list = new List<ServiceItem>();
        var scm = Native.OpenSCManager(null, null, 0x0004); // SC_MANAGER_ENUMERATE_SERVICE
        if (scm == IntPtr.Zero) return list;
        try
        {
            uint resume = 0;
            Native.EnumServicesStatusEx(scm, 0, 0x30, 3, IntPtr.Zero, 0, out var need, out _, ref resume, null);
            if (need == 0) return list;
            var buf = Marshal.AllocHGlobal((int)need + 4096);
            try
            {
                resume = 0;
                if (!Native.EnumServicesStatusEx(scm, 0, 0x30, 3, buf, need + 4096, out _, out var count, ref resume, null)) return list;
                var item = 2 * IntPtr.Size + 36; // ENUM_SERVICE_STATUS_PROCESSW: 2 указателя + SERVICE_STATUS_PROCESS (9 DWORD)
                if (item % IntPtr.Size != 0) item += IntPtr.Size - item % IntPtr.Size;
                using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                for (var i = 0; i < count; i++)
                {
                    var p = buf + i * item;
                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "";
                    var disp = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, IntPtr.Size)) ?? name;
                    var st = Marshal.ReadInt32(p, 2 * IntPtr.Size + 4);
                    var pid = Marshal.ReadInt32(p, 2 * IntPtr.Size + 28);
                    ServiceStart start = ServiceStart.Unknown;
                    string? group = null;
                    try
                    {
                        using var k = svc?.OpenSubKey(name);
                        if (k?.GetValue("Start") is int s) start = s is >= 0 and <= 4 ? (ServiceStart)s : ServiceStart.Unknown;
                        if (k?.GetValue("ImagePath") as string is { } img) group = StartupPath.SvchostGroup(img);
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                    list.Add(new ServiceItem(name, disp, st is >= 1 and <= 7 ? (ServiceState)(st - 1) : ServiceState.Unknown, start, pid, group));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { Native.CloseServiceHandle(scm); }
        return list;
    }

    // ---- Сеансы ----

    public IReadOnlyList<UserSession> Sessions()
    {
        var list = new List<UserSession>();
        try
        {
            if (!Native.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buf, out var count)) return list;
            try
            {
                var size = Marshal.SizeOf<Native.WtsSessionInfo>();
                for (var i = 0; i < count; i++)
                {
                    var s = Marshal.PtrToStructure<Native.WtsSessionInfo>(buf + i * size);
                    if (!Native.WTSQuerySessionInformation(IntPtr.Zero, s.SessionId, 5, out var ub, out _)) continue; // WTSUserName
                    var user = Marshal.PtrToStringUni(ub) ?? "";
                    Native.WTSFreeMemory(ub);
                    if (user.Length == 0) continue;
                    list.Add(new UserSession(s.SessionId, user, s.State switch { 0 => "Active", 1 => "Connected", 4 => "Disconnected", _ => "Other" }));
                }
            }
            finally { Native.WTSFreeMemory(buf); }
        }
        catch (DllNotFoundException) { }
        return list;
    }

    // ---- Видеокарта ----

    public IReadOnlyList<GpuEngineSample> GpuEngines()
    {
        try
        {
            _gpu ??= new Pdh(EnginePath);
            if (!_gpu.Collect()) return Array.Empty<GpuEngineSample>();
            return _gpu.Values(EnginePath).Select(kv => TaskMath.ParseEngine(kv.Key, kv.Value)).Where(e => e is not null).Select(e => e!).ToList();
        }
        catch { return Array.Empty<GpuEngineSample>(); }
    }

    public void Dispose()
    {
        _gpu?.Dispose();
        _gpu = null;
    }
}

/// <summary>Разбор строк автозагрузки и служб (чистые функции, законы).</summary>
public static class StartupPath
{
    /// <summary>Файл программы из команды: «"C:\a b\x.exe" -arg» -> C:\a b\x.exe; «C:\x.exe -arg» -> C:\x.exe; переменные окружения раскрыты.</summary>
    public static string? FileOf(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return null;
        var c = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        var i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (i > 0) return c[..(i + 4)];
        var sp = c.IndexOf(' ');
        return sp > 0 ? c[..sp] : c;
    }

    /// <summary>Группа svchost из ImagePath («svchost.exe -k netsvcs -p» -> netsvcs).</summary>
    public static string? SvchostGroup(string? imagePath)
    {
        if (imagePath is null) return null;
        var i = imagePath.IndexOf(" -k ", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = imagePath[(i + 4)..].Trim();
        var sp = rest.IndexOf(' ');
        var g = (sp > 0 ? rest[..sp] : rest).Trim('"');
        return g.Length == 0 ? null : g;
    }
}

internal static class Native
{
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool IsWow64Process2(IntPtr h, out ushort process, out ushort native);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int ret);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool LookupAccountSid(string? system, IntPtr sid, StringBuilder name, ref int nameLen, StringBuilder domain, ref int domLen, out int use);

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);

    public delegate bool EnumProc(IntPtr hwnd, IntPtr lp);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumProc cb, IntPtr lp);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    public static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr OpenSCManager(string? machine, string? db, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool EnumServicesStatusEx(IntPtr scm, int level, uint type, uint state, IntPtr buf, uint size, out uint need, out uint count, ref uint resume, string? group);

    [DllImport("advapi32.dll")]
    public static extern bool CloseServiceHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WtsSessionInfo
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr info, out int count);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr buf, out int bytes);

    [DllImport("wtsapi32.dll")]
    public static extern void WTSFreeMemory(IntPtr mem);
}
