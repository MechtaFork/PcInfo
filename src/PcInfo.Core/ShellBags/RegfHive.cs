using System.Buffers.Binary;
using System.Text;

namespace PcInfo.Core.ShellBags;

/// <summary>
/// Куст реестра из файла (NTUSER.DAT, UsrClass.dat других профилей или копии) - разбор формата regf без загрузки в реестр:
/// базовый блок, ячейки nk (ключ, время записи), vk (значение), списки lf/lh/li/ri, значения db (большие). Битый куст
/// не роняет: что прочиталось - то и есть, остальное - в Problems. Журналы транзакций (.LOG1/.LOG2) не применяются.
/// </summary>
public sealed class RegfHive
{
    private const int Base = 0x1000;
    private readonly byte[] _d;
    private readonly HashSet<int> _visited = new();

    public List<string> Problems { get; } = new();
    public MemNode? Root { get; }

    public RegfHive(byte[] data)
    {
        _d = data;
        if (data.Length < Base + 32 || data[0] != 'r' || data[1] != 'e' || data[2] != 'g' || data[3] != 'f')
        {
            Problems.Add("not a regf hive");
            return;
        }
        var rootOff = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x24));
        Root = Key(rootOff, 0);
        if (Root is null) Problems.Add("root key unreadable");
    }

    public static RegfHive Load(string path) => new(File.ReadAllBytes(path));

    /// <summary>Ключ по пути от корня («Software\Microsoft\...»), без учёта регистра; нет - null.</summary>
    public MemNode? Find(string path)
    {
        var n = Root;
        foreach (var part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            n = n?.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (n is null) return null;
        }
        return n;
    }

    /// <summary>Данные ячейки (без поля размера) или пусто, если смещение вне файла.</summary>
    private ReadOnlySpan<byte> Cell(int off)
    {
        var at = Base + off;
        if (off < 0 || at + 4 > _d.Length) return ReadOnlySpan<byte>.Empty;
        var size = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(_d.AsSpan(at)));
        if (size < 8 || at + size > _d.Length) return ReadOnlySpan<byte>.Empty;
        return _d.AsSpan(at + 4, size - 4);
    }

    private MemNode? Key(int off, int depth)
    {
        if (depth > BagTree.MaxDepth || !_visited.Add(off)) { Problems.Add($"loop or too deep at 0x{off:X}"); return null; }
        var c = Cell(off);
        if (c.Length < 0x4C || c[0] != 'n' || c[1] != 'k') { Problems.Add($"bad nk at 0x{off:X}"); return null; }
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(c[2..]);
        var ft = BinaryPrimitives.ReadInt64LittleEndian(c[4..]);
        var subCount = BinaryPrimitives.ReadInt32LittleEndian(c[0x14..]);
        var subList = BinaryPrimitives.ReadInt32LittleEndian(c[0x1C..]);
        var valCount = BinaryPrimitives.ReadInt32LittleEndian(c[0x24..]);
        var valList = BinaryPrimitives.ReadInt32LittleEndian(c[0x28..]);
        var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(c[0x48..]);
        if (0x4C + nameLen > c.Length) { Problems.Add($"nk name out of cell at 0x{off:X}"); return null; }
        var nameBytes = c.Slice(0x4C, nameLen);
        var name = (flags & 0x20) != 0 ? Encoding.Latin1.GetString(nameBytes) : Encoding.Unicode.GetString(nameBytes);
        DateTime? lw = ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ft) : null;
        var node = new MemNode(name, lw);
        if (valCount > 0 && valCount < 100_000)
        {
            var vl = Cell(valList);
            for (var i = 0; i < valCount && (i + 1) * 4 <= vl.Length; i++) ReadValue(node, BinaryPrimitives.ReadInt32LittleEndian(vl[(i * 4)..]));
        }
        if (subCount > 0 && subCount < 1_000_000)
            foreach (var k in SubKeyOffsets(subList, 0))
                if (Key(k, depth + 1) is { } child) node.Children.Add(child);
        return node;
    }

    private IEnumerable<int> SubKeyOffsets(int listOff, int depth)
    {
        var res = new List<int>();
        if (depth > 4) return res;
        var c = Cell(listOff);
        if (c.Length < 4) { Problems.Add($"bad subkey list at 0x{listOff:X}"); return res; }
        var count = BinaryPrimitives.ReadUInt16LittleEndian(c[2..]);
        if (c[0] == 'l' && (c[1] == 'f' || c[1] == 'h'))
            for (var i = 0; i < count && 4 + i * 8 + 4 <= c.Length; i++) res.Add(BinaryPrimitives.ReadInt32LittleEndian(c[(4 + i * 8)..]));
        else if (c[0] == 'l' && c[1] == 'i')
            for (var i = 0; i < count && 4 + i * 4 + 4 <= c.Length; i++) res.Add(BinaryPrimitives.ReadInt32LittleEndian(c[(4 + i * 4)..]));
        else if (c[0] == 'r' && c[1] == 'i')
            for (var i = 0; i < count && 4 + i * 4 + 4 <= c.Length; i++) res.AddRange(SubKeyOffsets(BinaryPrimitives.ReadInt32LittleEndian(c[(4 + i * 4)..]), depth + 1));
        else Problems.Add($"unknown subkey list at 0x{listOff:X}");
        return res;
    }

    private void ReadValue(MemNode node, int off)
    {
        var c = Cell(off);
        if (c.Length < 20 || c[0] != 'v' || c[1] != 'k') { Problems.Add($"bad vk at 0x{off:X}"); return; }
        var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(c[2..]);
        var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(c[4..]);
        var dataOff = BinaryPrimitives.ReadInt32LittleEndian(c[8..]);
        var type = BinaryPrimitives.ReadInt32LittleEndian(c[12..]);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(c[16..]);
        if (20 + nameLen > c.Length) { Problems.Add($"vk name out of cell at 0x{off:X}"); return; }
        var name = nameLen == 0 ? "" : (flags & 1) != 0 ? Encoding.Latin1.GetString(c.Slice(20, nameLen)) : Encoding.Unicode.GetString(c.Slice(20, nameLen));
        byte[] data;
        var inline = (rawSize & 0x80000000) != 0;
        var size = (int)(rawSize & 0x7FFFFFFF);
        if (inline)
        {
            size = Math.Min(size, 4);
            data = c.Slice(8, size).ToArray();
        }
        else
        {
            var dc = Cell(dataOff);
            if (dc.Length >= 4 && dc[0] == 'd' && dc[1] == 'b' && size > 16344) data = BigData(dc, size);
            else if (size <= dc.Length) data = dc[..size].ToArray();
            else { Problems.Add($"value data out of cell at 0x{off:X}"); data = dc.ToArray(); }
        }
        node.Values[name] = type switch
        {
            4 when data.Length >= 4 => BinaryPrimitives.ReadInt32LittleEndian(data),
            1 or 2 => Encoding.Unicode.GetString(data).TrimEnd('\0'),
            _ => data,
        };
    }

    private byte[] BigData(ReadOnlySpan<byte> db, int size)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(db[2..]);
        var list = Cell(BinaryPrimitives.ReadInt32LittleEndian(db[4..]));
        var ms = new MemoryStream();
        for (var i = 0; i < count && (i + 1) * 4 <= list.Length && ms.Length < size; i++)
        {
            var seg = Cell(BinaryPrimitives.ReadInt32LittleEndian(list[(i * 4)..]));
            var take = (int)Math.Min(seg.Length, Math.Min(16344, size - ms.Length));
            ms.Write(seg[..take]);
        }
        return ms.ToArray();
    }
}
