using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Ports;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Подписи USB: ревью 30.10 (Б6, В9) и Алексей 25.10 («хочу видеть названия портов usb»).</summary>
public class UsbNamesLaws
{
    private static DeviceNode Node(string id, string? parent, string name, string? bus = null, string? loc = null, UsbPortKind? port = null, string? maker = null) =>
        new(id, parent, name, "USB", null, true, Manufacturer: maker, BusName: bus, Location: loc, Port: port);

    [Fact]
    public void Общее_имя_Windows_заменяется_именем_от_устройства()
    {
        var composite = Node(@"USB\VID_046D&PID_C539\1", null, "Составное USB устройство", "USB Receiver");
        Assert.Equal("USB Receiver", UsbNames.Title(composite));
        Assert.Equal("Составное USB устройство", UsbNames.WindowsName(composite));
        var input = Node(@"USB\VID_1532&PID_0084&MI_00\1", null, "USB-устройство ввода", "Razer DeathAdder V2");
        Assert.Equal("Razer DeathAdder V2", UsbNames.Title(input));
        // Своё имя у Windows - не трогаем; имени от устройства нет или оно то же - тоже.
        var named = Node(@"USB\VID_0781\1", null, "SanDisk Ultra USB Device", "Ultra");
        Assert.Equal("SanDisk Ultra USB Device", UsbNames.Title(named));
        Assert.Null(UsbNames.WindowsName(named));
        Assert.Equal("USB Composite Device", UsbNames.Title(Node("x", null, "USB Composite Device", "  ")));
        Assert.Equal("USB Input Device", UsbNames.Title(Node("x", null, "USB Input Device", "usb input device")));
        // Поставщик драйвера в скобках - не производитель.
        Assert.Null(UsbNames.Maker("(Стандартные USB хост-контроллеры)"));
        Assert.Null(UsbNames.Maker("  "));
        Assert.Equal("Logitech", UsbNames.Maker(" Logitech "));
    }

    [Fact]
    public void Подпись_никогда_не_пустая_на_случайных_именах()
    {
        var r = new Random(331);
        var names = new[] { "Составное USB устройство", "USB-устройство ввода", "USB Mass Storage Device", "Logitech G Pro", "", "  " };
        for (var i = 0; i < 2000; i++)
        {
            var n = Node("USB\\X" + i, null, names[r.Next(names.Length)] + (r.Next(3) == 0 ? " " + r.Next(9) : ""),
                r.Next(3) == 0 ? null : names[r.Next(names.Length)]);
            var t = UsbNames.Title(n);
            Assert.NotNull(t);
            if (n.Name.Trim().Length > 0) Assert.False(string.IsNullOrWhiteSpace(t), $"«{n.Name}» / «{n.BusName}»");
            // Имя Windows и главная подпись - или одно и то же (WindowsName null), или разные.
            if (UsbNames.WindowsName(n) is { } w) Assert.NotEqual(w, t);
        }
    }

    [Fact]
    public void Порт_и_хаб_из_места_Windows()
    {
        Assert.Equal((3, 1), UsbNames.ParseLocation("Port_#0003.Hub_#0001"));
        Assert.Equal((12, 4), UsbNames.ParseLocation("port_#0012.hub_#0004"));
        foreach (var bad in new[] { null, "", "0000.0014.0000.003.000.000.000.000.000", "Port_#0000.Hub_#0001", "Port_#99999.Hub_#1", "мусор" })
            Assert.Null(UsbNames.ParseLocation(bad));
        var n = Node("USB\\A", null, "Mouse", loc: "Port_#0002.Hub_#0003", port: new UsbPortKind(true, true, true));
        Assert.Equal("порт 2, хаб 3, разъём USB 3.x, Type-C", UsbNames.PortLabel(n, Lang.Ru));
        Assert.Equal("port 2, hub 3, USB 3.x port, Type-C", UsbNames.PortLabel(n, Lang.En));
        Assert.Equal("разъём USB 2.0", UsbNames.PortLabel(n with { Location = null, Port = new UsbPortKind(false, null, null) }, Lang.Ru));
        Assert.Null(UsbNames.PortLabel(n with { Location = null, Port = null }, Lang.Ru));
        // На случайных строках разбор не падает и даёт только разумные номера.
        var r = new Random(332);
        for (var i = 0; i < 3000; i++)
        {
            var s = $"Port_#{r.Next(-5, 100000):D4}.Hub_#{r.Next(-5, 100000):D4}" + (r.Next(2) == 0 ? "" : PcInfo.Tests.Support.Gen.Str(r));
            if (UsbNames.ParseLocation(s) is { } p)
            {
                Assert.InRange(p.Port, 1, 255);
                Assert.InRange(p.Hub, 0, 9999);
            }
        }
    }

    [Fact]
    public void Свободные_порты_хаба_одной_строкой_без_повторов()
    {
        var free = new[]
        {
            new FreeUsbPort("HUB1", 4, new UsbPortKind(false, true, true)),
            new FreeUsbPort("HUB1", 2, new UsbPortKind(true, null, true)),
            new FreeUsbPort("hub1", 2, new UsbPortKind(true, null, true)), // повтор
            new FreeUsbPort("HUB2", 1, new UsbPortKind(null, null, null)),
        };
        Assert.Equal("свободны: порт 2 (разъём USB 3.x), порт 4 (разъём USB 2.0, Type-C)", UsbNames.FreeLine(free, "HUB1", Lang.Ru));
        Assert.Equal("free: port 1", UsbNames.FreeLine(free, "HUB2", Lang.En));
        Assert.Null(UsbNames.FreeLine(free, "HUB3", Lang.Ru));
    }

    // В9: «20 устройств» считал и корневые концентраторы.
    [Fact]
    public void Счётчик_устройств_без_контроллеров_и_корневых_концентраторов()
    {
        var nodes = new[]
        {
            new DeviceNode(@"PCI\VEN_1022&DEV_149C\1", null, "Host Controller", "USB", null, true),
            new DeviceNode(@"USB\ROOT_HUB30\1", @"PCI\VEN_1022&DEV_149C\1", "Root Hub", "USB", null, true),
            new DeviceNode(@"USB\VID_1\1", @"USB\ROOT_HUB30\1", "Mouse", "USB", null, true),
            new DeviceNode(@"USB\VID_2\1", @"USB\ROOT_HUB30\1", "Hub", "USB", null, true),
            new DeviceNode(@"USB\VID_3\1", @"USB\VID_2\1", "Disk", "USB", null, true),
        };
        var rows = DeviceTree.Usb(nodes);
        Assert.Equal(3, DeviceTree.DeviceCount(rows));
        var vm = new PortsViewModel(PcInfo.Tests.Support.UiHarness.Services(PcInfo.Tests.Support.Fixtures.Sources("pc-home.json")));
        try
        {
            vm.SetData(rows, Array.Empty<PortRow>());
            Assert.Equal(PcInfo.App.Services.Loc.Instance.Lang == Lang.Ru ? "3 устройства" : "3 devices", vm.UsbCount);
            foreach (var (n, ru) in new[] { (1L, "1 устройство"), (2, "2 устройства"), (5, "5 устройств"), (11, "11 устройств"), (12, "12 устройств"),
                (21, "21 устройство"), (22, "22 устройства"), (0, "0 устройств"), (111, "111 устройств"), (104, "104 устройства") })
                Assert.Equal(ru, Units.Plural(n, Lang.Ru, "устройство", "устройства", "устройств", "device", "devices"));
            Assert.Equal("1 device", Units.Plural(1, Lang.En, "", "", "", "device", "devices"));
            Assert.Equal("7 devices", Units.Plural(7, Lang.En, "", "", "", "device", "devices"));
        }
        finally { vm.Detach(); }
    }

    [Fact]
    public void Строка_дерева_показывает_имя_устройства_порт_и_имя_Windows()
    {
        var rows = DeviceTree.Usb(new[]
        {
            new DeviceNode(@"PCI\VEN_1022&DEV_149C\1", null, "AMD USB 3.10 Host Controller", "USB", null, true, Manufacturer: "(Стандартные USB хост-контроллеры)"),
            new DeviceNode(@"USB\ROOT_HUB30\1", @"PCI\VEN_1022&DEV_149C\1", "Корневой USB-концентратор (USB 3.0)", "USB", null, true),
            Node(@"USB\VID_046D&PID_C539\1", @"USB\ROOT_HUB30\1", "Составное USB устройство", "USB Receiver", "Port_#0003.Hub_#0001",
                new UsbPortKind(true, false, true), "Logitech"),
        });
        var free = new[] { new FreeUsbPort(@"USB\ROOT_HUB30\1", 5, new UsbPortKind(true, true, true)) };
        var ctrl = PortsViewModel.Row(rows[0], Lang.Ru);
        Assert.DoesNotContain("(", ctrl.Details);
        var dev = PortsViewModel.Row(rows[2], Lang.Ru);
        Assert.Equal("USB Receiver", dev.Name);
        Assert.Contains("порт 3, хаб 1", dev.Details);
        Assert.Contains("Составное USB устройство", dev.Details);
        Assert.Contains("Logitech", dev.Details);
        var hub = PortsViewModel.Row(rows[1], Lang.Ru, free);
        Assert.Contains("свободны: порт 5", hub.Details);
    }
}
