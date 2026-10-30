using System.Buffers.Binary;
using System.Net;
using PcInfo.Core.Bench;
using PcInfo.Core.Ports;
using PcInfo.Core.Sensors;

namespace PcInfo.Core.Demo;

/// <summary>
/// Поддельные источники для законов и кадров README: детерминированные (зерно), с шумом,
/// пропусками и, по желанию, перегревом. Ничего личного: имена устройств и программ - общие.
/// </summary>
public sealed class DemoSensorSource : ISensorSource
{
    private readonly Random _rnd;
    private int _tick;

    public DemoSensorSource(int seed = 1, double gapChance = 0, double heat = 0, bool admin = true, bool driver = true)
    {
        _rnd = new Random(seed);
        GapChance = gapChance;
        Heat = heat;
        Status = new SensorStatus(true, null, driver, admin);
    }

    public double GapChance { get; set; }
    /// <summary>Сколько градусов добавить к температурам (перегрев по желанию закона).</summary>
    public double Heat { get; set; }
    public SensorStatus Status { get; }
    public bool Disposed { get; private set; }

    public static readonly (string Id, string Device, DeviceKind DK, string Name, SensorKind K, double Base, double Amp)[] Catalog =
    {
        ("/cpu/0/temperature/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core (Tctl/Tdie)", SensorKind.Temperature, 52, 14),
        ("/cpu/0/load/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "CPU Total", SensorKind.Load, 22, 18),
        ("/cpu/0/clock/1", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Core #1", SensorKind.Clock, 4100, 450),
        ("/cpu/0/power/0", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Package", SensorKind.Power, 38, 20),
        ("/gpu-nvidia/0/temperature/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Temperature, 46, 10),
        ("/gpu-nvidia/0/load/0", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Core", SensorKind.Load, 12, 10),
        ("/gpu-nvidia/0/fan/1", "NVIDIA GeForce RTX 5060 Ti", DeviceKind.Gpu, "GPU Fan 1", SensorKind.Fan, 1100, 300),
        ("/nvme/0/temperature/0", "NVMe SSD 1 TB", DeviceKind.Storage, "Temperature", SensorKind.Temperature, 41, 4),
        ("/lpc/nct6687d/temperature/0", "MSI A520M-A PRO", DeviceKind.Board, "System", SensorKind.Temperature, 34, 2),
        ("/lpc/nct6687d/fan/0", "MSI A520M-A PRO", DeviceKind.Board, "CPU Fan", SensorKind.Fan, 980, 120),
        ("/ram/load/0", "Generic Memory", DeviceKind.Memory, "Memory", SensorKind.Load, 44, 6),
    };

    public IReadOnlyList<SensorReading> Read()
    {
        _tick++;
        var list = new List<SensorReading>(Catalog.Length);
        foreach (var c in Catalog)
        {
            double? v = c.Base + c.Amp * Math.Sin(_tick / 23.0 + c.Base) * 0.7 + (_rnd.NextDouble() - 0.5) * c.Amp * 0.3;
            if (c.K == SensorKind.Temperature) v += Heat;
            if (c.K == SensorKind.Load) v = Math.Clamp(v.Value, 0, 100);
            if (_rnd.NextDouble() < GapChance) v = _rnd.Next(3) switch { 0 => null, 1 => double.NaN, _ => v };
            list.Add(new SensorReading(c.Id, c.Device, c.DK, c.Name, c.K, v));
        }
        return list;
    }

    public void Dispose() => Disposed = true;
}

/// <summary>
/// Поддельная видеокарта для законов и кадров: кадры по 2 мс (сцена 1 - 3 мс, 2 - 4 мс), вычисления - постоянные
/// числа, FP64 - по желанию. Стресс идёт, пока не отменят (кадры с паузой 1 мс, чтобы не жечь процессор).
/// </summary>
public sealed class FakeGpuBench : PcInfo.Core.Gpu.IGpuBench
{
    public bool HasFp64 { get; set; } = true;
    public bool NoAdapters { get; set; }
    public int Renders { get; private set; }

    public IReadOnlyList<PcInfo.Core.Gpu.GpuAdapterInfo> Adapters() => NoAdapters
        ? Array.Empty<PcInfo.Core.Gpu.GpuAdapterInfo>()
        : new[]
        {
            new PcInfo.Core.Gpu.GpuAdapterInfo(0, "NVIDIA GeForce RTX 5060 Ti", 8L << 30, false),
            new PcInfo.Core.Gpu.GpuAdapterInfo(1, "Microsoft Basic Render Driver", 0, true),
        };

    public IReadOnlyList<double> RenderScene(int adapter, int scene, double seconds, CancellationToken ct, Action<double>? onFrame = null, int load = 1)
    {
        if (adapter > 1) throw new PcInfo.Core.Gpu.GpuUnavailableException("adapter " + adapter);
        Renders++;
        var ms = 2.0 + scene;
        var frames = new List<double>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var n = seconds >= 1e6 ? int.MaxValue : (int)Math.Max(3, seconds * 1000 / ms);
        for (var i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (seconds >= 1e6 || load > 1) Thread.Sleep(1);
            if (frames.Count < 100_000) frames.Add(ms * (i % 100 == 99 ? 3 : 1));
            onFrame?.Invoke(ms);
            if (seconds < 1e6 && load > 1 && sw.Elapsed.TotalSeconds >= seconds) break;
        }
        return frames;
    }

    public PcInfo.Core.Gpu.GpuComputeResult Compute(int adapter, double secondsPerTest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return new PcInfo.Core.Gpu.GpuComputeResult(22700, HasFp64 ? 272 : null, 140);
    }

    public float[] ComputeCheck(int adapter, float[] x, float a, float b, int iterations) => PcInfo.Core.Gpu.GpuMath.CpuCheck(x, a, b, iterations);
}

/// <summary>Поддельные счётчики Windows для «Обзора»: память 32 ГБ, два диска, сеть - детерминированно по шагу.</summary>
public sealed class DemoSystemStats : PcInfo.Core.Overview.ISystemStatsSource
{
    private int _tick;
    public bool Disposed { get; private set; }

    public PcInfo.Core.Overview.SystemStats Read()
    {
        _tick++;
        var wave = Math.Sin(_tick / 9.0);
        return new PcInfo.Core.Overview.SystemStats(32L << 30, (long)((19.5 + 1.5 * wave) * (1L << 30)),
            new[]
            {
                new PcInfo.Core.Overview.DiskStat("0", "0 (C:)", 6 + 5 * Math.Abs(wave), 512L << 30, 954L << 30, 2e6 + 1e6 * wave, 4e6),
                new PcInfo.Core.Overview.DiskStat("1", "1 (D:)", 1, 1200L << 30, 1863L << 30, 0, 0),
            },
            new[] { new PcInfo.Core.Overview.NetStat("eth0", "Ethernet", 120e3 + 80e3 * wave, 35e3, 1_000_000_000 / 8) });
    }

    public void Dispose() => Disposed = true;
}

/// <summary>Сборка двоичных таблиц IP Helper (для поддельного источника и законов разбора).</summary>
public static class IpTableWriter
{
    private static void PutPort(Span<byte> d, int port)
    {
        d[0] = (byte)(port >> 8);
        d[1] = (byte)port;
    }

    public static byte[] Tcp4(IReadOnlyList<PortEntry> rows)
    {
        var b = new byte[4 + rows.Count * IpTables.Tcp4Row];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var s = b.AsSpan(4 + i * IpTables.Tcp4Row);
            BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)(r.State ?? TcpState.Listen));
            IPAddress.Parse(r.LocalAddress).GetAddressBytes().CopyTo(s[4..]);
            PutPort(s[8..], r.LocalPort);
            IPAddress.Parse(r.RemoteAddress ?? "0.0.0.0").GetAddressBytes().CopyTo(s[12..]);
            PutPort(s[16..], r.RemotePort ?? 0);
            BinaryPrimitives.WriteUInt32LittleEndian(s[20..], (uint)r.Pid);
        }
        return b;
    }

    public static byte[] Tcp6(IReadOnlyList<PortEntry> rows)
    {
        var b = new byte[4 + rows.Count * IpTables.Tcp6Row];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var s = b.AsSpan(4 + i * IpTables.Tcp6Row);
            IPAddress.Parse(r.LocalAddress).GetAddressBytes().CopyTo(s);
            PutPort(s[20..], r.LocalPort);
            IPAddress.Parse(r.RemoteAddress ?? "::").GetAddressBytes().CopyTo(s[24..]);
            PutPort(s[44..], r.RemotePort ?? 0);
            BinaryPrimitives.WriteUInt32LittleEndian(s[48..], (uint)(r.State ?? TcpState.Listen));
            BinaryPrimitives.WriteUInt32LittleEndian(s[52..], (uint)r.Pid);
        }
        return b;
    }

    public static byte[] Udp4(IReadOnlyList<PortEntry> rows)
    {
        var b = new byte[4 + rows.Count * IpTables.Udp4Row];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var s = b.AsSpan(4 + i * IpTables.Udp4Row);
            IPAddress.Parse(rows[i].LocalAddress).GetAddressBytes().CopyTo(s);
            PutPort(s[4..], rows[i].LocalPort);
            BinaryPrimitives.WriteUInt32LittleEndian(s[8..], (uint)rows[i].Pid);
        }
        return b;
    }

    public static byte[] Udp6(IReadOnlyList<PortEntry> rows)
    {
        var b = new byte[4 + rows.Count * IpTables.Udp6Row];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var s = b.AsSpan(4 + i * IpTables.Udp6Row);
            IPAddress.Parse(rows[i].LocalAddress).GetAddressBytes().CopyTo(s);
            PutPort(s[20..], rows[i].LocalPort);
            BinaryPrimitives.WriteUInt32LittleEndian(s[24..], (uint)rows[i].Pid);
        }
        return b;
    }
}

/// <summary>Порты и программы для кадров и законов. PID 9999 «уже завершился».</summary>
public sealed class DemoPortSource : IPortSource, IProcessInfoSource
{
    public static readonly PortEntry[] Tcp =
    {
        new(PortProto.Tcp, "0.0.0.0", 135, null, null, TcpState.Listen, 1180),
        new(PortProto.Tcp, "0.0.0.0", 445, null, null, TcpState.Listen, 4),
        new(PortProto.Tcp, "0.0.0.0", 5040, null, null, TcpState.Listen, 7420),
        new(PortProto.Tcp, "127.0.0.1", 3000, null, null, TcpState.Listen, 9999),
        new(PortProto.Tcp, "0.0.0.0", 49664, null, null, TcpState.Listen, 1020),
        new(PortProto.Tcp, "127.0.0.1", 52344, "127.0.0.1", 3000, TcpState.Established, 5512),
        new(PortProto.Tcp, "127.0.0.1", 52345, "127.0.0.1", 49664, TcpState.TimeWait, 0),
    };

    public static readonly PortEntry[] Tcp6Rows =
    {
        new(PortProto.Tcp6, "::", 135, null, null, TcpState.Listen, 1180),
        new(PortProto.Tcp6, "::", 445, null, null, TcpState.Listen, 4),
    };

    public static readonly PortEntry[] Udp =
    {
        new(PortProto.Udp, "0.0.0.0", 123, null, null, null, 2210),
        new(PortProto.Udp, "0.0.0.0", 5353, null, null, null, 6644),
        new(PortProto.Udp, "127.0.0.1", 1900, null, null, null, 2210),
    };

    public static readonly PortEntry[] Udp6Rows =
    {
        new(PortProto.Udp6, "::", 5353, null, null, null, 6644),
    };

    private static readonly Dictionary<int, ProcessInfo> Processes = new()
    {
        [1180] = new("svchost", @"C:\Windows\System32\svchost.exe"),
        [7420] = new("svchost", @"C:\Windows\System32\svchost.exe"),
        [1020] = new("lsass", null),
        [5512] = new("node", @"C:\Program Files\nodejs\node.exe"),
        [2210] = new("svchost", @"C:\Windows\System32\svchost.exe"),
        [6644] = new("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    };

    /// <summary>
    /// Отдаёт все строки, даже если просили только слушающие: так ведут себя старые системы
    /// и обрезанные ответы, а отбор - забота PortList (одна защита, а не две).
    /// </summary>
    public byte[]? TcpTable(bool ipv6, bool listenersOnly) => ipv6 ? IpTableWriter.Tcp6(Tcp6Rows) : IpTableWriter.Tcp4(Tcp);

    public byte[]? UdpTable(bool ipv6) => ipv6 ? IpTableWriter.Udp6(Udp6Rows) : IpTableWriter.Udp4(Udp);

    public ProcessInfo? Get(int pid) => Processes.TryGetValue(pid, out var p) ? p : null;
}

/// <summary>Небольшое дерево USB: контроллер, корневой хаб, клавиатура, мышь, внешний хаб с флешкой.</summary>
public sealed class DemoUsbSource : IUsbSource
{
    public IReadOnlyList<DeviceNode> Devices() => new[]
    {
        new DeviceNode(@"ACPI\PNP0A08\0", null, "PCI Express Root Complex", "System", null, true),
        new DeviceNode(@"PCI\VEN_1022&DEV_149C\1", @"ACPI\PNP0A08\0", "AMD USB 3.10 eXtensible Host Controller", "USB", null, true, Manufacturer: "AMD"),
        new DeviceNode(@"USB\ROOT_HUB30\1", @"PCI\VEN_1022&DEV_149C\1", "USB Root Hub (USB 3.0)", "USB", null, true),
        new DeviceNode(@"USB\VID_046D&PID_C52B\1", @"USB\ROOT_HUB30\1", "Logitech Unifying Receiver", "USB", null, true, UsbSpeed.Full, 98, "Logitech",
            Location: "Port_#0002.Hub_#0001", Port: new UsbPortKind(true, false, true)),
        new DeviceNode(@"HID\VID_046D&PID_C52B&MI_00\1", @"USB\VID_046D&PID_C52B\1", "HID Keyboard Device", "Keyboard", null, true),
        new DeviceNode(@"USB\VID_05E3&PID_0610\1", @"USB\ROOT_HUB30\1", "Generic USB Hub", "USB", null, true, UsbSpeed.High, 100, "Genesys Logic",
            BusName: "USB2.0 HUB", Location: "Port_#0004.Hub_#0001", Port: new UsbPortKind(false, null, true)),
        new DeviceNode(@"USB\VID_0781&PID_5581\1", @"USB\VID_05E3&PID_0610\1", "SanDisk Ultra USB Device", "DiskDrive", null, true, UsbSpeed.Super, 224, "SanDisk",
            Location: "Port_#0001.Hub_#0003"),
        new DeviceNode(@"USB\VID_1532&PID_0084\1", @"USB\ROOT_HUB30\1", "Razer DeathAdder", "HIDClass", 28, true, UsbSpeed.Full, 100, "Razer",
            Location: "Port_#0003.Hub_#0001", Port: new UsbPortKind(true, true, true)),
    };

    public IReadOnlyList<FreeUsbPort> FreePorts() => new[]
    {
        new FreeUsbPort(@"USB\ROOT_HUB30\1", 1, new UsbPortKind(true, false, true)),
        new FreeUsbPort(@"USB\ROOT_HUB30\1", 5, new UsbPortKind(true, true, true)),
    };
}

/// <summary>
/// Диск в памяти для законов теста диска: ничего не пишет на настоящий диск, время
/// «тратит» по заданной скорости через свои часы, умеет бросить исключение посреди теста.
/// </summary>
public sealed class FakeBenchFileSystem : IBenchFileSystem, IClock
{
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    public double BytesPerSecond { get; set; } = 500e6;
    public double OpLatency { get; set; } = 50e-6;
    public long Free { get; set; } = 100L << 30;
    /// <summary>Бросить IOException на этой операции (0 - не бросать).</summary>
    public long FailAtOp { get; set; }
    public long Ops { get; private set; }
    public double Seconds { get; private set; }
    public List<string> Created { get; } = new();
    public IReadOnlyCollection<string> Existing => _files;

    public IBenchFile Create(string path, long length)
    {
        if (!_files.Add(path)) throw new IOException("exists");
        Created.Add(path);
        return new File(this);
    }

    public void Delete(string path) => _files.Remove(path);
    public bool Exists(string path) => _files.Contains(path);
    public long? FreeSpace(string folder) => Free;

    private void Op(int bytes, int overlap = 1)
    {
        Ops++;
        if (FailAtOp > 0 && Ops == FailAtOp) throw new IOException("сбой устройства (поддельный)");
        Seconds += OpLatency / overlap + bytes / BytesPerSecond;
    }

    private sealed class File(FakeBenchFileSystem fs) : IBenchFile
    {
        public void PrepareBuffer(int size, int seed) { }
        public void Write(long offset, int count) => fs.Op(count);
        public void Read(long offset, int count) => fs.Op(count);
        public void Flush() { }

        /// <summary>Глубина очереди: задержки запросов перекрываются (до 8 сразу), объём - нет.</summary>
        public void RandomBatch(IReadOnlyList<long> offsets, int count, bool write, int depth)
        {
            foreach (var _ in offsets) fs.Op(count, Math.Clamp(depth, 1, 8));
        }
        public void Dispose() { }
    }
}
