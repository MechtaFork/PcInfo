using System.Globalization;
using System.Text.RegularExpressions;
using PcInfo.Core.Sources;

namespace PcInfo.Core.Hardware;

/// <summary>
/// Сборка блока «Железо» из источников. Каждый раздел собирается отдельно и в своей
/// ловушке: упавший или запрещённый источник даёт пометку, а не пустое окно. Значения
/// вне разумных пределов (ядер 0, частота 900 ГГц) становятся null, а не показываются.
/// </summary>
public static class HardwareCollector
{
    public static class Sections
    {
        public const string Cpu = "cpu", Gpu = "gpu", Memory = "memory", Disks = "disks", Smart = "smart",
            Board = "board", Monitors = "monitors", Windows = "windows";
    }

    public static HardwareSnapshot Collect(HardwareSources src)
    {
        var notes = new List<Note>();
        bool admin;
        try { admin = src.Privilege.IsAdministrator; }
        catch { admin = false; }

        var cpus = Guard(Sections.Cpu, notes, Array.Empty<CpuInfo>(), () => Cpus(src, notes));
        var gpus = Guard(Sections.Gpu, notes, Array.Empty<GpuInfo>(), () => Gpus(src, notes));
        var memory = Guard(Sections.Memory, notes, new MemoryInfo(Array.Empty<MemoryModule>(), null, null, null), () => Memory(src, notes));
        var disks = Guard(Sections.Disks, notes, Array.Empty<DiskInfo>(), () => Disks(src, notes, admin));
        var board = Guard(Sections.Board, notes, new BoardInfo(null, null, null, null, null, null, null, null), () => Board(src, notes));
        var monitors = Guard(Sections.Monitors, notes, Array.Empty<MonitorInfo>(), () => Monitors(src, notes));
        var windows = Guard(Sections.Windows, notes, new WindowsInfo("Windows", null, null, null, null, null, null), () => Windows(src, notes));
        return new HardwareSnapshot(cpus, gpus, memory, disks, board, monitors, windows, notes, admin);
    }

    private static T Guard<T>(string section, List<Note> notes, T fallback, Func<T> body)
    {
        try { return body(); }
        catch (Exception e)
        {
            notes.Add(new Note(section, NoteKind.ReadError, e.GetType().Name));
            return fallback;
        }
    }

    /// <summary>Запрос с пометкой о неудаче. Пустой список при отказе.</summary>
    private static IReadOnlyList<WmiRow> Rows(HardwareSources src, string ns, string cls, string section, List<Note> notes, bool noteOnFail = true)
    {
        var r = src.Wmi.Query(ns, cls) ?? WmiResult.Fail(SourceStatus.Error);
        if (r.Status == SourceStatus.Ok) return r.Rows ?? Array.Empty<WmiRow>();
        if (noteOnFail) notes.Add(new Note(section, KindOf(r.Status), cls));
        return Array.Empty<WmiRow>();
    }

    public static NoteKind KindOf(SourceStatus s) => s switch
    {
        SourceStatus.AccessDenied => NoteKind.NeedsAdmin,
        SourceStatus.NotAvailable => NoteKind.NotAvailable,
        _ => NoteKind.ReadError,
    };

    private static int? Range(long? v, long min, long max) => v is { } x && x >= min && x <= max ? (int)x : null;
    private static long? RangeL(long? v, long min, long max) => v is { } x && x >= min && x <= max ? x : null;

    /// <summary>Заглушки производителей платы («To be filled by O.E.M.») - это не данные.</summary>
    public static string? Clean(string? s)
    {
        if (s is null) return null;
        var t = s.Trim();
        var low = t.ToLowerInvariant();
        string[] junk =
        {
            "to be filled by o.e.m.", "to be filled by oem", "default string", "system product name", "system manufacturer",
            "system version", "not applicable", "not specified", "none", "n/a", "x.x", "base board product name",
            "base board manufacturer", "type1productconfigid", "o.e.m.", "oem", "undefined", "unknown", "0", "123456789",
        };
        return t.Length == 0 || junk.Contains(low) ? null : t;
    }

    // ---------- Процессор ----------

    private static CpuInfo[] Cpus(HardwareSources src, List<Note> notes)
    {
        var rows = Rows(src, WmiNs.Cimv2, "Win32_Processor", Sections.Cpu, notes);
        return rows.Select(r =>
        {
            var cores = Range(r.Long("NumberOfCores"), 1, 4096);
            var threads = Range(r.Long("NumberOfLogicalProcessors"), 1, 8192);
            if (cores is { } c && threads is { } t && t < c) threads = null;
            return new CpuInfo(
                Name: Clean(r.Str("Name")) ?? "?",
                Manufacturer: CpuVendor(Clean(r.Str("Manufacturer"))),
                Cores: cores,
                Threads: threads,
                MaxClockMhz: Range(r.Long("MaxClockSpeed"), 100, 20000),
                CurrentClockMhz: Range(r.Long("CurrentClockSpeed"), 100, 20000),
                L2CacheKb: RangeL(r.Long("L2CacheSize"), 1, 1L << 30),
                L3CacheKb: RangeL(r.Long("L3CacheSize"), 1, 1L << 30),
                Socket: Clean(r.Str("SocketDesignation")));
        }).ToArray();
    }

    public static string? CpuVendor(string? raw) => raw switch
    {
        "AuthenticAMD" => "AMD",
        "GenuineIntel" => "Intel",
        _ => raw,
    };

    // ---------- Видеокарты ----------

    private static readonly Regex VenDev = new(@"VEN_([0-9A-F]{4}).*?DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static (uint Ven, uint Dev)? PciIds(string? pnp)
    {
        if (pnp is null) return null;
        var m = VenDev.Match(pnp);
        if (!m.Success) return null;
        return (uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                uint.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    public static string? VendorOf(uint ven) => ven switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        0x1414 => "Microsoft",
        0x5143 => "Qualcomm",
        _ => null,
    };

    private static GpuInfo[] Gpus(HardwareSources src, List<Note> notes)
    {
        var rows = Rows(src, WmiNs.Cimv2, "Win32_VideoController", Sections.Gpu, notes);
        IReadOnlyList<DxgiAdapter> dx;
        try { dx = src.Dxgi.Adapters() ?? Array.Empty<DxgiAdapter>(); }
        catch (Exception e)
        {
            notes.Add(new Note(Sections.Gpu, NoteKind.ReadError, "DXGI " + e.GetType().Name));
            dx = Array.Empty<DxgiAdapter>();
        }
        var classMemory = VideoClassMemory(src.Registry);
        IReadOnlyList<DisplayMode> modes;
        try { modes = src.Displays.Current() ?? Array.Empty<DisplayMode>(); }
        catch { modes = Array.Empty<DisplayMode>(); }
        var hardware = dx.Where(a => a is not null && !a.IsSoftware && !string.IsNullOrWhiteSpace(a.Description)).ToList();
        var used = new HashSet<DxgiAdapter>();
        var result = new List<GpuInfo>();

        foreach (var r in rows)
        {
            var name = Clean(r.Str("Name")) ?? Clean(r.Str("Caption"));
            if (name is null) continue;
            var ids = PciIds(r.Str("PNPDeviceID"));
            // Сначала по коду устройства PCI, потом по имени: у двух одинаковых карт имена совпадут.
            var match = hardware.FirstOrDefault(a => !used.Contains(a) && ids is { } p && a.VendorId == p.Ven && a.DeviceId == p.Dev)
                     ?? hardware.FirstOrDefault(a => !used.Contains(a) && string.Equals(Raw.Text(a.Description), name, StringComparison.OrdinalIgnoreCase));
            if (match is null && ids is null && name.Contains("Basic", StringComparison.OrdinalIgnoreCase)) continue;
            if (match is not null) used.Add(match);
            var pci = ids ?? (match is not null ? (match.VendorId, match.DeviceId) : null);
            var fromRegistry = pci is { } q ? classMemory.FirstOrDefault(c => c.Ven == q.Item1 && c.Dev == q.Item2).Bytes : null;
            long? vram = fromRegistry is > 0 ? fromRegistry
                       : match is not null && match.DedicatedVideoMemory > 0 ? match.DedicatedVideoMemory
                       : RangeL(r.Long("AdapterRAM"), 1, long.MaxValue);
            var vendor = Clean(r.Str("AdapterCompatibility")) ?? (ids is { } i ? VendorOf(i.Ven) : null) ?? (match is not null ? VendorOf(match.VendorId) : null);
            var w = Range(r.Long("CurrentHorizontalResolution"), 1, 100000);
            var h = Range(r.Long("CurrentVerticalResolution"), 1, 100000);
            result.Add(new GpuInfo(name, vram, fromRegistry is > 0 || (match is not null && match.DedicatedVideoMemory > 0),
                Clean(r.Str("DriverVersion")), Raw.CimDate(r["DriverDate"]), w, h,
                GpuRefresh(w, h, Range(r.Long("CurrentRefreshRate"), 1, 1000), modes), vendor));
        }
        // DXGI видит карту, а WMI нет (бывает без драйвера в WMI) - всё равно покажем.
        foreach (var a in hardware.Where(a => !used.Contains(a)))
        {
            result.Add(new GpuInfo(Raw.Text(a.Description)!, a.DedicatedVideoMemory > 0 ? a.DedicatedVideoMemory : null,
                a.DedicatedVideoMemory > 0, null, null, null, null, null, VendorOf(a.VendorId)));
        }
        return result.ToArray();
    }

    /// <summary>
    /// Частота экрана у видеокарты. WMI (CurrentRefreshRate) помнит частоту отключённого монитора: «239 Гц» при
    /// подключённом DELL на 60 Гц (ревью 30.10, Б3). Поэтому - из режима экрана с тем же разрешением (главный первым);
    /// такого режима нет - частоты нет; режимов не узнать вовсе - тогда запасом WMI.
    /// </summary>
    public static int? GpuRefresh(int? width, int? height, int? wmiHz, IReadOnlyList<DisplayMode> modes)
    {
        if (modes.Count == 0) return wmiHz;
        var m = modes.Where(x => x is not null && x.Width == width && x.Height == height).OrderByDescending(x => x.Primary).FirstOrDefault();
        return m is null ? null : Range(m.RefreshHz, 1, 1000);
    }

    /// <summary>Ключ класса видеоадаптеров в реестре.</summary>
    public const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>
    /// Видеопамять из ключа драйвера (HardwareInformation.qwMemorySize): это число
    /// показывает Диспетчер задач. DXGI отдаёт на сотни мегабайт меньше (часть занята),
    /// а WMI обрезает на 4 ГБ.
    /// </summary>
    public static List<(uint Ven, uint Dev, long? Bytes)> VideoClassMemory(IRegistrySource reg)
    {
        var list = new List<(uint, uint, long?)>();
        IReadOnlyList<string> keys;
        try { keys = reg.SubKeys(DisplayClassKey) ?? Array.Empty<string>(); }
        catch { return list; }
        foreach (var k in keys.Where(k => k.Length == 4 && k.All(char.IsDigit)))
        {
            try
            {
                var path = DisplayClassKey + "\\" + k;
                var ids = PciIds(Raw.Text(reg.GetValue(path, "MatchingDeviceId")));
                if (ids is null) continue;
                var raw = reg.GetValue(path, "HardwareInformation.qwMemorySize");
                var bytes = raw is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0) : Raw.Long(raw);
                list.Add((ids.Value.Ven, ids.Value.Dev, bytes is > 0 and < (1L << 42) ? bytes : null));
            }
            catch { /* битый ключ одного адаптера не мешает остальным */ }
        }
        return list;
    }

    // ---------- Память ----------

    public static string? MemoryType(long? smbios) => smbios switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => null,
    };

    public static string? FormFactor(long? f) => f switch
    {
        8 => "DIMM",
        12 => "SO-DIMM",
        _ => null,
    };

    /// <summary>Коды JEDEC вместо имени производителя («80CE») - в имя («Samsung»).</summary>
    public static string? MemoryVendor(string? raw)
    {
        var s = Clean(raw);
        if (s is null) return null;
        var key = s.ToUpperInvariant();
        return key switch
        {
            "80CE" or "CE00" or "80CE000080CE" or "SAMSUNG" => "Samsung",
            "80AD" or "AD00" or "80AD000080AD" or "HYNIX" or "SK HYNIX" => "SK hynix",
            "802C" or "2C00" or "802C0000802C" or "MICRON" => "Micron",
            "859B" or "9B05" or "CRUCIAL" => "Crucial",
            "04CD" or "CD04" or "G-SKILL" or "G.SKILL" => "G.Skill",
            "0198" or "9801" or "KINGSTON" => "Kingston",
            "029E" or "9E02" or "CORSAIR" => "Corsair",
            "04EF" => "Team Group",
            "0443" or "ADATA" => "ADATA",
            "8551" => "Qimonda",
            "0194" => "Smart Modular",
            "051E" or "1E05" => "Kingmax",
            "0783" => "Transcend",
            _ => s,
        };
    }

    private static MemoryInfo Memory(HardwareSources src, List<Note> notes)
    {
        var rows = Rows(src, WmiNs.Cimv2, "Win32_PhysicalMemory", Sections.Memory, notes);
        var modules = rows.Select((r, i) =>
        {
            var slot = Clean(r.Str("DeviceLocator")) ?? Clean(r.Str("BankLabel")) ?? $"#{i + 1}";
            var cap = RangeL(r.Long("Capacity"), 1, 1L << 44);
            var speed = Range(r.Long("Speed"), 100, 20000);
            var configured = Range(r.Long("ConfiguredClockSpeed"), 100, 20000);
            var type = MemoryType(r.Long("SMBIOSMemoryType")) ?? MemoryType(r.Long("MemoryType"));
            return new MemoryModule(slot, cap, speed, configured, MemoryVendor(r.Str("Manufacturer")), Clean(r.Str("PartNumber")),
                type, FormFactor(r.Long("FormFactor")));
        }).ToArray();
        // «DIMM 0» у двух планок разных каналов (так бывает у MSI) - добавить метку банка.
        var repeated = modules.GroupBy(m => m.Slot).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        for (var i = 0; i < modules.Length; i++)
        {
            if (!repeated.Contains(modules[i].Slot)) continue;
            var bank = Clean(rows[i].Str("BankLabel"));
            modules[i] = modules[i] with { Slot = bank is null ? $"{modules[i].Slot} #{i + 1}" : $"{modules[i].Slot}, {bank}" };
        }
        // Метки банков тоже могут совпасть - тогда номер по порядку.
        for (var i = 0; i < modules.Length; i++)
            if (modules.Take(i).Any(m => m.Slot == modules[i].Slot))
                modules[i] = modules[i] with { Slot = $"{modules[i].Slot} #{i + 1}" };

        var arrays = Rows(src, WmiNs.Cimv2, "Win32_PhysicalMemoryArray", Sections.Memory, notes, noteOnFail: false);
        int? slots = null;
        long? max = null;
        foreach (var a in arrays)
        {
            if (Range(a.Long("MemoryDevices"), 1, 1024) is { } n) slots = (slots ?? 0) + n;
            var kb = RangeL(a.Long("MaxCapacityEx"), 1, 1L << 40) ?? RangeL(a.Long("MaxCapacity"), 1, 1L << 40);
            if (kb is { } k) max = (max ?? 0) + k * 1024;
        }
        if (slots is { } s && s < modules.Length) slots = modules.Length;

        long? total = modules.Any(m => m.CapacityBytes is not null) ? modules.Sum(m => m.CapacityBytes ?? 0) : null;
        if (total is null)
        {
            var cs = Rows(src, WmiNs.Cimv2, "Win32_ComputerSystem", Sections.Memory, notes, noteOnFail: false).FirstOrDefault();
            total = RangeL(cs?.Long("TotalPhysicalMemory"), 1, 1L << 44);
        }
        return new MemoryInfo(modules, slots, total, max);
    }

    // ---------- Диски ----------

    public static string? BusName(long? bus) => bus switch
    {
        1 => "SCSI",
        3 => "ATA",
        6 => "Fibre Channel",
        7 => "USB",
        8 => "RAID",
        9 => "iSCSI",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        13 => "MMC",
        15 => "VHD",
        16 => "Storage Spaces",
        17 => "NVMe",
        _ => null,
    };

    public static DiskMedia MediaOf(long? media) => media switch
    {
        3 => DiskMedia.Hdd,
        4 => DiskMedia.Ssd,
        5 => DiskMedia.Scm,
        _ => DiskMedia.Unknown,
    };

    public static string? HealthOf(long? h) => h switch
    {
        0 => "ok",
        1 => "warning",
        2 => "bad",
        _ => null,
    };

    private static DiskInfo[] Disks(HardwareSources src, List<Note> notes, bool admin)
    {
        var physical = Rows(src, WmiNs.Storage, "MSFT_PhysicalDisk", Sections.Disks, notes, noteOnFail: false);
        var smartResult = src.Wmi.Query(WmiNs.Storage, "MSFT_StorageReliabilityCounter") ?? WmiResult.Fail(SourceStatus.Error);
        var smartDenied = smartResult.Status == SourceStatus.AccessDenied || (smartResult.Status != SourceStatus.Ok && !admin);
        if (smartResult.Status != SourceStatus.Ok)
            notes.Add(new Note(Sections.Smart, smartDenied ? NoteKind.NeedsAdmin : KindOf(smartResult.Status), "MSFT_StorageReliabilityCounter"));
        var smartRows = smartResult.Status == SourceStatus.Ok ? smartResult.Rows ?? Array.Empty<WmiRow>() : Array.Empty<WmiRow>();

        if (physical.Count > 0)
        {
            return physical
                .OrderBy(r => r.Long("DeviceId") ?? long.MaxValue)
                .Select(r =>
                {
                    var id = r.Str("DeviceId");
                    var counter = smartRows.FirstOrDefault(c => id is not null && string.Equals(c.Str("DeviceId"), id, StringComparison.OrdinalIgnoreCase));
                    SmartInfo? smart = counter is null ? null : new SmartInfo(
                        Range(counter.Long("Temperature"), 1, 150),
                        Range(counter.Long("Wear"), 0, 100),
                        RangeL(counter.Long("PowerOnHours"), 0, 2_000_000),
                        RangeL(counter.Long("ReadErrorsTotal"), 0, long.MaxValue),
                        RangeL(counter.Long("WriteErrorsTotal"), 0, long.MaxValue));
                    return new DiskInfo(Clean(r.Str("FriendlyName")) ?? Clean(r.Str("Model")) ?? "?",
                        RangeL(r.Long("Size"), 1, long.MaxValue), MediaOf(r.Long("MediaType")), BusName(r.Long("BusType")),
                        HealthOf(r.Long("HealthStatus")), smart, smart is null && smartDenied, Clean(r.Str("FirmwareVersion")));
                }).ToArray();
        }

        // Нет класса Storage (старая Windows, служба выключена) - Win32_DiskDrive.
        var drives = Rows(src, WmiNs.Cimv2, "Win32_DiskDrive", Sections.Disks, notes);
        return drives.OrderBy(r => r.Long("Index") ?? long.MaxValue).Select(r =>
        {
            var iface = Clean(r.Str("InterfaceType"));
            var model = Clean(r.Str("Model")) ?? Clean(r.Str("Caption")) ?? "?";
            var media = model.Contains("SSD", StringComparison.OrdinalIgnoreCase) || model.Contains("NVMe", StringComparison.OrdinalIgnoreCase)
                ? DiskMedia.Ssd : DiskMedia.Unknown;
            return new DiskInfo(model, RangeL(r.Long("Size"), 1, long.MaxValue), media, iface, null, null, smartDenied,
                Clean(r.Str("FirmwareRevision")));
        }).ToArray();
    }

    // ---------- Плата ----------

    private static BoardInfo Board(HardwareSources src, List<Note> notes)
    {
        var bb = Rows(src, WmiNs.Cimv2, "Win32_BaseBoard", Sections.Board, notes).FirstOrDefault();
        var bios = Rows(src, WmiNs.Cimv2, "Win32_BIOS", Sections.Board, notes, noteOnFail: false).FirstOrDefault();
        var cs = Rows(src, WmiNs.Cimv2, "Win32_ComputerSystem", Sections.Board, notes, noteOnFail: false).FirstOrDefault();
        return new BoardInfo(Clean(bb?.Str("Manufacturer")), Clean(bb?.Str("Product")), Clean(bb?.Str("Version")),
            Clean(bios?.Str("Manufacturer")), Clean(bios?.Str("SMBIOSBIOSVersion")) ?? Clean(bios?.Str("Version")),
            Raw.CimDate(bios?["ReleaseDate"]), Clean(cs?.Str("Manufacturer")), Clean(cs?.Str("Model")));
    }

    // ---------- Мониторы ----------

    /// <summary>
    /// Ключ монитора, одинаковый у WMI («DISPLAY\DELA1E4\5&amp;2b&amp;0&amp;UID4357_0») и у
    /// EnumDisplayDevices («\\?\DISPLAY#DELA1E4#5&amp;2b&amp;0&amp;UID4357#{e6f07b5f-...}»):
    /// «DELA1E4\5&amp;2B&amp;0&amp;UID4357».
    /// </summary>
    public static string? MonitorKey(string? id)
    {
        var s = Raw.Text(id);
        if (s is null) return null;
        s = s.Replace('#', '\\');
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s[4..];
        var parts = s.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0].Equals("DISPLAY", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
        if (parts.Count > 0 && parts[^1].StartsWith('{')) parts.RemoveAt(parts.Count - 1);
        if (parts.Count < 2) return null;
        var inst = Regex.Replace(parts[1], @"_\d+$", "");
        return (parts[0] + "\\" + inst).ToUpperInvariant();
    }

    private static MonitorInfo[] Monitors(HardwareSources src, List<Note> notes)
    {
        var ids = Rows(src, WmiNs.Wmi, "WmiMonitorID", Sections.Monitors, notes, noteOnFail: false);
        var basics = Rows(src, WmiNs.Wmi, "WmiMonitorBasicDisplayParams", Sections.Monitors, notes, noteOnFail: false);
        IReadOnlyList<DisplayMode> modes;
        try { modes = src.Displays.Current() ?? Array.Empty<DisplayMode>(); }
        catch { modes = Array.Empty<DisplayMode>(); }

        var keys = ids.Select(r => r.Str("InstanceName")).Concat(basics.Select(r => r.Str("InstanceName")))
            .Select(MonitorKey).Where(k => k is not null).Distinct().ToList();
        // Без WMI - хотя бы по активным режимам экранов.
        if (keys.Count == 0) keys = modes.Select(m => MonitorKey(m.MonitorId)).Where(k => k is not null).Distinct().ToList();

        var result = new List<MonitorInfo>();
        foreach (var key in keys)
        {
            var id = ids.FirstOrDefault(r => MonitorKey(r.Str("InstanceName")) == key);
            var basic = basics.FirstOrDefault(r => MonitorKey(r.Str("InstanceName")) == key);
            var mode = modes.FirstOrDefault(m => MonitorKey(m.MonitorId) == key);
            EdidInfo? edid = null;
            try { edid = Edid.Parse(src.Registry.GetValue(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + key + @"\Device Parameters", "EDID") as byte[]); }
            catch { /* нет ключа - нет EDID */ }

            var maker = Raw.Text(id?["ManufacturerName"]) ?? edid?.ManufacturerId ?? key!.Split('\\')[0][..Math.Min(3, key.Split('\\')[0].Length)];
            var name = Raw.Text(id?["UserFriendlyName"]) ?? edid?.Name ?? Edid.VendorName(maker) + " " + key!.Split('\\')[0];
            var wcm = Range(basic?.Long("MaxHorizontalImageSize"), 1, 1000) ?? edid?.WidthCm;
            var hcm = Range(basic?.Long("MaxVerticalImageSize"), 1, 1000) ?? edid?.HeightCm;
            if (wcm is null || hcm is null) { wcm = null; hcm = null; }
            var year = Range(id?.Long("YearOfManufacture"), 1990, 2200) ?? edid?.Year;
            result.Add(new MonitorInfo(name, Edid.VendorName(maker), Units.DiagonalInches(wcm, hcm), wcm, hcm,
                edid?.NativeWidth, edid?.NativeHeight,
                mode is null ? null : Range(mode.Width, 1, 100000), mode is null ? null : Range(mode.Height, 1, 100000),
                mode is null ? null : Range(mode.RefreshHz, 1, 1000), year, mode?.Primary ?? false));
        }
        if (result.Count == 0) notes.Add(new Note(Sections.Monitors, NoteKind.NotAvailable));
        return result.OrderByDescending(m => m.Primary).ToArray();
    }

    // ---------- Windows ----------

    private const string NtKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private static WindowsInfo Windows(HardwareSources src, List<Note> notes)
    {
        var os = Rows(src, WmiNs.Cimv2, "Win32_OperatingSystem", Sections.Windows, notes).FirstOrDefault();
        object? Reg(string n)
        {
            try { return src.Registry.GetValue(NtKey, n); }
            catch { return null; }
        }

        var build = Raw.Text(Reg("CurrentBuild")) ?? Raw.Text(Reg("CurrentBuildNumber")) ?? os?.Str("BuildNumber");
        var ubr = Raw.Long(Reg("UBR"));
        var buildNumber = Raw.Long(build);
        var fullBuild = build is null ? null : ubr is { } u && u >= 0 ? $"{build}.{u}" : build;
        var name = WindowsName(os?.Str("Caption"), Raw.Text(Reg("ProductName")), buildNumber);
        return new WindowsInfo(name, Raw.Text(Reg("EditionID")), Raw.Text(Reg("DisplayVersion")) ?? Raw.Text(Reg("ReleaseId")),
            fullBuild, Clean(os?.Str("OSArchitecture")), Raw.CimDate(os?["InstallDate"]),
            RangeL(os?.Long("TotalVisibleMemorySize"), 1, 1L << 40) is { } kb ? kb * 1024 : null);
    }

    /// <summary>
    /// Имя Windows. В реестре у Windows 11 до сих пор «Windows 10 Pro» - отличает только
    /// сборка (22000 и выше - 11). «Microsoft » в начале имени из WMI убирается.
    /// </summary>
    public static string WindowsName(string? caption, string? productName, long? build)
    {
        var name = Raw.Text(caption) ?? Raw.Text(productName) ?? "Windows";
        foreach (var prefix in new[] { "Microsoft ", "Майкрософт " })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) name = name[prefix.Length..];
        if (build >= 22000 && name.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
            name = Regex.Replace(name, "Windows 10", "Windows 11", RegexOptions.IgnoreCase);
        return name;
    }
}
