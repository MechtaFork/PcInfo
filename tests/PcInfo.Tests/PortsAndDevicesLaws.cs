using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Ports;
using Xunit;

namespace PcInfo.Tests;

public class PortTableLaws
{
    private static PortEntry RandomEntry(Random r, PortProto proto)
    {
        string V4() => $"{r.Next(256)}.{r.Next(256)}.{r.Next(256)}.{r.Next(256)}";
        string V6() => new System.Net.IPAddress(Enumerable.Range(0, 16).Select(_ => (byte)r.Next(256)).ToArray()).ToString();
        var tcp = proto is PortProto.Tcp or PortProto.Tcp6;
        var state = tcp ? (TcpState)r.Next(1, 13) : (TcpState?)null;
        var listen = state is null or TcpState.Listen;
        var v6 = proto is PortProto.Tcp6 or PortProto.Udp6;
        return new PortEntry(proto, v6 ? V6() : V4(), r.Next(65536), listen ? null : (v6 ? V6() : V4()), listen ? null : r.Next(65536), state, r.Next(0, 100000));
    }

    [Fact]
    public void Собранные_таблицы_читаются_обратно_без_потерь()
    {
        var r = new Random(51);
        for (var i = 0; i < 400; i++)
        {
            var n = r.Next(0, 40);
            var t4 = Enumerable.Range(0, n).Select(_ => RandomEntry(r, PortProto.Tcp)).ToList();
            var t6 = Enumerable.Range(0, n).Select(_ => RandomEntry(r, PortProto.Tcp6)).ToList();
            var u4 = Enumerable.Range(0, n).Select(_ => RandomEntry(r, PortProto.Udp)).ToList();
            var u6 = Enumerable.Range(0, n).Select(_ => RandomEntry(r, PortProto.Udp6)).ToList();
            Assert.Equal(t4, IpTables.ParseTcp4(IpTableWriter.Tcp4(t4)));
            Assert.Equal(t6, IpTables.ParseTcp6(IpTableWriter.Tcp6(t6)));
            Assert.Equal(u4, IpTables.ParseUdp4(IpTableWriter.Udp4(u4)));
            Assert.Equal(u6, IpTables.ParseUdp6(IpTableWriter.Udp6(u6)));
        }
    }

    [Fact]
    public void Обрезанные_и_мусорные_таблицы_не_роняют_и_не_выдумывают_строк()
    {
        var r = new Random(52);
        for (var i = 0; i < 20000; i++)
        {
            var b = new byte[r.Next(0, 400)];
            r.NextBytes(b);
            Assert.True(IpTables.ParseTcp4(b).Count <= Math.Max(0, (b.Length - 4) / IpTables.Tcp4Row));
            Assert.True(IpTables.ParseTcp6(b).Count <= Math.Max(0, (b.Length - 4) / IpTables.Tcp6Row));
            Assert.True(IpTables.ParseUdp4(b).Count <= Math.Max(0, (b.Length - 4) / IpTables.Udp4Row));
            Assert.True(IpTables.ParseUdp6(b).Count <= Math.Max(0, (b.Length - 4) / IpTables.Udp6Row));
        }
        // Заявлено 1000 строк, пришло две - читаются две.
        var two = IpTableWriter.Tcp4(DemoPortSource.Tcp.Take(2).ToList());
        two[0] = 0xE8; two[1] = 0x03;
        Assert.Equal(2, IpTables.ParseTcp4(two).Count);
        Assert.Empty(IpTables.ParseTcp4(null));
    }

    [Fact]
    public void Порт_в_сетевом_порядке_байт()
    {
        Assert.Equal(443, IpTables.Port(new byte[] { 0x01, 0xBB, 0, 0 }));
        Assert.Equal(65535, IpTables.Port(new byte[] { 0xFF, 0xFF, 0x12, 0x34 }));
    }

    [Fact]
    public void Слушающие_только_LISTEN_и_UDP_а_ушедший_процесс_помечен()
    {
        var demo = new DemoPortSource();
        var rows = PortList.Listening(demo, demo, Lang.Ru);
        Assert.All(rows, r => Assert.True(r.Entry.State is null or TcpState.Listen));
        Assert.Equal(DemoPortSource.Tcp.Count(t => t.State == TcpState.Listen) + DemoPortSource.Tcp6Rows.Length
                     + DemoPortSource.Udp.Length + DemoPortSource.Udp6Rows.Length, rows.Count);
        var gone = rows.Single(r => r.Entry.LocalPort == 3000);
        Assert.True(gone.Gone);
        Assert.Equal(Strings.T("Ports.Gone", Lang.Ru), gone.Program);
        Assert.Equal("System", rows.First(r => r.Entry.Pid == 4).Program);
        Assert.Equal("[::]:135", rows.First(r => r.Entry.Proto == PortProto.Tcp6).Local);
        // TCP раньше UDP, внутри - по порту.
        var tcpPorts = rows.TakeWhile(r => r.Entry.Proto is PortProto.Tcp or PortProto.Tcp6).Select(r => r.Entry.LocalPort).ToList();
        Assert.Equal(tcpPorts.OrderBy(x => x), tcpPorts);
        var conns = PortList.Connections(demo, demo, Lang.En);
        Assert.All(conns, r => Assert.NotEqual(TcpState.Listen, r.Entry.State));
        Assert.Equal("127.0.0.1:3000", conns.Single(c => c.Entry.State == TcpState.Established).Remote);
    }

    private sealed class Flaky : IPortSource, IProcessInfoSource
    {
        private int _n;
        public byte[]? TcpTable(bool ipv6, bool listenersOnly) => ++_n % 2 == 0 ? throw new Exception("таблица") : IpTableWriter.Tcp4(DemoPortSource.Tcp);
        public byte[]? UdpTable(bool ipv6) => null;
        public ProcessInfo? Get(int pid) => pid % 2 == 0 ? throw new InvalidOperationException("ушёл") : null;
    }

    [Fact]
    public void Сбой_таблицы_или_процесса_между_запросами_не_роняет()
    {
        var f = new Flaky();
        var rows = PortList.Listening(f, f, Lang.Ru);
        Assert.NotEmpty(rows);
        Assert.All(rows.Where(r => r.Entry.Pid is not (0 or 4)), r => Assert.True(r.Gone));
    }

    [Fact]
    public void Фильтр_находит_по_порту_программе_пути_и_PID()
    {
        var demo = new DemoPortSource();
        var rows = PortList.Listening(demo, demo, Lang.Ru);
        Assert.Equal(rows, PortList.Filter(rows, "  "));
        Assert.All(PortList.Filter(rows, "445"), r => Assert.Contains("445", r.Local + r.Entry.Pid));
        Assert.All(PortList.Filter(rows, "CHROME"), r => Assert.Equal("chrome", r.Program));
        Assert.NotEmpty(PortList.Filter(rows, "nodejs").Concat(PortList.Filter(PortList.Connections(demo, demo, Lang.Ru), "nodejs")));
        Assert.All(PortList.Filter(rows, "1180"), r => Assert.Equal(1180, r.Entry.Pid));
        Assert.Empty(PortList.Filter(rows, "нет-такого"));
    }
}

public class DeviceTreeLaws
{
    [Fact]
    public void Любой_граф_родителей_даёт_дерево_без_повторов_и_с_ограниченной_глубиной()
    {
        var r = new Random(61);
        for (var run = 0; run < 500; run++)
        {
            var n = r.Next(1, 80);
            var ids = Enumerable.Range(0, n).Select(i => (r.Next(4) == 0 ? @"PCI\X" : @"USB\X") + i).ToList();
            var nodes = ids.Select(id => new DeviceNode(id, r.Next(6) == 0 ? null : r.Next(5) == 0 ? "нет-такого" : ids[r.Next(n)],
                "n" + id, r.Next(3) == 0 ? "HIDClass" : "USB", null, true)).ToList();
            if (r.Next(3) == 0) nodes.Add(nodes[0]); // повтор
            var rows = DeviceTree.Usb(nodes);
            Assert.Equal(rows.Count, rows.Select(x => x.Node.InstanceId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(rows, x => Assert.InRange(x.Level, 0, DeviceTree.MaxDepth));
            for (var i = 1; i < rows.Count; i++) Assert.True(rows[i].Level <= rows[i - 1].Level + 1);
            if (rows.Count > 0) Assert.Equal(0, rows[0].Level);
        }
    }

    [Fact]
    public void Пример_дерева_контроллер_хаб_устройства_и_HID_подписью()
    {
        var rows = DeviceTree.Usb(new DemoUsbSource().Devices());
        Assert.Equal(new[] { 0, 1, 2, 3, 2, 2 }, rows.Select(r => r.Level).ToArray());
        Assert.Equal("AMD USB 3.10 eXtensible Host Controller", rows[0].Node.Name);
        Assert.DoesNotContain(rows, r => r.Node.InstanceId.StartsWith("HID", StringComparison.Ordinal));
        Assert.Equal("HID Keyboard Device", rows.Single(r => r.Node.Name.StartsWith("Logitech")).Functions);
        Assert.Equal(UsbSpeed.Super, rows.Single(r => r.Node.Name.StartsWith("SanDisk")).Node.Speed);
        var row = PcInfo.App.ViewModels.PortsViewModel.Row(rows.Single(r => r.Node.Name.StartsWith("Razer")), Lang.Ru);
        Assert.True(row.Problem);
        Assert.Contains("28", row.Details);
    }
}
