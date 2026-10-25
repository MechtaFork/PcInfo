using PcInfo.Core.Sources;

namespace PcInfo.Tests.Support;

/// <summary>
/// Придуманный ноутбук Intel с двумя видеокартами, четырьмя планками, тремя дисками и
/// правами администратора (есть SMART). В «сырые» ответы НАРОЧНО подложены серийники,
/// UUID, MAC и имена - законы приватности проверяют, что наружу они не выходят.
/// </summary>
internal static class Synthetic
{
    public const string Serial = "SN-SECRET-4242";
    public const string Uuid = "4C4C4544-0042-3510-8051-B7C04F4B4E32";
    public const string Mac = "00:1A:2B:3C:4D:5E";
    public const string PcName = "ALEXEY-SECRET-PC";
    public const string EdidSerialText = "EDIDSER77";

    public static IReadOnlyList<string> Secrets => new[] { Serial, Uuid, Mac, PcName, EdidSerialText, "4C4C4544" };

    /// <summary>EDID 1.4: производитель, размер, родной режим, имя и строка серийника.</summary>
    public static byte[] Edid(string maker, ushort product, string name, int wcm, int hcm, int w, int h, int hz, int year, string? serialText)
    {
        var e = new byte[128];
        new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 }.CopyTo(e, 0);
        var v = ((maker[0] - 'A' + 1) << 10) | ((maker[1] - 'A' + 1) << 5) | (maker[2] - 'A' + 1);
        e[8] = (byte)(v >> 8);
        e[9] = (byte)v;
        e[10] = (byte)product;
        e[11] = (byte)(product >> 8);
        e[12] = 0x78; e[13] = 0x56; e[14] = 0x34; e[15] = 0x12; // числовой серийник
        e[17] = (byte)(year - 1990);
        e[18] = 1; e[19] = 4;
        e[21] = (byte)wcm;
        e[22] = (byte)hcm;
        // Подробный режим: гашение 160×40, частота пикселей под нужную частоту кадров.
        int hb = 160, vb = 40;
        var clock = (int)Math.Round((double)(w + hb) * (h + vb) * hz / 10000.0);
        var o = 54;
        e[o] = (byte)clock; e[o + 1] = (byte)(clock >> 8);
        e[o + 2] = (byte)w; e[o + 3] = (byte)hb; e[o + 4] = (byte)(((w >> 8) << 4) | (hb >> 8));
        e[o + 5] = (byte)h; e[o + 6] = (byte)vb; e[o + 7] = (byte)(((h >> 8) << 4) | (vb >> 8));
        Descriptor(e, 72, 0xFC, name);
        if (serialText is not null) Descriptor(e, 90, 0xFF, serialText);
        else Descriptor(e, 90, 0xFE, "");
        Descriptor(e, 108, 0xFD, "");
        var sum = 0;
        for (var i = 0; i < 127; i++) sum += e[i];
        e[127] = (byte)((256 - (sum & 0xFF)) & 0xFF);
        return e;
    }

    private static void Descriptor(byte[] e, int o, byte tag, string text)
    {
        e[o] = 0; e[o + 1] = 0; e[o + 2] = 0; e[o + 3] = tag; e[o + 4] = 0;
        for (var i = 0; i < 13; i++) e[o + 5 + i] = 0x20;
        var t = text.Length > 13 ? text[..13] : text;
        for (var i = 0; i < t.Length; i++) e[o + 5 + i] = (byte)t[i];
        if (t.Length < 13) e[o + 5 + t.Length] = 0x0A;
    }

    public static Fixture Laptop()
    {
        var f = new Fixture { Admin = true };
        void W(string ns, string cls, params WmiRow[] rows) => f.Wmi[Fixture.Key(ns, cls)] = WmiResult.Ok(rows);
        const string c = @"root\cimv2";
        W(c, "Win32_Processor", new WmiRow(("Name", "13th Gen Intel(R) Core(TM) i7-13700H    "), ("Manufacturer", "GenuineIntel"),
            ("NumberOfCores", 14u), ("NumberOfLogicalProcessors", 20u), ("MaxClockSpeed", 2400u), ("CurrentClockSpeed", 2400u),
            ("L2CacheSize", 11776u), ("L3CacheSize", 24576u), ("SocketDesignation", "U3E1"), ("ProcessorId", "BFEBFBFF000B06A2"),
            ("SerialNumber", Serial)));
        W(c, "Win32_VideoController",
            new WmiRow(("Name", "Intel(R) Iris(R) Xe Graphics"), ("AdapterRAM", 1073741824u), ("DriverVersion", "31.0.101.4502"),
                ("DriverDate", "20230612000000.000000-000"), ("PNPDeviceID", @"PCI\VEN_8086&DEV_A7A0&SUBSYS_0B1A1028&REV_04\3&11583659&0&10"),
                ("AdapterCompatibility", "Intel Corporation"), ("CurrentHorizontalResolution", 2560u), ("CurrentVerticalResolution", 1600u),
                ("CurrentRefreshRate", 120u)),
            new WmiRow(("Name", "NVIDIA GeForce RTX 4060 Laptop GPU"), ("AdapterRAM", 4293918720u), ("DriverVersion", "31.0.15.5222"),
                ("DriverDate", "20240315000000.000000-000"), ("PNPDeviceID", @"PCI\VEN_10DE&DEV_28A0&SUBSYS_0B1A1028&REV_A1\4&2B5F2E6A&0&0008"),
                ("AdapterCompatibility", "NVIDIA")));
        W(c, "Win32_PhysicalMemory",
            Module("ChannelA-DIMM0", "BANK 0", "80CE000080CE", "M425R1GB4BB0-CQKOD", 34),
            Module("ChannelA-DIMM1", "BANK 1", "80CE000080CE", "M425R1GB4BB0-CQKOD", 34),
            Module("ChannelB-DIMM0", "BANK 2", "80AD000080AD", "HMCG66AGBSA095N", 34),
            Module("ChannelB-DIMM1", "BANK 3", "Unknown", "Unknown", 34));
        W(c, "Win32_PhysicalMemoryArray", new WmiRow(("MemoryDevices", 4u), ("MaxCapacityEx", 67108864ul)));
        W(@"root\Microsoft\Windows\Storage", "MSFT_PhysicalDisk",
            Disk("0", "Samsung SSD 990 PRO 2TB", 2000398934016L, 4, 17),
            Disk("1", "CT1000MX500SSD1", 1000204886016L, 4, 11),
            Disk("2", "WDC WD40EZAZ-00SF3B0", 4000787030016L, 3, 11));
        W(@"root\Microsoft\Windows\Storage", "MSFT_StorageReliabilityCounter",
            new WmiRow(("DeviceId", "0"), ("Temperature", 41u), ("Wear", 2u), ("PowerOnHours", 1532u), ("ReadErrorsTotal", 0ul), ("WriteErrorsTotal", 0ul)),
            new WmiRow(("DeviceId", "2"), ("Temperature", 36u), ("Wear", 0u), ("PowerOnHours", 21877u)));
        W(c, "Win32_BaseBoard", new WmiRow(("Manufacturer", "Dell Inc."), ("Product", "0X8DXD"), ("Version", "A00"), ("SerialNumber", Serial), ("Tag", "Base Board")));
        W(c, "Win32_BIOS", new WmiRow(("Manufacturer", "Dell Inc."), ("SMBIOSBIOSVersion", "1.14.0"), ("ReleaseDate", "20240207000000.000000+000"), ("SerialNumber", Serial)));
        W(c, "Win32_ComputerSystem", new WmiRow(("Manufacturer", "Dell Inc."), ("Model", "XPS 15 9530"), ("Name", PcName), ("UserName", PcName + "\\alexey"),
            ("TotalPhysicalMemory", 68719476736ul)));
        W(c, "Win32_OperatingSystem", new WmiRow(("Caption", "Microsoft Windows 10 Pro"), ("BuildNumber", "19045"), ("OSArchitecture", "64-bit"),
            ("InstallDate", "20230101120000.000000+180"), ("TotalVisibleMemorySize", 67108864ul), ("CSName", PcName), ("SerialNumber", "00330-80000-00000-AA123"),
            ("RegisteredUser", "alexey")));
        W(c, "Win32_NetworkAdapterConfiguration", new WmiRow(("MACAddress", Mac)));
        W(@"root\wmi", "WmiMonitorID", new WmiRow(("InstanceName", @"DISPLAY\SHP1515\4&2a5b6c7d&0&UID8388688_0"),
            ("UserFriendlyName", Array.Empty<ushort>()), ("ManufacturerName", "SHP".Select(ch => (ushort)ch).ToArray()),
            ("SerialNumberID", EdidSerialText.Select(ch => (ushort)ch).ToArray()), ("YearOfManufacture", 2023u)));
        W(@"root\wmi", "WmiMonitorBasicDisplayParams", new WmiRow(("InstanceName", @"DISPLAY\SHP1515\4&2a5b6c7d&0&UID8388688_0"),
            ("MaxHorizontalImageSize", 34u), ("MaxVerticalImageSize", 21u)));
        f.Registry[Fixture.RegKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\SHP1515\4&2A5B6C7D&0&UID8388688\Device Parameters", "EDID")] =
            Edid("SHP", 0x1515, "LQ156R1JW02", 34, 21, 3456, 2160, 60, 2023, EdidSerialText);
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName")] = "Windows 10 Pro";
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion")] = "22H2";
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild")] = "19045";
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR")] = 4291;
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID")] = "Professional";
        f.Registry[Fixture.RegKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOwner")] = PcName;
        var cls = PcInfo.Core.Hardware.HardwareCollector.DisplayClassKey;
        f.SubKeys[cls.ToLowerInvariant()] = new[] { "0000", "0001", "Configuration" };
        f.Registry[Fixture.RegKey(cls + @"\0001", "MatchingDeviceId")] = @"pci\ven_10de&dev_28a0";
        f.Registry[Fixture.RegKey(cls + @"\0001", "HardwareInformation.qwMemorySize")] = BitConverter.GetBytes(8589934592L);
        f.Registry[Fixture.RegKey(cls + @"\0000", "MatchingDeviceId")] = @"pci\ven_8086&dev_a7a0";
        f.Dxgi.Add(new DxgiAdapter("NVIDIA GeForce RTX 4060 Laptop GPU", 0x10DE, 0x28A0, 8_000_000_000, 34_000_000_000, false));
        f.Dxgi.Add(new DxgiAdapter("Intel(R) Iris(R) Xe Graphics", 0x8086, 0xA7A0, 134217728, 34_000_000_000, false));
        f.Dxgi.Add(new DxgiAdapter("Microsoft Basic Render Driver", 0x1414, 0x8C, 0, 34_000_000_000, true));
        f.Displays.Add(new DisplayMode(@"\\.\DISPLAY1", @"\\?\DISPLAY#SHP1515#4&2a5b6c7d&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", 2560, 1600, 120, true));
        return f;
    }

    private static WmiRow Module(string locator, string bank, string vendor, string part, int type) =>
        new(("DeviceLocator", locator), ("BankLabel", bank), ("Capacity", 17179869184ul), ("Speed", 5600u), ("ConfiguredClockSpeed", 5200u),
            ("Manufacturer", vendor), ("PartNumber", part), ("SMBIOSMemoryType", (uint)type), ("FormFactor", 12u), ("SerialNumber", Serial));

    private static WmiRow Disk(string id, string name, long size, int media, int bus) =>
        new(("DeviceId", id), ("FriendlyName", name), ("Size", (ulong)size), ("MediaType", (ushort)media), ("BusType", (ushort)bus),
            ("HealthStatus", (ushort)0), ("FirmwareVersion", "4B2QJXD7"), ("SerialNumber", Serial), ("UniqueId", Uuid),
            ("ObjectId", "{1}\\\\" + PcName + "\\root/Microsoft/Windows/Storage/Providers_v2\\SPACES_PhysicalDisk.ObjectId=\"{" + Uuid + "}\""));

    public static HardwareSources Sources()
    {
        var s = new FixtureSources(Laptop());
        return s.All();
    }
}
