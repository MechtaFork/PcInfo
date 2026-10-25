using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PcInfo.Core.Ports;

namespace PcInfo.Platform;

/// <summary>
/// Устройства и их родители через Configuration Manager (cfgmgr32), скорость и питание
/// USB - запросами к хабам (как USBView из Windows SDK). Только чтение: ничего не
/// отключается и не переподключается. Сбой любого запроса - поле пустое, не исключение.
/// </summary>
public sealed class UsbSource : IUsbSource
{
    public IReadOnlyList<DeviceNode> Devices()
    {
        var ids = DeviceIds();
        var nodes = new List<DeviceNode>(ids.Count);
        var byDriverKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (CM_Locate_DevNode(out var inst, id, 0) != 0) continue;
            string? parent = null;
            if (CM_Get_Parent(out var p, inst, 0) == 0) parent = DeviceId(p);
            var name = Prop(inst, CmDrpFriendlyName) ?? Prop(inst, CmDrpDeviceDesc) ?? id;
            int? problem = null;
            if (CM_Get_DevNode_Status(out var status, out var prob, inst, 0) == 0 && (status & DnHasProblem) != 0) problem = (int)prob;
            var driver = Prop(inst, CmDrpDriver);
            if (driver is not null) byDriverKey[driver] = nodes.Count;
            nodes.Add(new DeviceNode(id, parent, name, Prop(inst, CmDrpClass), problem, true, null, null, Prop(inst, CmDrpMfg)));
        }

        foreach (var (driverKey, speed, power) in HubPorts())
        {
            if (!byDriverKey.TryGetValue(driverKey, out var i)) continue;
            nodes[i] = nodes[i] with { Speed = speed, MaxPowerMa = power };
        }
        return nodes;
    }

    // ---------- Configuration Manager ----------

    private const int CmGetIdListFilterPresent = 0x100;
    private const int CmDrpDeviceDesc = 0x01, CmDrpClass = 0x08, CmDrpDriver = 0x0A, CmDrpMfg = 0x0C, CmDrpFriendlyName = 0x0D;
    private const uint DnHasProblem = 0x400;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out int len, string? filter, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string? filter, char[] buffer, int len, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out uint inst, string id, int flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint inst, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID(uint inst, char[] buffer, int len, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_Property(uint inst, int prop, out int type, byte[]? buffer, ref int len, int flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint inst, int flags);

    private static List<string> DeviceIds()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_ID_List_Size(out var len, null, CmGetIdListFilterPresent) != 0 || len <= 0) return new();
            var buf = new char[len];
            if (CM_Get_Device_ID_List(null, buf, len, CmGetIdListFilterPresent) != 0) continue;
            return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return new();
    }

    private static string? DeviceId(uint inst)
    {
        var buf = new char[512];
        return CM_Get_Device_ID(inst, buf, buf.Length, 0) == 0 ? new string(buf).TrimEnd('\0') : null;
    }

    private static string? Prop(uint inst, int prop)
    {
        var len = 0;
        CM_Get_DevNode_Registry_Property(inst, prop, out _, null, ref len, 0);
        if (len <= 0 || len > 65536) return null;
        var buf = new byte[len];
        if (CM_Get_DevNode_Registry_Property(inst, prop, out _, buf, ref len, 0) != 0) return null;
        var s = Encoding.Unicode.GetString(buf, 0, len).Split('\0')[0].Trim();
        return s.Length == 0 ? null : s;
    }

    // ---------- Хабы: скорость и питание по портам ----------

    private static readonly Guid HubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    private const int DigcfPresent = 0x2, DigcfDeviceInterface = 0x10;
    private const uint IoctlNodeInfo = 0x220408, IoctlConnInfoEx = 0x220448, IoctlConnInfoExV2 = 0x22045C,
        IoctlDriverKey = 0x220420, IoctlDescriptor = 0x220410;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, int index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, IntPtr devInfo);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    private static List<string> HubPaths()
    {
        var paths = new List<string>();
        var guid = HubInterface;
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
        try
        {
            for (var i = 0; i < 256; i++)
            {
                var data = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) break;
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 0 || required > 4096) continue;
                var mem = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6); // cbSize SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, mem, required, out _, IntPtr.Zero))
                        paths.Add(Marshal.PtrToStringUni(mem + 4) ?? "");
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths.Where(p => p.Length > 0).ToList();
    }

    private static IEnumerable<(string DriverKey, UsbSpeed? Speed, int? PowerMa)> HubPorts()
    {
        var result = new List<(string, UsbSpeed?, int?)>();
        foreach (var path in HubPaths())
        {
            try
            {
                // Доступ GENERIC_WRITE с общим чтением/записью - как USBView; хаб не захватывается.
                using var h = CreateFile(path, 0x40000000, 0x3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                var info = new byte[128];
                if (!DeviceIoControl(h, IoctlNodeInfo, info, info.Length, info, info.Length, out _, IntPtr.Zero)) continue;
                int ports = info[6];
                for (var port = 1; port <= ports && port <= 64; port++)
                {
                    var conn = new byte[512];
                    BitConverter.GetBytes(port).CopyTo(conn, 0);
                    if (!DeviceIoControl(h, IoctlConnInfoEx, conn, conn.Length, conn, conn.Length, out _, IntPtr.Zero)) continue;
                    if (BitConverter.ToInt32(conn, 31) != 1) continue; // DeviceConnected
                    var key = DriverKey(h, port);
                    if (key is null) continue;
                    UsbSpeed? speed = conn[23] switch
                    {
                        0 => UsbSpeed.Low,
                        1 => UsbSpeed.Full,
                        2 => UsbSpeed.High,
                        3 => UsbSpeed.Super,
                        _ => null,
                    };
                    var v2 = new byte[16];
                    BitConverter.GetBytes(port).CopyTo(v2, 0);
                    BitConverter.GetBytes(16).CopyTo(v2, 4);
                    BitConverter.GetBytes(7).CopyTo(v2, 8);
                    if (DeviceIoControl(h, IoctlConnInfoExV2, v2, v2.Length, v2, v2.Length, out _, IntPtr.Zero))
                    {
                        var flags = BitConverter.ToInt32(v2, 12);
                        if ((flags & 4) != 0) speed = UsbSpeed.SuperPlus;
                        else if ((flags & 1) != 0) speed = UsbSpeed.Super;
                    }
                    result.Add((key, speed, MaxPower(h, port, speed)));
                }
            }
            catch { /* хаб, который не ответил, просто без скорости */ }
        }
        return result;
    }

    private static string? DriverKey(SafeFileHandle h, int port)
    {
        var buf = new byte[1024];
        BitConverter.GetBytes(port).CopyTo(buf, 0);
        if (!DeviceIoControl(h, IoctlDriverKey, buf, buf.Length, buf, buf.Length, out var ret, IntPtr.Zero) || ret <= 8) return null;
        var s = Encoding.Unicode.GetString(buf, 8, ret - 8).Split('\0')[0];
        return s.Length == 0 ? null : s;
    }

    private static int? MaxPower(SafeFileHandle h, int port, UsbSpeed? speed)
    {
        var buf = new byte[12 + 9];
        BitConverter.GetBytes(port).CopyTo(buf, 0);
        buf[4] = 0x80; // bmRequest: от устройства
        buf[5] = 6;    // GET_DESCRIPTOR
        BitConverter.GetBytes((ushort)(2 << 8)).CopyTo(buf, 6); // конфигурация 0
        BitConverter.GetBytes((ushort)9).CopyTo(buf, 10);
        if (!DeviceIoControl(h, IoctlDescriptor, buf, buf.Length, buf, buf.Length, out var ret, IntPtr.Zero) || ret < 12 + 9) return null;
        if (buf[12 + 1] != 2) return null;
        var unit = speed is UsbSpeed.Super or UsbSpeed.SuperPlus ? 8 : 2;
        var ma = buf[12 + 8] * unit;
        return ma > 0 ? ma : null;
    }
}
