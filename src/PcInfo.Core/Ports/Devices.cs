namespace PcInfo.Core.Ports;

public enum UsbSpeed { Low, Full, High, Super, SuperPlus }

/// <summary>Узел дерева устройств (Configuration Manager): кто чей родитель.</summary>
public sealed record DeviceNode(string InstanceId, string? ParentId, string Name, string? Class, int? ProblemCode, bool Present,
    UsbSpeed? Speed = null, int? MaxPowerMa = null, string? Manufacturer = null);

public interface IUsbSource
{
    IReadOnlyList<DeviceNode> Devices();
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
