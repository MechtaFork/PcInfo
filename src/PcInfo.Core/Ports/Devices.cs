namespace PcInfo.Core.Ports;

public enum UsbSpeed { Low, Full, High, Super, SuperPlus }

/// <summary>
/// Узел дерева устройств (Configuration Manager): кто чей родитель. BusName - имя, которое сообщает само
/// устройство (DEVPKEY_Device_BusReportedDeviceDesc); Location - «Port_#0003.Hub_#0001» от Windows; Port - что
/// известно о порте хаба, в который устройство включено.
/// </summary>
public sealed record DeviceNode(string InstanceId, string? ParentId, string Name, string? Class, int? ProblemCode, bool Present,
    UsbSpeed? Speed = null, int? MaxPowerMa = null, string? Manufacturer = null, string? BusName = null, string? Location = null,
    UsbPortKind? Port = null);

/// <summary>Порт хаба: умеет ли USB 3, разъём Type-C, доступен ли снаружи (null - Windows не сказал).</summary>
public sealed record UsbPortKind(bool? Usb3, bool? TypeC, bool? UserConnectable);

/// <summary>Свободный порт хаба (в него ничего не включено).</summary>
public sealed record FreeUsbPort(string HubInstanceId, int Port, UsbPortKind Kind);

public interface IUsbSource
{
    IReadOnlyList<DeviceNode> Devices();

    /// <summary>Свободные порты, которые видно (хабы с ответом на запрос порта).</summary>
    IReadOnlyList<FreeUsbPort> FreePorts() => Array.Empty<FreeUsbPort>();
}

/// <summary>
/// Подписи USB (ревью 30.10, Б6, и Алексей 25.10: «хочу видеть названия портов usb»): у устройств с общим именем
/// Windows («Составное USB устройство», «USB-устройство ввода») - имя, которое сообщает само устройство; у каждого
/// устройства - порт и хаб («порт 3, хаб 1, USB 3.x, Type-C»); поставщик драйвера в скобках - не производитель.
/// </summary>
public static class UsbNames
{
    private static readonly string[] Generic =
    {
        "составное usb устройство", "usb composite device", "usb-устройство ввода", "usb input device",
        "запоминающее устройство для usb", "usb mass storage device", "универсальный usb-концентратор", "generic usb hub",
        "hid-совместимое устройство", "hid-compliant device", "usb-устройство", "usb device", "неизвестное usb-устройство",
        "unknown usb device", "поставщик определяемых устройств", "vendor-defined device",
    };

    public static bool IsGeneric(string? name) =>
        name is not null && Generic.Any(g => name.Trim().StartsWith(g, StringComparison.OrdinalIgnoreCase));

    /// <summary>Главная подпись: у общего имени Windows - имя от устройства, если оно есть и другое.</summary>
    public static string Title(DeviceNode n)
    {
        var bus = n.BusName?.Trim();
        return IsGeneric(n.Name) && !string.IsNullOrEmpty(bus) && !string.Equals(bus, n.Name.Trim(), StringComparison.OrdinalIgnoreCase)
            ? bus
            : n.Name;
    }

    /// <summary>Имя Windows, если главной подписью стало имя от устройства (для второй строки).</summary>
    public static string? WindowsName(DeviceNode n) => Title(n) == n.Name ? null : n.Name;

    /// <summary>Производитель без «(Стандартные USB хост-контроллеры)» - это поставщик драйвера, а не устройства.</summary>
    public static string? Maker(string? m)
    {
        m = m?.Trim();
        return string.IsNullOrEmpty(m) || m.StartsWith('(') ? null : m;
    }

    /// <summary>«Port_#0003.Hub_#0001» -> (3, 1). Иначе null.</summary>
    public static (int Port, int Hub)? ParseLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(location, @"Port_#0*(\d{1,4})\.Hub_#0*(\d{1,4})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var port = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var hub = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        return port is >= 1 and <= 255 && hub is >= 0 and <= 9999 ? (port, hub) : null;
    }

    /// <summary>«порт 3, хаб 1, порт USB 3.x, Type-C»; ничего не известно - null.</summary>
    public static string? PortLabel(DeviceNode n, Lang lang)
    {
        var parts = new List<string>();
        if (ParseLocation(n.Location) is { } loc)
            parts.Add(Strings.F("Usb.PortHub", lang, loc.Port, loc.Hub));
        if (n.Port is { } k) parts.AddRange(KindParts(k, lang));
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    public static IEnumerable<string> KindParts(UsbPortKind k, Lang lang)
    {
        if (k.Usb3 is { } u3) yield return u3 ? Strings.T("Usb.Port.Usb3", lang) : Strings.T("Usb.Port.Usb2", lang);
        if (k.TypeC == true) yield return "Type-C";
    }

    /// <summary>Свободные порты хаба одной строкой: «свободны: порт 2 (порт USB 3.x), порт 4 (порт USB 2.0, Type-C)».</summary>
    public static string? FreeLine(IEnumerable<FreeUsbPort> ports, string hubId, Lang lang)
    {
        var mine = ports.Where(p => p is not null && string.Equals(p.HubInstanceId, hubId, StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.Port).Select(g => g.First()).OrderBy(p => p.Port).ToList();
        if (mine.Count == 0) return null;
        var items = mine.Select(p =>
        {
            var kind = string.Join(", ", KindParts(p.Kind, lang));
            return Strings.F("Usb.Port", lang, p.Port) + (kind.Length > 0 ? $" ({kind})" : "");
        });
        return Strings.T("Usb.Free", lang) + ": " + string.Join(", ", items);
    }
}

/// <summary>Строка дерева для окна: отступ (уровень) и узел.</summary>
/// <summary>Functions - имена спрятанных HID-коллекций узла («Клавиатура HID, HID-совместимая мышь»).</summary>
public sealed record TreeRow(int Level, DeviceNode Node, int Children, string? Functions = null);

/// <summary>
/// Дерево USB: контроллер -> хаб -> устройство. Строится из плоского списка узлов,
/// где у каждого указан родитель. Список может быть любым: родитель потерян, ссылки по
/// кругу, повторы - дерево всё равно строится, каждый узел выводится не больше одного
/// раза, глубина ограничена (закон DeviceTreeLaws).
/// </summary>
public static class DeviceTree
{
    public const int MaxDepth = 24;

    /// <summary>Узел - USB-контроллер (корень дерева): класс USB, а родитель не USB.</summary>
    public static bool IsUsbController(DeviceNode n, IReadOnlyDictionary<string, DeviceNode> byId) =>
        string.Equals(n.Class, "USB", StringComparison.OrdinalIgnoreCase)
        && !n.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)
        && (n.ParentId is null || !byId.TryGetValue(n.ParentId, out var p) || !p.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<TreeRow> Usb(IEnumerable<DeviceNode> nodes)
    {
        var byId = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
            if (n is not null && !string.IsNullOrEmpty(n.InstanceId)) byId.TryAdd(n.InstanceId, n);

        var children = new Dictionary<string, List<DeviceNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in byId.Values)
        {
            if (n.ParentId is null || string.Equals(n.ParentId, n.InstanceId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!children.TryGetValue(n.ParentId, out var list)) children[n.ParentId] = list = new();
            list.Add(n);
        }

        var roots = byId.Values.Where(n => IsUsbController(n, byId)).OrderBy(n => n.Name, StringComparer.CurrentCulture).ToList();
        var rows = new List<TreeRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Walk(DeviceNode n, int level)
        {
            if (level > MaxDepth || !seen.Add(n.InstanceId)) return;
            var all = children.TryGetValue(n.InstanceId, out var k)
                ? k.Where(c => !seen.Contains(c.InstanceId)).OrderBy(c => c.Name, StringComparer.CurrentCulture).ToList()
                : new List<DeviceNode>();
            // HID-коллекции («HID-совместимое устройство» по пять штук) не строками, а подписью
            // к своему USB-интерфейсу: дерево остаётся читаемым, ничего не теряется.
            var hid = all.Where(IsHidCollection).ToList();
            var kids = all.Where(c => !IsHidCollection(c)).ToList();
            foreach (var h in hid) seen.Add(h.InstanceId);
            var functions = hid.Count == 0 ? null : string.Join(", ", hid.Select(h => h.Name).Distinct());
            rows.Add(new TreeRow(level, n, kids.Count, functions));
            foreach (var c in kids) Walk(c, level + 1);
        }

        foreach (var r in roots) Walk(r, 0);
        return rows;
    }

    /// <summary>Корневой концентратор - часть контроллера, а не подключённое устройство (ревью 30.10, В9).</summary>
    public static bool IsRootHub(DeviceNode n) =>
        n.InstanceId.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase);

    /// <summary>Сколько подключено USB-устройств: без контроллеров и корневых концентраторов.</summary>
    public static int DeviceCount(IEnumerable<TreeRow> rows) =>
        rows.Count(r => r.Level > 0 && r.Node.InstanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) && !IsRootHub(r.Node));

    public static bool IsHidCollection(DeviceNode n) =>
        n.InstanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase);

    public static string SpeedKey(UsbSpeed s) => s switch
    {
        UsbSpeed.Low => "Usb.Speed.Low",
        UsbSpeed.Full => "Usb.Speed.Full",
        UsbSpeed.High => "Usb.Speed.High",
        UsbSpeed.Super => "Usb.Speed.Super",
        _ => "Usb.Speed.SuperPlus",
    };
}
