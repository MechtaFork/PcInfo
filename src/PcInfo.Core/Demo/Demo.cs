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

    /// <summary>Сколько раз сцену показывали в окне (законы «показ не меняет баллы»).</summary>
    public int Shown { get; private set; }

    public IReadOnlyList<double> RenderScene(int adapter, PcInfo.Core.Gpu.SceneRequest req, CancellationToken ct, Action<double>? onFrame = null, PcInfo.Core.Gpu.ISceneView? view = null)
    {
        if (adapter > 1) throw new PcInfo.Core.Gpu.GpuUnavailableException("adapter " + adapter);
        if (req.Scene is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(req));
        Renders++;
        if (view is { IsOpen: true }) { Shown++; _ = view.Overlay(500, 2); }
        var (scene, seconds, load) = (req.Scene, req.Seconds, req.Load);
        // кадр тяжелее с разрешением: 1080p - 2 мс (сцена 0), 1440p - в 1,78 раза дольше
        var ms = (2.0 + scene) * Math.Max(1, (double)req.Width * req.Height / (1920 * 1080));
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

    /// <summary>Трассировка: та же, что на процессоре, в маленьком разрешении (числа - как у видеокарты в 50 раз быстрее).</summary>
    public PcInfo.Core.Gpu.RayResult RayTrace(int adapter, PcInfo.Core.Gpu.RayRequest req, CancellationToken ct, Action<PcInfo.Core.Gpu.RayImage>? onImage = null)
    {
        if (adapter > 1) throw new PcInfo.Core.Gpu.GpuUnavailableException("adapter " + adapter);
        var r = PcInfo.Core.Gpu.RayTracer.RenderCpu(req with { MaxSamplesPerPixel = Math.Min(req.MaxSamplesPerPixel, 4) }, 2, ct, onImage);
        return r with { Samples = r.Samples * 50 };
    }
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
            new[] { new PcInfo.Core.Overview.NetStat("eth0", "Ethernet", 120e3 + 80e3 * wave, 35e3, 1_000_000_000 / 8) })
        {
            Extra = Extra(wave),
        };
    }

    /// <summary>Подробности как в Диспетчере задач для кадров и законов: части памяти, движки и память видеокарты, отклик, адреса.</summary>
    public static PcInfo.Core.Overview.PerfExtra Extra(double wave)
    {
        const string gpu = "luid_0x00000000_0x0000d1e2_phys_0";
        var engines = new List<PcInfo.Core.Tasks.GpuEngineSample>
        {
            new(4120, gpu, 0, "3D", 9 + 6 * Math.Abs(wave)), new(5208, gpu, 0, "3D", 3), new(4120, gpu, 1, "Copy", 1.5),
            new(6110, gpu, 3, "VideoDecode", 14 + 4 * wave), new(6110, gpu, 4, "VideoEncode", 0),
        };
        var free = (long)((19.5 + 1.5 * wave) * (1L << 30));
        return new PcInfo.Core.Overview.PerfExtra(
            new PcInfo.Core.Overview.MemoryDetail(32L << 30, free, 21L << 30, 37L << 30, 15L << 30, 612L << 20, 418L << 20,
                350L << 20, free - (4L << 30), 4L << 30, 32L << 30 | 0, 820L << 20),
            new PcInfo.Core.Overview.SystemCounts(312, 4410, 151200, 3 * 86400 + 4 * 3600 + 25 * 60 + 7, true),
            engines,
            new[] { new PcInfo.Core.Tasks.GpuAdapterMemory(gpu, (long)(2.5 * (1L << 30)), 210L << 20) },
            new Dictionary<string, string> { [gpu] = "NVIDIA GeForce RTX 5060 Ti" },
            new Dictionary<string, double> { ["0"] = 0.4, ["1"] = 7.9 },
            new Dictionary<string, string> { ["eth0"] = "192.0.2.15, 2001:db8::15" });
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

/// <summary>
/// Поддельный тест видео для законов и кадров: видеоблок кодирует 4K за 8 мс на кадр, процессор - за 14 мс; декодирует
/// 700 кадров в секунду на всех потоках вместе (9 потоков по 78 - не успевают за 60? успевают), процессор - 120.
/// </summary>
public sealed class FakeVideoBench : PcInfo.Core.Video.IVideoBench
{
    public bool HasHw { get; set; } = true;
    public bool SwHevc { get; set; } = true;
    public int Encodes { get; private set; }

    public PcInfo.Core.Video.VideoCaps Caps() => HasHw
        ? new(new[] { "NVIDIA H.264 Encoder MFT" }, new[] { "NVIDIA HEVC Encoder MFT" }, new[] { "NVIDIA GeForce RTX 5060 Ti (DXVA)" }, new[] { "NVIDIA GeForce RTX 5060 Ti (DXVA)" }, SwHevc)
        : new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), SwHevc);

    public PcInfo.Core.Video.EncodeResult Encode(PcInfo.Core.Video.EncodeRequest req, CancellationToken ct, IProgress<double>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        if (req.Engine == PcInfo.Core.Video.VideoEngine.Gpu && !HasHw) throw new PcInfo.Core.Video.VideoUnavailableException("no hardware encoder");
        if (req.Engine == PcInfo.Core.Video.VideoEngine.Cpu && req.Codec == PcInfo.Core.Video.VideoCodec.Hevc && !SwHevc)
            throw new PcInfo.Core.Video.VideoUnavailableException("no software HEVC");
        Encodes++;
        File.WriteAllBytes(req.OutPath, new byte[] { 0, 0, 0, 1 });
        progress?.Report(1);
        var ms = req.Engine == PcInfo.Core.Video.VideoEngine.Gpu ? 8.0 : 14.0;
        return new(req.Frames, req.Frames * ms / 1000, 4);
    }

    public PcInfo.Core.Video.VideoInfo Probe(string path) =>
        File.Exists(path) ? new("H.264", 3840, 2160, 60) : throw new PcInfo.Core.Video.VideoUnavailableException("open: " + path);

    public PcInfo.Core.Video.DecodeResult Decode(string path, int streams, PcInfo.Core.Video.VideoEngine engine, double seconds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = Probe(path);
        if (engine == PcInfo.Core.Video.VideoEngine.Gpu && !HasHw) throw new PcInfo.Core.Video.VideoUnavailableException("no DXVA");
        var total = engine == PcInfo.Core.Video.VideoEngine.Gpu ? 700.0 : 120.0;
        return new(streams, Enumerable.Repeat(total / streams, streams).ToList(), Math.Max(seconds, 0.001),
            engine == PcInfo.Core.Video.VideoEngine.Gpu ? 95 : null);
    }
}

/// <summary>
/// Прогоны для кадров README и законов вида (этап 10): у каждого теста прошлый и этот прогон с правдоподобными числами
/// ПК уровня Ryzen 7 5700X + RTX 5060 Ti, чтобы таблицы и карточка общего балла были заполнены.
/// </summary>
public static class DemoBench
{
    private static Dictionary<string, double> Scale(Dictionary<string, double> m, double k) =>
        m.ToDictionary(kv => kv.Key, kv => kv.Key.Contains("latency") || kv.Key.Contains("drop") || kv.Key.Contains("temp") || kv.Key.EndsWith(".ms") ? kv.Value / k : kv.Value * k);

    public static IReadOnlyList<PcInfo.Core.Bench.BenchRecord> Records(DateTime now)
    {
        var tests = new (string Id, Dictionary<string, double> M)[]
        {
            ("cpu.stress.mixed", new() { ["cpu.clock.start"] = 4650, ["cpu.clock.end"] = 4430, ["cpu.drop"] = 4.7, ["cpu.temp.max"] = 78.5, ["cpu.power.max"] = 88, ["cpu.ops"] = 2.1e9 }),
            ("cpu.score", new() { ["score.int.1"] = 1012, ["score.int.n"] = 12450, ["score.float.1"] = 998, ["score.float.n"] = 10870, ["score.deflate.1"] = 1005, ["score.deflate.n"] = 9800,
                ["score.aes.1"] = 1001, ["score.aes.n"] = 6100, ["score.sha256.1"] = 997, ["score.sha256.n"] = 14100, ["score.sort.1"] = 1003, ["score.sort.n"] = 10400 }),
            ("mem.cache", new() { ["mem.l1.read"] = 3.1e11, ["mem.l1.write"] = 1.6e11, ["mem.l1.copy"] = 1.5e11, ["mem.l1.latency"] = 0.9, ["mem.l2.read"] = 1.2e11, ["mem.l2.write"] = 7e10,
                ["mem.l2.copy"] = 8e10, ["mem.l2.latency"] = 2.6, ["mem.l3.read"] = 6e10, ["mem.l3.write"] = 4e10, ["mem.l3.copy"] = 4.5e10, ["mem.l3.latency"] = 10.2,
                ["mem.ram.read"] = 3.8e10, ["mem.ram.write"] = 2.1e10, ["mem.ram.copy"] = 2.0e10, ["mem.ram.latency"] = 78.5 }),
            ("mem.bench", new() { ["mem.read"] = 3.6e10, ["mem.write"] = 2.0e10, ["mem.copy"] = 1.9e10, ["mem.latency"] = 82.5, ["mem.errors"] = 0 }),
            ("mem.stability", new() { ["mem.checked"] = 4L << 30, ["mem.passes"] = 2, ["mem.errors"] = 0 }),
            ("disk", new() { ["disk.seq.read"] = 3.4e9, ["disk.seq.write"] = 3.1e9, ["disk.rnd.read"] = 70e6, ["disk.rnd.write"] = 210e6, ["disk.rnd.read.iops"] = 17000,
                ["disk.rnd.write.iops"] = 51000, ["disk.rnd.q32.read"] = 1.6e9, ["disk.rnd.q32.write"] = 1.3e9, ["disk.rnd.q32.read.iops"] = 390000, ["disk.rnd.q32.write.iops"] = 320000 }),
            ("timer.latency", new() { ["timer.jitter.ms"] = 0.42, ["timer.jitter.p99.ms"] = 1.31, ["timer.jitter.max.ms"] = 2.05, ["thread.missed"] = 3, ["thread.gap.max.ms"] = 0.41,
                ["dpc.mean.ms"] = 0.012, ["dpc.p99.ms"] = 0.085, ["dpc.max.ms"] = 0.312, ["dpc.count"] = 41200 }),
            ("gpu.stress", new() { ["gpu.stress.fps"] = 47, ["gpu.temp.max"] = 66, ["gpu.power.max"] = 178 }),
            ("gpu.3d", new() { ["gpu.city.1080.fps"] = 221, ["gpu.city.1080.low"] = 190, ["gpu.cubes.1080.fps"] = 305, ["gpu.cubes.1080.low"] = 262, ["gpu.particles.1080.fps"] = 452,
                ["gpu.particles.1080.low"] = 380, ["gpu.city.1440.fps"] = 126, ["gpu.city.1440.low"] = 110, ["gpu.cubes.1440.fps"] = 228, ["gpu.cubes.1440.low"] = 196,
                ["gpu.particles.1440.fps"] = 316, ["gpu.particles.1440.low"] = 270 }),
            ("gpu.compute", new() { ["gpu.fp32"] = 22700, ["gpu.fp64"] = 355, ["gpu.mem"] = 412 }),
            ("rt", new() { ["rt.cpu.msps"] = 9.5, ["rt.cpu.seconds"] = 15, ["rt.gpu.msps"] = 8600, ["rt.gpu.seconds"] = 15 }),
            ("video.dec", new() { ["video.dec.gpu.1.fps"] = 722, ["video.dec.gpu.1.drop"] = 0, ["video.dec.gpu.1.load"] = 96, ["video.dec.gpu.4.fps"] = 188, ["video.dec.gpu.4.drop"] = 0,
                ["video.dec.gpu.4.load"] = 98, ["video.dec.gpu.9.fps"] = 73, ["video.dec.gpu.9.drop"] = 0, ["video.dec.gpu.9.load"] = 91, ["video.dec.cpu.1.fps"] = 124, ["video.dec.cpu.1.drop"] = 0 }),
            ("video.enc", new() { ["video.enc.h264.cpu"] = 73.6, ["video.enc.h264.gpu"] = 117, ["video.enc.hevc.cpu"] = 21.4, ["video.enc.hevc.gpu"] = 156 }),
        };
        var list = new List<PcInfo.Core.Bench.BenchRecord>();
        var old = now.AddDays(-1).AddHours(-2);
        foreach (var (id, m) in tests) list.Add(new(id, old, Scale(m, 0.97)));
        var full = new Dictionary<string, double>();
        foreach (var (_, m) in tests) foreach (var (k, v) in m) full[k] = v;
        var oldFull = PcInfo.Core.Bench.Points.Derive(Scale(full, 0.97));
        list.Add(new(PcInfo.Core.Bench.ScoreCard.FullId, old.AddMinutes(10), oldFull, oldFull["pts.total"]));
        foreach (var (id, m) in tests) list.Add(new(id, now, m));
        var newFull = PcInfo.Core.Bench.Points.Derive(full);
        list.Add(new(PcInfo.Core.Bench.ScoreCard.FullId, now.AddMinutes(10), newFull, newFull["pts.total"]));
        return list;
    }
}


/// <summary>
/// Поддельный диспетчер задач для законов и кадров: процессы с деревом и группами, автозагрузка, службы, сеанс, движки
/// видеокарты. Время снимков идёт по секунде, время ЦП растёт - проценты не нули. Ничего настоящего не трогает.
/// </summary>
public sealed class DemoTaskSource : PcInfo.Core.Tasks.ITaskSource
{
    private int _tick;
    private static readonly DateTime T0 = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>Убитые «пустышки» исчезают из следующего снимка (законы действий).</summary>
    public HashSet<int> Gone { get; } = new();

    public static readonly (int Pid, int Parent, string Name, string? Path, int Session, double CpuShare, long MemMb, int Threads)[] Procs =
    {
        (0, 0, "System Idle Process", null, 0, 0, 0, 16),
        (4, 0, "System", null, 0, 0.004, 1, 260),
        (612, 4, "smss.exe", @"C:\Windows\System32\smss.exe", 0, 0, 1, 2),
        (708, 700, "csrss.exe", @"C:\Windows\System32\csrss.exe", 0, 0.001, 3, 12),
        (980, 876, "lsass.exe", @"C:\Windows\System32\lsass.exe", 0, 0.001, 12, 9),
        (1180, 876, "svchost.exe", @"C:\Windows\System32\svchost.exe", 0, 0.002, 24, 20),
        (1324, 876, "svchost.exe", @"C:\Windows\System32\svchost.exe", 0, 0.001, 9, 7),
        (1610, 1520, "dwm.exe", @"C:\Windows\System32\dwm.exe", 1, 0.012, 140, 24),
        (3990, 3900, "explorer.exe", @"C:\Windows\explorer.exe", 1, 0.006, 160, 90),
        (4120, 3990, "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 1, 0.031, 420, 48),
        (4188, 4120, "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 1, 0.012, 260, 22),
        (4204, 4120, "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 1, 0.004, 120, 16),
        (5208, 3990, "PcInfo.exe", @"D:\Apps\PcInfo\PcInfo.exe", 1, 0.018, 210, 30),
        (6110, 3990, "vlc.exe", @"C:\Program Files\VideoLAN\VLC\vlc.exe", 1, 0.024, 180, 35),
        (7002, 3990, "OneDrive.exe", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe", 1, 0.002, 95, 28),
        (7310, 1180, "SearchHost.exe", @"C:\Windows\SystemApps\SearchHost.exe", 1, 0, 70, 30),
        (8120, 3990, "steam.exe", @"C:\Program Files (x86)\Steam\steam.exe", 1, 0.003, 150, 60),
    };

    /// <summary>Окна видны у этих PID (группа «Приложения»).</summary>
    public static readonly int[] Windows = { 3990, 4120, 5208, 6110 };

    public PcInfo.Core.Tasks.ProcSnapshot Take()
    {
        var t = ++_tick;
        var list = Procs.Where(p => !Gone.Contains(p.Pid)).Select(p => new PcInfo.Core.Tasks.ProcSample(p.Pid, p.Parent, p.Name, p.Path,
            (long)(p.CpuShare * 16 * 1e7 * t * (1 + 0.2 * Math.Sin(t + p.Pid))), p.MemMb << 20, (p.MemMb + 20) << 20,
            (long)(p.MemMb * 1e5 * t), (long)(p.MemMb * 4e4 * t), p.Threads, p.Threads * 14, p.Session, 8, T0.AddMinutes(p.Pid / 100.0))).ToList();
        return new PcInfo.Core.Tasks.ProcSnapshot(t, list, 16);
    }

    public PcInfo.Core.Tasks.ProcExtra Extra(PcInfo.Core.Tasks.ProcSample s) =>
        new(s.SessionId == 0 ? "SYSTEM" : "demo", s.Path is null ? null : "\"" + s.Path + "\"" + (s.Name == "chrome.exe" ? " --type=renderer" : ""), s.Name == "steam.exe" ? "x86" : "x64");

    public IReadOnlySet<int> WindowPids() => Windows.ToHashSet();

    public List<PcInfo.Core.Tasks.StartupItem> StartupItems { get; } = new()
    {
        new("OneDrive", "\"C:\\Program Files\\Microsoft OneDrive\\OneDrive.exe\" /background", PcInfo.Core.Tasks.StartupScope.UserRun, true, "Microsoft Corporation", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe"),
        new("Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", PcInfo.Core.Tasks.StartupScope.UserRun, false, "Valve Corporation", @"C:\Program Files (x86)\Steam\steam.exe"),
        new("SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe", PcInfo.Core.Tasks.StartupScope.MachineRun, true, "Microsoft Corporation", @"C:\Windows\system32\SecurityHealthSystray.exe"),
        new("Notes", @"C:\Users\Public\Notes.lnk", PcInfo.Core.Tasks.StartupScope.UserFolder, true, null, @"C:\Users\Public\Notes.lnk"),
    };

    public IReadOnlyList<PcInfo.Core.Tasks.StartupItem> Startup() => StartupItems;

    public IReadOnlyList<PcInfo.Core.Tasks.ServiceItem> Services() => new PcInfo.Core.Tasks.ServiceItem[]
    {
        new("AudioSrv", "Windows Audio", PcInfo.Core.Tasks.ServiceState.Running, PcInfo.Core.Tasks.ServiceStart.Auto, 1324, "LocalServiceNetworkRestricted"),
        new("BITS", "Background Intelligent Transfer Service", PcInfo.Core.Tasks.ServiceState.Stopped, PcInfo.Core.Tasks.ServiceStart.Manual, 0, "netsvcs"),
        new("Spooler", "Print Spooler", PcInfo.Core.Tasks.ServiceState.Running, PcInfo.Core.Tasks.ServiceStart.Auto, 1180, null),
        new("wuauserv", "Windows Update", PcInfo.Core.Tasks.ServiceState.Stopped, PcInfo.Core.Tasks.ServiceStart.Manual, 0, "netsvcs"),
        new("XblGameSave", "Xbox Live Game Save", PcInfo.Core.Tasks.ServiceState.Stopped, PcInfo.Core.Tasks.ServiceStart.Disabled, 0, "netsvcs"),
    };

    public IReadOnlyList<PcInfo.Core.Tasks.UserSession> Sessions() => new[] { new PcInfo.Core.Tasks.UserSession(1, "demo", "Active") };

    public IReadOnlyList<PcInfo.Core.Tasks.GpuEngineSample> GpuEngines() => DemoSystemStats.Extra(Math.Sin(_tick / 9.0)).Engines;
}

/// <summary>
/// Сборка shell items (обратное к ShellItems.Parse): для законов разбора и демо-истории папок в кадрах. Формат - как пишет
/// Windows: размер, тип, данные; папка - с блоком расширения BEEF0004 нужной версии.
/// </summary>
public static class ShellItemWriter
{
    private static byte[] Item(byte type, IEnumerable<byte> data)
    {
        var body = data.ToArray();
        var r = new byte[3 + body.Length];
        BitConverter.GetBytes((ushort)r.Length).CopyTo(r, 0);
        r[2] = type;
        body.CopyTo(r, 3);
        return r;
    }

    public static byte[] Root(Guid g) => Item(0x1F, new byte[] { 0x50 }.Concat(g.ToByteArray()));

    public static byte[] Drive(string letterColonSlash) => Item(0x2F, System.Text.Encoding.ASCII.GetBytes(letterColonSlash).Concat(new byte[20 - letterColonSlash.Length]));

    public static byte[] Folder(string name, string? shortName = null, DateTime? modified = null, DateTime? created = null, DateTime? accessed = null,
        long mft = 0, int seq = 0, int version = 9, bool file = false, uint size = 0)
    {
        var sn = shortName ?? (name.Length <= 12 && name.All(c => c < 0x80) ? name.ToUpperInvariant() : "LONGNA~1");
        var data = new List<byte> { 0 };
        data.AddRange(BitConverter.GetBytes(size));
        data.AddRange(modified is { } m ? PcInfo.Core.ShellBags.ShellItems.DosBytes(m) : new byte[4]);
        data.AddRange(BitConverter.GetBytes((ushort)(file ? 0x20 : 0x10)));
        data.AddRange(System.Text.Encoding.Latin1.GetBytes(sn));
        data.Add(0);
        if ((3 + data.Count) % 2 == 1) data.Add(0);
        var nameAt = version >= 9 ? 46 : version >= 8 ? 42 : version >= 7 ? 38 : 20;
        var ext = new byte[nameAt];
        BitConverter.GetBytes((ushort)version).CopyTo(ext, 2);
        BitConverter.GetBytes(0xBEEF0004u).CopyTo(ext, 4);
        if (created is { } c) PcInfo.Core.ShellBags.ShellItems.DosBytes(c).CopyTo(ext, 8);
        if (accessed is { } a) PcInfo.Core.ShellBags.ShellItems.DosBytes(a).CopyTo(ext, 12);
        ext[16] = 0x2E;
        if (version >= 7 && nameAt >= 28)
        {
            BitConverter.GetBytes((uint)(mft & 0xFFFFFFFF)).CopyTo(ext, 20);
            BitConverter.GetBytes((ushort)(mft >> 32)).CopyTo(ext, 24);
            BitConverter.GetBytes((ushort)seq).CopyTo(ext, 26);
        }
        var block = ext.Concat(System.Text.Encoding.Unicode.GetBytes(name)).Concat(new byte[] { 0, 0, 0, 0 }).ToArray(); // имя, конец, смещение блока
        BitConverter.GetBytes((ushort)block.Length).CopyTo(block, 0);
        data.AddRange(block);
        return Item((byte)(file ? 0x32 : 0x31), data);
    }

    public static byte[] Network(string unc) => Item(0x41, new byte[] { 0, 0x80 }.Concat(System.Text.Encoding.ASCII.GetBytes(unc)).Concat(new byte[] { 0, 0 }));

    public static byte[] Uri(string uri) => Item(0x61, new byte[] { 0x80, 0, 0, 0, 0 }.Concat(System.Text.Encoding.Unicode.GetBytes(uri)).Concat(new byte[] { 0, 0 }));

    public static byte[] Device(string name) => Item(0x00, new byte[] { 0, 0, 0, 0, 0 }.Concat(System.Text.Encoding.Unicode.GetBytes(name)).Concat(new byte[] { 0, 0 }));

    public static byte[] Delegate(string name, DateTime? modified = null)
    {
        var inner = Folder(name, modified: modified);
        return Item(0x74, new byte[] { 0, 0, 0, (byte)'C', (byte)'F', (byte)'S', (byte)'F' }.Concat(inner));
    }

    public static byte[] Mru(params int[] order) => order.Concat(new[] { -1 }).SelectMany(BitConverter.GetBytes).ToArray();
}

/// <summary>Демо-история папок для кадров и законов страницы (ничего настоящего): диски, флешка, сеть, архив, телефон, удалённая папка.</summary>
public sealed class DemoShellBags : PcInfo.Core.ShellBags.IShellBagSource
{
    public static readonly DateTime T0 = new(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc);

    public static PcInfo.Core.ShellBags.MemNode Tree()
    {
        var root = new PcInfo.Core.ShellBags.MemNode("BagMRU", T0);
        void Add(PcInfo.Core.ShellBags.MemNode parent, int n, byte[] item, DateTime lw, int slot) =>
            (parent.Values[n.ToString()], parent.Child(n.ToString(), lw).Values["NodeSlot"]) = (item, slot);
        var pc = new Guid("20D04FE0-3AEA-1069-A2D8-08002B30309D");
        Add(root, 0, ShellItemWriter.Root(pc), T0.AddMinutes(-5), 1);
        Add(root, 1, ShellItemWriter.Network(@"\\nas\media"), T0.AddDays(-3), 2);
        Add(root, 2, ShellItemWriter.Root(new Guid("374DE290-123F-4565-9164-39C4925E467B")), T0.AddDays(-1), 3);
        Add(root, 3, ShellItemWriter.Device("Phone - Internal storage"), T0.AddDays(-9), 4);
        root.Values["MRUListEx"] = ShellItemWriter.Mru(0, 2, 1, 3);
        var pcNode = root.Child("0");
        Add(pcNode, 0, ShellItemWriter.Drive(@"C:\"), T0.AddMinutes(-5), 5);
        Add(pcNode, 1, ShellItemWriter.Drive(@"D:\"), T0.AddDays(-2), 6);
        Add(pcNode, 2, ShellItemWriter.Drive(@"E:\"), T0.AddDays(-6), 7);
        pcNode.Values["MRUListEx"] = ShellItemWriter.Mru(0, 1, 2);
        var c = pcNode.Child("0");
        Add(c, 0, ShellItemWriter.Folder("Projects", modified: T0.AddDays(-1), created: T0.AddDays(-200), accessed: T0.AddMinutes(-5), mft: 51234, seq: 3), T0.AddMinutes(-5), 8);
        Add(c, 1, ShellItemWriter.Folder("Games", modified: T0.AddDays(-20), created: T0.AddDays(-400), mft: 6012, seq: 1), T0.AddDays(-4), 9);
        c.Values["MRUListEx"] = ShellItemWriter.Mru(0, 1);
        var proj = c.Child("0");
        Add(proj, 0, ShellItemWriter.Folder("PcInfo", modified: T0.AddHours(-2), created: T0.AddDays(-50), mft: 81234, seq: 7), T0.AddMinutes(-5), 10);
        Add(proj, 1, ShellItemWriter.Folder("Sources.zip", file: true, size: 1 << 20, modified: T0.AddDays(-8)), T0.AddDays(-8), 11);
        proj.Values["MRUListEx"] = ShellItemWriter.Mru(0, 1);
        Add(proj.Child("1"), 0, ShellItemWriter.Folder("docs", modified: T0.AddDays(-8)), T0.AddDays(-8), 12);
        proj.Child("1").Values["MRUListEx"] = ShellItemWriter.Mru(0);
        var d = pcNode.Child("1");
        Add(d, 0, ShellItemWriter.Folder("Photos 2025", shortName: "PHOTOS~1", modified: T0.AddDays(-30), mft: 777, seq: 2), T0.AddDays(-2), 13);
        d.Values["MRUListEx"] = ShellItemWriter.Mru(0);
        var e = pcNode.Child("2");
        Add(e, 0, ShellItemWriter.Folder("Backup", modified: T0.AddDays(-6)), T0.AddDays(-6), 14);
        e.Values["MRUListEx"] = ShellItemWriter.Mru(0);
        var nas = root.Child("1");
        Add(nas, 0, ShellItemWriter.Folder("Music", modified: T0.AddDays(-3)), T0.AddDays(-3), 15);
        nas.Values["MRUListEx"] = ShellItemWriter.Mru(0);
        return root;
    }

    public IReadOnlyList<PcInfo.Core.ShellBags.BagRoot> Live() =>
        new[] { new PcInfo.Core.ShellBags.BagRoot("UsrClass", @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\BagMRU", Tree(), true) };

    /// <summary>Есть ли папка в демо: «D:\Photos 2025» удалена, остальное на месте.</summary>
    public static bool Exists(string path) => !path.StartsWith(@"D:\Photos", StringComparison.OrdinalIgnoreCase);

    public static bool Removable(string root) => root.StartsWith("E:", StringComparison.OrdinalIgnoreCase);
}
