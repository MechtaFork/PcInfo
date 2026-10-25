using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Sources;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Блок «Железо»: разбор настоящих снимков, придуманного ноутбука и мусора.</summary>
public class HardwareLaws
{
    private static readonly string[] Classes =
    {
        "Win32_Processor", "Win32_VideoController", "Win32_PhysicalMemory", "Win32_PhysicalMemoryArray", "Win32_BaseBoard",
        "Win32_BIOS", "Win32_ComputerSystem", "Win32_OperatingSystem", "Win32_DiskDrive", "MSFT_PhysicalDisk",
        "MSFT_StorageReliabilityCounter", "WmiMonitorID", "WmiMonitorBasicDisplayParams",
    };

    private static readonly string[] Props =
    {
        "Name", "Caption", "Manufacturer", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed", "CurrentClockSpeed",
        "L2CacheSize", "L3CacheSize", "SocketDesignation", "AdapterRAM", "DriverVersion", "DriverDate", "PNPDeviceID",
        "CurrentHorizontalResolution", "CurrentVerticalResolution", "CurrentRefreshRate", "DeviceLocator", "BankLabel", "Capacity",
        "Speed", "ConfiguredClockSpeed", "PartNumber", "SMBIOSMemoryType", "FormFactor", "MemoryDevices", "MaxCapacityEx",
        "DeviceId", "FriendlyName", "Size", "MediaType", "BusType", "HealthStatus", "FirmwareVersion", "Temperature", "Wear",
        "PowerOnHours", "Product", "Version", "SMBIOSBIOSVersion", "ReleaseDate", "Model", "BuildNumber", "OSArchitecture",
        "InstallDate", "TotalVisibleMemorySize", "InstanceName", "UserFriendlyName", "ManufacturerName", "YearOfManufacture",
        "MaxHorizontalImageSize", "MaxVerticalImageSize", "TotalPhysicalMemory", "Index", "InterfaceType",
    };

    /// <summary>Источник, который на каждый запрос отвечает случайно: мусор, отказ, исключение.</summary>
    private sealed class ChaosSource(int seed) : IWmiSource, IGpuAdapterSource, IRegistrySource, IDisplayModeSource, IPrivilegeSource
    {
        private readonly Random _r = new(seed);

        public WmiResult Query(string ns, string className) => _r.Next(8) switch
        {
            0 => WmiResult.Fail(SourceStatus.AccessDenied),
            1 => WmiResult.Fail(SourceStatus.NotAvailable),
            2 => throw new InvalidOperationException("WMI упал"),
            3 => null!,
            _ => WmiResult.Ok(Enumerable.Range(0, _r.Next(0, 5)).Select(_ => Gen.Row(_r, Props)).ToList()),
        };

        public IReadOnlyList<DxgiAdapter> Adapters() => _r.Next(4) == 0 ? throw new Exception("dxgi")
            : Enumerable.Range(0, _r.Next(3)).Select(_ => new DxgiAdapter(_r.Next(3) == 0 ? "" : Gen.Str(_r), (uint)_r.Next(), (uint)_r.Next(),
                _r.NextInt64(-5, 1L << 36), _r.NextInt64(), _r.Next(2) == 0)).ToList();

        public object? GetValue(string path, string name) => _r.Next(5) == 0 ? throw new IOException() : Gen.Junk(_r);
        public IReadOnlyList<string> SubKeys(string path) => _r.Next(3) == 0 ? throw new IOException() : new[] { "0000", "0001", "zz" };
        public IReadOnlyList<DisplayMode> Current() => _r.Next(3) == 0 ? throw new Exception() :
            new[] { new DisplayMode("x", Gen.Str(_r), _r.Next(-5, 9000), _r.Next(-5, 9000), _r.Next(-5, 2000), true) };
        public bool IsAdministrator => _r.Next(3) == 0 ? throw new Exception() : _r.Next(2) == 0;
    }

    [Fact]
    public void Случайные_и_битые_ответы_не_роняют_сбор_и_числа_в_пределах()
    {
        for (var seed = 0; seed < 400; seed++)
        {
            var chaos = new ChaosSource(seed);
            var s = HardwareCollector.Collect(new HardwareSources(chaos, chaos, chaos, chaos, chaos));
            foreach (var c in s.Cpus)
            {
                Assert.False(string.IsNullOrWhiteSpace(c.Name));
                Assert.True(c.Cores is null or (>= 1 and <= 4096));
                Assert.True(c.Threads is null || c.Cores is null || c.Threads >= c.Cores);
                Assert.True(c.MaxClockMhz is null or (>= 100 and <= 20000));
            }
            Assert.All(s.Gpus, g => Assert.True(g.VramBytes is null or > 0));
            Assert.All(s.Memory.Modules, m => Assert.True(m.CapacityBytes is null or > 0));
            Assert.Equal(s.Memory.Modules.Count, s.Memory.Modules.Select(m => m.Slot).Distinct().Count());
            Assert.True(s.Memory.TotalSlots is null || s.Memory.TotalSlots >= s.Memory.Modules.Count);
            Assert.All(s.Disks, d => Assert.True(d.Smart?.TemperatureC is null or (>= 1 and <= 150)));
            Assert.All(s.Monitors, m => Assert.True(m.RefreshHz is null or (>= 1 and <= 1000)));
            foreach (var lang in new[] { Lang.Ru, Lang.En })
            {
                var sections = InfoSections.Build(s, lang);
                Assert.Equal(7, sections.Count);
                Assert.All(sections, sec => Assert.True(sec.Groups.Count > 0 || sec.Notes.Count > 0, sec.Id + ": пустой раздел без пометки"));
                Assert.All(sections, sec => Assert.All(sec.Groups, g => Assert.All(g.Rows, row => Assert.False(string.IsNullOrWhiteSpace(row.Value)))));
                _ = InfoSections.ToText(sections);
            }
        }
    }

    [Fact]
    public void Снимок_настоящего_ПК_разбирается_как_в_Диспетчере_задач()
    {
        var s = HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
        var cpu = Assert.Single(s.Cpus);
        Assert.Equal("AMD Ryzen 7 5700X 8-Core Processor", cpu.Name);
        Assert.Equal("AMD", cpu.Manufacturer);
        Assert.Equal((8, 16), (cpu.Cores, cpu.Threads));
        var gpu = Assert.Single(s.Gpus);
        Assert.Equal("NVIDIA GeForce RTX 5060 Ti", gpu.Name);
        Assert.Equal("8 ГБ", Units.Bytes(gpu.VramBytes, Lang.Ru));
        Assert.True(gpu.VramFromDxgi);
        Assert.Equal(2, s.Memory.Modules.Count);
        Assert.Equal(32L << 30, s.Memory.TotalBytes);
        Assert.Equal(2, s.Memory.TotalSlots);
        Assert.All(s.Memory.Modules, m => Assert.Equal("DDR4", m.Type));
        Assert.All(s.Memory.Modules, m => Assert.Null(m.Manufacturer)); // «Unknown» - не производитель
        Assert.Equal(new[] { "DIMM 0, P0 CHANNEL A", "DIMM 0, P0 CHANNEL B" }, s.Memory.Modules.Select(m => m.Slot).ToArray());
        var disk = Assert.Single(s.Disks);
        Assert.Equal(DiskMedia.Ssd, disk.Media);
        Assert.Equal("NVMe", disk.Bus);
        Assert.True(disk.SmartNeedsAdmin);
        Assert.Contains(s.Notes, n => n.Section == HardwareCollector.Sections.Smart && n.Kind == NoteKind.NeedsAdmin);
        Assert.Equal(2, s.Monitors.Length);
        Assert.True(s.Monitors[0].Primary);
        Assert.Equal(240, s.Monitors[0].RefreshHz);
        Assert.Equal("Windows 11 Pro", s.Windows.Name);
        Assert.False(s.IsAdministrator);
    }

    [Fact]
    public void Придуманный_ноутбук_все_разделы_и_SMART_от_администратора()
    {
        var s = HardwareCollector.Collect(Synthetic.Sources());
        Assert.Equal("13th Gen Intel(R) Core(TM) i7-13700H", s.Cpus[0].Name);
        Assert.Equal("Intel", s.Cpus[0].Manufacturer);
        Assert.Equal(2, s.Gpus.Length);
        var nv = s.Gpus.Single(g => g.Name.Contains("NVIDIA"));
        Assert.Equal(8589934592L, nv.VramBytes); // из реестра драйвера, а не 4 ГБ WMI и не 7,45 DXGI
        var intel = s.Gpus.Single(g => g.Name.Contains("Intel"));
        Assert.Equal(134217728L, intel.VramBytes); // ключа памяти нет - берётся DXGI
        Assert.Equal(4, s.Memory.Modules.Count);
        Assert.Equal(new[] { "Samsung", "Samsung", "SK hynix", null }, s.Memory.Modules.Select(m => m.Manufacturer).ToArray());
        Assert.All(s.Memory.Modules, m => Assert.Equal("DDR5", m.Type));
        Assert.All(s.Memory.Modules, m => Assert.Equal("SO-DIMM", m.FormFactor));
        Assert.Equal(64L << 30, s.Memory.MaxCapacityBytes);
        Assert.Equal(3, s.Disks.Length);
        Assert.Equal(41, s.Disks[0].Smart!.TemperatureC);
        Assert.Null(s.Disks[1].Smart);
        Assert.False(s.Disks[1].SmartNeedsAdmin);
        Assert.Equal(DiskMedia.Hdd, s.Disks[2].Media);
        var mon = Assert.Single(s.Monitors);
        Assert.Equal("LQ156R1JW02", mon.Name);
        Assert.Equal("Sharp", mon.Manufacturer);
        Assert.Equal((3456, 2160), (mon.NativeWidth, mon.NativeHeight));
        Assert.Equal(15.7, mon.DiagonalInches);
        Assert.Equal("Windows 10 Pro", s.Windows.Name);
        Assert.Equal("19045.4291", s.Windows.Build);
        Assert.Equal("Dell Inc. 0X8DXD", InfoSections.Build(s, Lang.Ru).Single(x => x.Id == "board").Groups[0].Rows[0].Value);
        Assert.Empty(s.Notes);
    }

    [Fact]
    public void Потоков_меньше_ядер_не_бывает_такое_число_не_показывается()
    {
        var f = Synthetic.Laptop();
        f.Wmi[Fixture.Key(@"root\cimv2", "Win32_Processor")] = WmiResult.Ok(new[] { new WmiRow(("Name", "X"), ("NumberOfCores", 8u), ("NumberOfLogicalProcessors", 4u)) });
        var cpu = HardwareCollector.Collect(new FixtureSources(f).All()).Cpus.Single();
        Assert.Equal(8, cpu.Cores);
        Assert.Null(cpu.Threads);
    }

    [Fact]
    public void Без_прав_SMART_помечен_а_не_пуст_молча()
    {
        var f = Synthetic.Laptop();
        f.Admin = false;
        f.Wmi[Fixture.Key(@"root\Microsoft\Windows\Storage", "MSFT_StorageReliabilityCounter")] = WmiResult.Fail(SourceStatus.AccessDenied);
        var s = HardwareCollector.Collect(new FixtureSources(f).All());
        Assert.All(s.Disks, d => Assert.True(d.SmartNeedsAdmin));
        var disks = InfoSections.Build(s, Lang.Ru).Single(x => x.Id == "disks");
        Assert.Contains(disks.Notes, n => n.Contains("администратора"));
    }

    [Fact]
    public void Нет_класса_Storage_диски_из_Win32_DiskDrive()
    {
        var f = Synthetic.Laptop();
        f.Wmi.Remove(Fixture.Key(@"root\Microsoft\Windows\Storage", "MSFT_PhysicalDisk"));
        f.Wmi[Fixture.Key(@"root\cimv2", "Win32_DiskDrive")] = WmiResult.Ok(new[]
        {
            new WmiRow(("Model", "KINGSTON SA400S37240G"), ("Size", 240054796800ul), ("InterfaceType", "IDE"), ("Index", 1u)),
            new WmiRow(("Model", "Samsung SSD 980 1TB"), ("Size", 1000202273280ul), ("InterfaceType", "SCSI"), ("Index", 0u)),
        });
        var s = HardwareCollector.Collect(new FixtureSources(f).All());
        Assert.Equal(new[] { "Samsung SSD 980 1TB", "KINGSTON SA400S37240G" }, s.Disks.Select(d => d.Model).ToArray());
        Assert.Equal(DiskMedia.Ssd, s.Disks[0].Media);
    }

    [Fact]
    public void Одинаковые_слоты_планок_различаются_меткой_банка()
    {
        var f = Synthetic.Laptop();
        f.Wmi[Fixture.Key(@"root\cimv2", "Win32_PhysicalMemory")] = WmiResult.Ok(new[]
        {
            new WmiRow(("DeviceLocator", "DIMM 0"), ("BankLabel", "P0 CHANNEL A"), ("Capacity", 1ul << 34)),
            new WmiRow(("DeviceLocator", "DIMM 0"), ("BankLabel", "P0 CHANNEL B"), ("Capacity", 1ul << 34)),
            new WmiRow(("DeviceLocator", "DIMM 0"), ("BankLabel", "P0 CHANNEL B"), ("Capacity", 1ul << 34)),
            new WmiRow(("Capacity", 1ul << 34)),
        });
        var s = HardwareCollector.Collect(new FixtureSources(f).All());
        var slots = s.Memory.Modules.Select(m => m.Slot).ToArray();
        Assert.Equal(slots.Length, slots.Distinct().Count());
        Assert.Equal("DIMM 0, P0 CHANNEL A", slots[0]);
        Assert.Equal("DIMM 0, P0 CHANNEL B", slots[1]);
    }

    [Theory]
    [InlineData("Microsoft Windows 11 Pro", null, 26100L, "Windows 11 Pro")]
    [InlineData("Майкрософт Windows 11 Pro", null, 26100L, "Windows 11 Pro")]
    [InlineData(null, "Windows 10 Pro", 22631L, "Windows 11 Pro")]
    [InlineData(null, "Windows 10 Home", 19045L, "Windows 10 Home")]
    [InlineData(null, null, null, "Windows")]
    public void Имя_Windows_по_сборке(string? caption, string? product, long? build, string expected) =>
        Assert.Equal(expected, HardwareCollector.WindowsName(caption, product, build));

    [Theory]
    [InlineData(@"DISPLAY\DELA1E4\5&2b1f1&0&UID4357_0", @"DELA1E4\5&2B1F1&0&UID4357")]
    [InlineData(@"\\?\DISPLAY#DELA1E4#5&2b1f1&0&UID4357#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DELA1E4\5&2B1F1&0&UID4357")]
    [InlineData("garbage", null)]
    [InlineData(null, null)]
    public void Ключ_монитора_одинаковый_у_WMI_и_у_экрана(string? id, string? key) => Assert.Equal(key, HardwareCollector.MonitorKey(id));

    [Fact]
    public void Заглушки_производителя_не_данные()
    {
        foreach (var junk in new[] { "To be filled by O.E.M.", "Default string", "System Product Name", "  ", "N/A", "Unknown" })
            Assert.Null(HardwareCollector.Clean(junk));
        Assert.Equal("ASUSTeK", HardwareCollector.Clean(" ASUSTeK "));
    }
}

/// <summary>EDID: любые байты не роняют разбор; собранный EDID читается обратно.</summary>
public class EdidLaws
{
    [Fact]
    public void Любые_байты_не_роняют_разбор()
    {
        var r = new Random(21);
        for (var i = 0; i < 20000; i++)
        {
            var b = new byte[r.Next(0, 300)];
            r.NextBytes(b);
            if (b.Length >= 8 && r.Next(2) == 0) new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 }.CopyTo(b, 0);
            var e = Edid.Parse(b);
            if (e is null) continue;
            Assert.Equal(3, e.ManufacturerId.Length);
            Assert.True(e.NativeRefreshHz is null or (>= 1 and <= 1000));
            Assert.True(e.WidthCm is null == e.HeightCm is null);
            Assert.True(e.Year is null or >= 1990);
        }
        Assert.Null(Edid.Parse(null));
        Assert.Null(Edid.Parse(new byte[127]));
    }

    [Fact]
    public void Собранный_EDID_читается_обратно()
    {
        var r = new Random(22);
        for (var i = 0; i < 2000; i++)
        {
            var maker = new string(Enumerable.Range(0, 3).Select(_ => (char)('A' + r.Next(26))).ToArray());
            var name = new string(Enumerable.Range(0, r.Next(1, 14)).Select(_ => (char)('A' + r.Next(26))).ToArray());
            int w = r.Next(640, 4000), h = r.Next(480, 2400), hz = r.Next(24, 241), wcm = r.Next(10, 120), hcm = r.Next(10, 80), year = r.Next(1995, 2026);
            // Частота пикселей в EDID - 16 бит по 10 кГц (до 655 МГц): больше в базовый блок не влезает.
            while ((double)(w + 160) * (h + 40) * hz / 10000.0 > 65535) hz--;
            var e = Edid.Parse(Synthetic.Edid(maker, (ushort)r.Next(65536), name, wcm, hcm, w, h, hz, year, "SECRETSERIAL"))!;
            Assert.True(e.ChecksumOk);
            Assert.Equal(maker, e.ManufacturerId);
            Assert.Equal(name, e.Name);
            Assert.Equal((w, h), (e.NativeWidth, e.NativeHeight));
            Assert.InRange(e.NativeRefreshHz!.Value, hz - 1, hz + 1);
            Assert.Equal((wcm, hcm), (e.WidthCm, e.HeightCm));
            Assert.Equal(year, e.Year);
            Assert.DoesNotContain("SECRET", e.ToString());
        }
    }

    [Fact]
    public void Вычищенный_EDID_без_серийника_но_с_теми_же_данными()
    {
        var raw = Synthetic.Edid("DEL", 0xA1E4, "DELL S2422HZ", 53, 30, 1920, 1080, 75, 2021, "7XQ9K23");
        var clean = Fixture.ScrubEdid(raw);
        Assert.Equal(Edid.Parse(raw)! with { ChecksumOk = true }, Edid.Parse(clean)!);
        Assert.True(Edid.Parse(clean)!.ChecksumOk);
        Assert.DoesNotContain("7XQ9K23", System.Text.Encoding.ASCII.GetString(clean));
        Assert.Equal(new byte[4], clean[12..16]);
    }

    [Fact]
    public void Испорченная_сумма_замечается_но_данные_читаются()
    {
        var raw = Synthetic.Edid("SAM", 1, "S24", 53, 30, 1920, 1080, 60, 2020, null);
        raw[127] ^= 0xFF;
        var e = Edid.Parse(raw)!;
        Assert.False(e.ChecksumOk);
        Assert.Equal("S24", e.Name);
    }
}
