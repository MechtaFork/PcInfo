using System.Runtime.InteropServices;
using System.Text;
using PcInfo.Core.Ports;

namespace PcInfo.Platform;

/// <summary>Таблицы IP Helper как есть (разбор - в PcInfo.Core.Ports.IpTables). Только чтение.</summary>
public sealed class IpHelperPortSource : IPortSource
{
    private const int AfInet = 2, AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3, TcpTableOwnerPidAll = 5, UdpTableOwnerPid = 1;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    public byte[]? TcpTable(bool ipv6, bool listenersOnly) =>
        Fetch((IntPtr p, ref int s) => GetExtendedTcpTable(p, ref s, true, ipv6 ? AfInet6 : AfInet,
            listenersOnly ? TcpTableOwnerPidListener : TcpTableOwnerPidAll, 0));

    public byte[]? UdpTable(bool ipv6) =>
        Fetch((IntPtr p, ref int s) => GetExtendedUdpTable(p, ref s, true, ipv6 ? AfInet6 : AfInet, UdpTableOwnerPid, 0));

    private delegate uint Call(IntPtr buffer, ref int size);

    /// <summary>Таблица растёт между вызовами - до пяти попыток с новым размером.</summary>
    private static byte[]? Fetch(Call call)
    {
        var size = 0;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var r = call(IntPtr.Zero, ref size);
            if (r != ErrorInsufficientBuffer && r != 0) return null;
            size += 4096;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var s = size;
                r = call(buf, ref s);
                if (r == 0)
                {
                    var data = new byte[s];
                    Marshal.Copy(buf, data, 0, s);
                    return data;
                }
                if (r != ErrorInsufficientBuffer) return null;
                size = s;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return null;
    }
}

/// <summary>Имя и путь программы по PID. Без прав - имя без пути; процесс завершился - null.</summary>
public sealed class ProcessInfoSource : IProcessInfoSource
{
    private const uint QueryLimited = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    public ProcessInfo? Get(int pid)
    {
        string name;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        return new ProcessInfo(name, ImagePath(pid));
    }

    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }
}
