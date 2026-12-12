using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PcInfo.Core.ShellBags;

/// <summary>Ключ реестра для разбора: живой реестр (Platform), куст из файла (RegfHive) или свой в законах.</summary>
public interface IRegNode
{
    string Name { get; }
    DateTime? LastWriteUtc { get; }
    IEnumerable<string> ValueNames { get; }
    object? Value(string name);
    IEnumerable<IRegNode> SubKeys { get; }
}

/// <summary>Ключ в памяти (законы, кадры, кусты из файла).</summary>
public sealed class MemNode : IRegNode
{
    public MemNode(string name, DateTime? lastWriteUtc = null) { Name = name; LastWriteUtc = lastWriteUtc; }
    public string Name { get; }
    public DateTime? LastWriteUtc { get; set; }
    public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MemNode> Children { get; } = new();
    public IEnumerable<string> ValueNames => Values.Keys;
    public object? Value(string name) => Values.TryGetValue(name, out var v) ? v : null;
    public IEnumerable<IRegNode> SubKeys => Children;

    public MemNode Child(string name, DateTime? lw = null)
    {
        var c = Children.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (c is null) Children.Add(c = new MemNode(name, lw));
        return c;
    }
}

/// <summary>Где лежит папка сейчас: есть, нет на диске, съёмный диск, сеть, не проверялось.</summary>
public enum FolderPresence { Unknown, Exists, Missing, Removable, Network }

/// <summary>
/// Запись истории папок: путь, восстановленный по цепочке ключей BagMRU, разобранный shell item, место в MRU (0 - открыта
/// последней среди соседей), время ключа и (у первой в MRU) время последнего открытия, сырые байты, ключ реестра.
/// </summary>
public sealed record BagEntry(string Source, string KeyPath, string ValueName, int Depth, string Path, ShellItem Item, int MruPosition,
    DateTime? KeyLastWriteUtc, DateTime? LastOpenUtc, int? NodeSlot, byte[] Raw)
{
    public FolderPresence Presence { get; init; } = FolderPresence.Unknown;
    /// <summary>Родительский ключ (где лежит значение с байтами записи) - его меняет очистка.</summary>
    public string ParentKey => KeyPath.Contains('\\') ? KeyPath[..KeyPath.LastIndexOf('\\')] : "";
}

/// <summary>
/// Обход дерева BagMRU: значения «0», «1»... - shell items, MRUListEx - порядок открытия (DWORD, конец -1), NodeSlot - номер
/// ключа Bags с видом папки, подключи с теми же номерами - вложенные папки. Глубина и число записей ограничены, петли
/// невозможны (обход по дереву ключей). Чистая функция: законы на построенных деревьях.
/// </summary>
public static class BagTree
{
    public const int MaxDepth = 64;
    public const int MaxEntries = 200_000;

    public static List<BagEntry> Walk(IRegNode bagMru, string source, string keyPath, Lang lang = Lang.Ru)
    {
        var list = new List<BagEntry>();
        Walk(bagMru, source, keyPath, "", 0, list, lang);
        return list;
    }

    private static void Walk(IRegNode node, string source, string keyPath, string parentPath, int depth, List<BagEntry> list, Lang lang)
    {
        if (depth >= MaxDepth || list.Count >= MaxEntries) return;
        var order = MruOrder(node.Value("MRUListEx") as byte[]);
        var subs = new Dictionary<string, IRegNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in node.SubKeys) subs.TryAdd(s.Name, s);
        var names = node.ValueNames.Where(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .OrderBy(n => int.Parse(n, CultureInfo.InvariantCulture)).ToList();
        foreach (var name in names)
        {
            if (node.Value(name) is not byte[] raw) continue;
            var item = ShellItems.Parse(raw, lang);
            var num = int.Parse(name, CultureInfo.InvariantCulture);
            var pos = order.IndexOf(num);
            subs.TryGetValue(name, out var sub);
            var path = Join(parentPath, item);
            int? slot = sub?.Value("NodeSlot") is int ns ? ns : null;
            list.Add(new BagEntry(source, keyPath + "\\" + name, name, depth, path, item, pos, sub?.LastWriteUtc,
                pos == 0 ? node.LastWriteUtc : null, slot, raw));
            if (sub is not null) Walk(sub, source, keyPath + "\\" + name, path, depth + 1, list, lang);
        }
    }

    /// <summary>Путь по цепочке: корень даёт своё имя, диск и сеть начинают путь заново, остальное - через «\».</summary>
    public static string Join(string parent, ShellItem item) => item.Kind switch
    {
        ShellItemKind.Drive => item.Name,
        ShellItemKind.Network when item.Name.StartsWith(@"\\", StringComparison.Ordinal) => item.Name,
        ShellItemKind.Uri => item.Name,
        _ when parent.Length == 0 => item.Name,
        _ => parent.EndsWith('\\') ? parent + item.Name : parent + "\\" + item.Name,
    };

    /// <summary>MRUListEx: номера по порядку открытия (свежее - первым), до -1; мусор и повторы отбрасываются.</summary>
    public static List<int> MruOrder(byte[]? list)
    {
        var res = new List<int>();
        if (list is null) return res;
        for (var i = 0; i + 4 <= list.Length; i += 4)
        {
            var v = BinaryPrimitives.ReadInt32LittleEndian(list.AsSpan(i));
            if (v < 0) break;
            if (!res.Contains(v)) res.Add(v);
        }
        return res;
    }

    /// <summary>MRUListEx без номера (очистка записи): порядок остальных сохраняется, конец -1.</summary>
    public static byte[] RemoveFromMru(byte[]? list, int number)
    {
        var order = MruOrder(list).Where(n => n != number).ToList();
        var r = new byte[(order.Count + 1) * 4];
        for (var i = 0; i < order.Count; i++) BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(i * 4), order[i]);
        BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(order.Count * 4), -1);
        return r;
    }

    /// <summary>Где папка сейчас (по пути и вопросам к диску из Platform): локальная - есть/нет, съёмный диск, сеть.</summary>
    public static FolderPresence Presence(BagEntry e, Func<string, bool> exists, Func<string, bool> isRemovable)
    {
        var p = e.Path;
        if (e.Item.Kind == ShellItemKind.Network || p.StartsWith(@"\\", StringComparison.Ordinal)) return FolderPresence.Network;
        if (p.Length < 3 || p[1] != ':' || !char.IsLetter(p[0])) return FolderPresence.Unknown;
        var root = p[..3];
        try
        {
            if (isRemovable(root)) return FolderPresence.Removable;
            return exists(p) ? FolderPresence.Exists : FolderPresence.Missing;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { return FolderPresence.Unknown; }
    }
}

/// <summary>Выгрузка истории папок: CSV (Excel, ; и BOM), JSON, HTML. Пути - как есть (это ваш отчёт), не уходят никуда сами.</summary>
public static class BagExport
{
    private static string Iso(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "";

    public static string Csv(IEnumerable<BagEntry> rows)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Path;Type;MRU;LastOpenUTC;KeyWriteUTC;CreatedUTC;ModifiedUTC;AccessedUTC;MFT;Seq;Presence;Key;Source\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(";", Q(r.Path), r.Item.Kind, r.MruPosition, Iso(r.LastOpenUtc), Iso(r.KeyLastWriteUtc), Iso(r.Item.CreatedUtc),
                Iso(r.Item.ModifiedUtc), Iso(r.Item.AccessedUtc), r.Item.MftEntry?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.Item.MftSequence?.ToString(CultureInfo.InvariantCulture) ?? "", r.Presence, Q(r.KeyPath), Q(r.Source))).Append("\r\n");
        return sb.ToString();
    }

    public static string Json(IEnumerable<BagEntry> rows) => System.Text.Json.JsonSerializer.Serialize(rows.Select(r => new
    {
        path = r.Path, type = r.Item.Kind.ToString(), name = r.Item.Name, shortName = r.Item.ShortName, mru = r.MruPosition,
        lastOpenUtc = Iso(r.LastOpenUtc), keyWriteUtc = Iso(r.KeyLastWriteUtc), createdUtc = Iso(r.Item.CreatedUtc), modifiedUtc = Iso(r.Item.ModifiedUtc),
        accessedUtc = Iso(r.Item.AccessedUtc), mft = r.Item.MftEntry, seq = r.Item.MftSequence, damaged = r.Item.Damaged, presence = r.Presence.ToString(),
        key = r.KeyPath, source = r.Source, raw = Convert.ToHexString(r.Raw),
    }), new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static string Html(IEnumerable<BagEntry> rows, Lang lang)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
            .Append(E(Strings.T("Nav.Folders", lang))).Append("</title><style>body{font:14px Segoe UI,sans-serif;margin:24px}table{border-collapse:collapse}td,th{padding:4px 8px;border-bottom:1px solid #ddd;text-align:left}th{background:#f3f3f3}</style></head><body><h1>")
            .Append(E(Strings.T("Nav.Folders", lang))).Append("</h1><table><tr><th>Path</th><th>Type</th><th>MRU</th><th>Last open (UTC)</th><th>Key write (UTC)</th><th>Created</th><th>Modified</th><th>Presence</th></tr>");
        foreach (var r in rows)
            sb.Append("<tr><td>").Append(E(r.Path)).Append("</td><td>").Append(r.Item.Kind).Append("</td><td>").Append(r.MruPosition)
              .Append("</td><td>").Append(Iso(r.LastOpenUtc)).Append("</td><td>").Append(Iso(r.KeyLastWriteUtc)).Append("</td><td>").Append(Iso(r.Item.CreatedUtc))
              .Append("</td><td>").Append(Iso(r.Item.ModifiedUtc)).Append("</td><td>").Append(r.Presence).Append("</td></tr>");
        return sb.Append("</table></body></html>").ToString();
    }
}
