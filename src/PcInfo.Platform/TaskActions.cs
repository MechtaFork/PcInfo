using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PcInfo.Core.Tasks;

namespace PcInfo.Platform;

/// <summary>
/// Действия диспетчера задач, только по выбору человека: режим эффективности (EcoQoS + приоритет «низкий», как в
/// Диспетчере задач), автозагрузка (флаг StartupApproved, сама запись не удаляется), службы (sc.exe через UAC), открыть
/// расположение, свойства файла, поиск в интернете, дамп (MiniDumpWriteDump), перезапуск Проводника, новая задача.
/// Отказ в доступе - UnauthorizedAccessException (окно предложит повторить от администратора).
/// </summary>
public sealed class TaskActions(string exePath) : ITaskActions
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr h, int cls, ref PowerThrottling info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr process, int pid, Microsoft.Win32.SafeHandles.SafeFileHandle file, int type, IntPtr e, IntPtr u, IntPtr c);

    private static UnauthorizedAccessException Denied(string what) => new($"{what}: отказано в доступе");

    private static IntPtr Open(int pid, uint access)
    {
        var h = OpenProcess(access, false, pid);
        if (h == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == 5) throw Denied("OpenProcess");
            throw new Win32Exception(err);
        }
        return h;
    }

    public void SetEfficiency(int pid, bool on)
    {
        var h = Open(pid, 0x0200 | 0x1000); // PROCESS_SET_INFORMATION | QUERY_LIMITED
        try
        {
            var t = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u }; // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
            if (!SetProcessInformation(h, 4, ref t, Marshal.SizeOf<PowerThrottling>())) throw Marshal.GetLastWin32Error() == 5 ? Denied("EcoQoS") : new Win32Exception();
        }
        finally { CloseHandle(h); }
        using var p = Process.GetProcessById(pid);
        p.PriorityClass = on ? ProcessPriorityClass.Idle : ProcessPriorityClass.Normal;
    }

    public void SetStartup(StartupItem item, bool enabled)
    {
        if (TaskSource.Location(item.Scope) is not { } loc) return;
        var value = item.Scope is StartupScope.UserFolder or StartupScope.CommonFolder ? Path.GetFileName(item.Command) : item.Name;
        try
        {
            using var k = loc.Hive.CreateSubKey(loc.Approved, true);
            k.SetValue(value, TaskMath.StartupValue(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { throw Denied("StartupApproved"); }
    }

    public void StartService(string name) => Sc("start", name);

    public void StopService(string name) => Sc("stop", name);

    private static void Sc(string verb, string name)
    {
        // службы меняются только от администратора: sc.exe через UAC, окно подтверждения видит человек
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", $"{verb} \"{name}\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new OperationCanceledException(); } // нажали «Нет» в UAC
    }

    public void OpenLocation(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();

    public void Properties(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "properties" })?.Dispose();

    public void SearchOnline(string name) =>
        Process.Start(new ProcessStartInfo("https://www.bing.com/search?q=" + Uri.EscapeDataString(name)) { UseShellExecute = true })?.Dispose();

    public string Dump(int pid, string folder)
    {
        using var p = Process.GetProcessById(pid);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{p.ProcessName}-{pid}-{DateTime.Now:yyyyMMdd-HHmmss}.dmp");
        var h = Open(pid, 0x0400 | 0x0010); // QUERY_INFORMATION | VM_READ
        try
        {
            using var fs = File.Create(file);
            // MiniDumpWithFullMemory | HandleData | ThreadInfo | UnloadedModules - как «Создать файл дампа»
            if (!MiniDumpWriteDump(h, pid, fs.SafeFileHandle, 0x2 | 0x4 | 0x1000 | 0x20, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                fs.Close();
                File.Delete(file); // свой недописанный файл
                throw err == 5 ? Denied("MiniDumpWriteDump") : new Win32Exception(err);
            }
        }
        finally { CloseHandle(h); }
        return file;
    }

    public void RestartExplorer()
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p)
                if (p.SessionId == session) { p.Kill(); p.WaitForExit(5000); }
        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
    }

    public void Run(string command, bool admin)
    {
        var file = StartupPath.FileOf(command) ?? command;
        var args = command.Trim().StartsWith('"') ? command.Trim()[(file.Length + 2)..].Trim() : command.Trim().Length > file.Length ? command.Trim()[file.Length..].Trim() : "";
        try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, Verb = admin ? "runas" : "" })?.Dispose(); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new OperationCanceledException(); }
    }

    public bool Elevate(string verb, string arg)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exePath, $"--task {verb} \"{arg}\"") { UseShellExecute = true, Verb = "runas" });
            p?.WaitForExit(20000);
            return p is null || p.ExitCode == 0;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return false; }
    }

    /// <summary>
    /// Выполнить действие в процессе, запущенном через UAC (PcInfo.exe --task verb arg). Код 0 - сделано, 1 - ошибка,
    /// 2 - неизвестное действие. Только действия диспетчера задач, ничего другого этот ключ не умеет.
    /// </summary>
    public static int RunElevated(string verb, string arg)
    {
        try
        {
            var control = new ProcessControl();
            var parts = arg.Split(' ', 2);
            switch (verb)
            {
                case "kill": control.Kill(int.Parse(arg)); return 0;
                case "priority": control.SetPriority(int.Parse(parts[0]), Enum.Parse<ProcPriority>(parts[1])); return 0;
                case "affinity": control.SetAffinity(int.Parse(parts[0]), ulong.Parse(parts[1])); return 0;
                case "efficiency": new TaskActions("").SetEfficiency(int.Parse(parts[0]), parts[1] == "1"); return 0;
                case "dump": new TaskActions("").Dump(int.Parse(parts[0]), parts[1]); return 0;
                case "startup":
                    var p = arg.Split('|');
                    new TaskActions("").SetStartup(new StartupItem(p[1], p[2], Enum.Parse<StartupScope>(p[0]), true, null, null), p[3] == "1");
                    return 0;
                default: return 2;
            }
        }
        catch { return 1; }
    }
}
