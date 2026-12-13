using System.Runtime.InteropServices;

namespace PcInfo.Platform;

/// <summary>Память системы (GlobalMemoryStatusEx): всего и свободно, байт. Не узнать - null.</summary>
public static class MemoryStatus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public static (long Total, long Free)? Read()
    {
        try
        {
            var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref s)) return null;
            return ((long)s.TotalPhys, (long)s.AvailPhys);
        }
        catch
        {
            return null;
        }
    }

    public static long? FreeBytes() => Read()?.Free;
}
