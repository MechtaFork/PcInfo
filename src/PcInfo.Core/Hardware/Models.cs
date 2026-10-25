namespace PcInfo.Core.Hardware;

// Модели блока «Железо». Серийных номеров, UUID, MAC и имён здесь нет НАМЕРЕННО:
// чего не собрали, того не покажем и в отчёт не унесём (закон ReportPrivacyLaws).

public sealed record CpuInfo(string Name, string? Manufacturer, int? Cores, int? Threads, int? MaxClockMhz,
    int? CurrentClockMhz, long? L2CacheKb, long? L3CacheKb, string? Socket);

public sealed record GpuInfo(string Name, long? VramBytes, bool VramFromDxgi, string? DriverVersion, DateTime? DriverDate,
    int? CurrentWidth, int? CurrentHeight, int? RefreshHz, string? Vendor);

public sealed record MemoryModule(string Slot, long? CapacityBytes, int? SpeedMts, int? ConfiguredMts,
    string? Manufacturer, string? PartNumber, string? Type, string? FormFactor);

public sealed record MemoryInfo(IReadOnlyList<MemoryModule> Modules, int? TotalSlots, long? TotalBytes, long? MaxCapacityBytes);

public enum DiskMedia { Unknown, Hdd, Ssd, Scm }

public sealed record SmartInfo(int? TemperatureC, int? WearPercent, long? PowerOnHours, long? ReadErrors, long? WriteErrors);

public sealed record DiskInfo(string Model, long? SizeBytes, DiskMedia Media, string? Bus, string? Health,
    SmartInfo? Smart, bool SmartNeedsAdmin, string? Firmware);

public sealed record BoardInfo(string? Manufacturer, string? Product, string? Version, string? BiosVendor,
    string? BiosVersion, DateTime? BiosDate, string? SystemManufacturer, string? SystemModel);

public sealed record MonitorInfo(string Name, string? Manufacturer, double? DiagonalInches, int? WidthCm, int? HeightCm,
    int? NativeWidth, int? NativeHeight, int? CurrentWidth, int? CurrentHeight, int? RefreshHz, int? Year, bool Primary);

public sealed record WindowsInfo(string Name, string? Edition, string? DisplayVersion, string? Build, string? Architecture,
    DateTime? InstallDate, long? VisibleMemoryBytes);

/// <summary>Пометка о том, чего не видно и почему (нет прав, нет класса, ошибка).</summary>
public sealed record Note(string Section, NoteKind Kind, string? Detail = null);

public enum NoteKind { NeedsAdmin, NotAvailable, ReadError }

public sealed record HardwareSnapshot(CpuInfo[] Cpus, GpuInfo[] Gpus, MemoryInfo Memory, DiskInfo[] Disks, BoardInfo Board,
    MonitorInfo[] Monitors, WindowsInfo Windows, IReadOnlyList<Note> Notes, bool IsAdministrator);
