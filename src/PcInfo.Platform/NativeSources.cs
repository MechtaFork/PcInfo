using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using PcInfo.Core.Sources;

namespace PcInfo.Platform;

/// <summary>
/// Видеоадаптеры через DXGI: только у него честная выделенная видеопамять (у
/// Win32_VideoController.AdapterRAM 32 бита - больше 4 ГБ не помещается).
/// </summary>
public sealed unsafe class DxgiSource : IGpuAdapterSource
{
    private static Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    public IReadOnlyList<DxgiAdapter> Adapters()
    {
        var list = new List<DxgiAdapter>();
        if (CreateDXGIFactory1(ref IidFactory1, out var factory) < 0 || factory == IntPtr.Zero) return list;
        try
        {
            var vtbl = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[12];
            for (uint i = 0; i < 64; i++)
            {
                IntPtr adapter;
                var hr = enumAdapters1(factory, i, &adapter);
                if (hr == DxgiErrorNotFound || hr < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var avt = *(IntPtr**)adapter;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)avt[10];
                    var size = Marshal.SizeOf<AdapterDesc1>();
                    var buf = Marshal.AllocHGlobal(size);
                    try
                    {
                        if (getDesc1(adapter, buf) >= 0)
                        {
                            var d = Marshal.PtrToStructure<AdapterDesc1>(buf);
                            list.Add(new DxgiAdapter(d.Description ?? "", d.VendorId, d.DeviceId, (long)d.DedicatedVideoMemory,
                                (long)d.SharedSystemMemory, (d.Flags & 2) != 0));
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return list;
    }
}

/// <summary>Чтение HKLM (только чтение, ключи открываются без прав записи).</summary>
public sealed class RegistrySource : IRegistrySource
{
    public object? GetValue(string path, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path, writable: false);
            return key?.GetValue(name);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> SubKeys(string path)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path, writable: false);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return Array.Empty<string>();
        }
    }
}

/// <summary>Текущие режимы экранов: EnumDisplayDevices + EnumDisplaySettings.</summary>
public sealed class DisplayModeSource : IDisplayModeSource
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice dd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

    private const int AttachedToDesktop = 1, PrimaryDevice = 4, Active = 1;

    public IReadOnlyList<DisplayMode> Current()
    {
        var list = new List<DisplayMode>();
        for (uint i = 0; i < 32; i++)
        {
            var dd = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
            if ((dd.StateFlags & AttachedToDesktop) == 0) continue;
            var dm = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettings(dd.DeviceName, -1, ref dm)) continue;
            string? monitorId = null;
            for (uint j = 0; j < 8; j++)
            {
                var mon = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(dd.DeviceName, j, ref mon, 1)) break;
                if ((mon.StateFlags & Active) != 0) { monitorId = mon.DeviceID; break; }
            }
            list.Add(new DisplayMode(dd.DeviceName, monitorId, dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency,
                (dd.StateFlags & PrimaryDevice) != 0));
        }
        return list;
    }
}

public sealed class PrivilegeSource : IPrivilegeSource
{
    public bool IsAdministrator
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}

/// <summary>Все настоящие источники блока «Железо».</summary>
public static class RealSources
{
    public static HardwareSources Hardware() =>
        new(new WmiSource(), new DxgiSource(), new RegistrySource(), new DisplayModeSource(), new PrivilegeSource());
}
