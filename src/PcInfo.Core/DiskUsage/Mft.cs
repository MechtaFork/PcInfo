using System.Buffers.Binary;
using System.Text;

namespace PcInfo.Core.DiskUsage;

/// <summary>Имя файла из записи MFT: родитель (номер записи), имя, пространство имён (2 = только DOS 8.3).</summary>
public readonly record struct MftName(long Parent, string Name, byte Namespace);

/// <summary>Разобранная запись MFT: номер, занята ли, папка ли, базовая запись (у продолжений), имена, размер данных.</summary>
public sealed record MftRecord(long Index, bool InUse, bool IsDir, long BaseRecord, IReadOnlyList<MftName> Names, long? DataSize, DateTime LastWriteUtc);

/// <summary>Отрезок данных нерезидентного атрибута: сколько кластеров и с какого (null - разреженный).</summary>
public readonly record struct DataRun(long Length, long? Lcn);

/// <summary>
/// Разбор главной таблицы файлов NTFS (быстрый скан с правами администратора, как у WizTree): записи по 1024 байта с
/// исправлениями секторов, атрибуты $STANDARD_INFORMATION (время), $FILE_NAME (родитель и имя) и безымянный $DATA
/// (размер). Чтение самого тома - в PcInfo.Platform; здесь только разбор байтов (законы - на собранных записях).
/// </summary>
public static class MftParser
{
    public const long RootIndex = 5;
    private const uint AttrStdInfo = 0x10, AttrFileName = 0x30, AttrData = 0x80, AttrEnd = 0xFFFFFFFF;

    /// <summary>Вернуть на место последние 2 байта каждого сектора (защита от недописанной записи). Не сошлось - false.</summary>
    public static bool ApplyFixups(Span<byte> rec, int bytesPerSector)
    {
        if (rec.Length < 48 || bytesPerSector < 256) return false;
        int usaOfs = BinaryPrimitives.ReadUInt16LittleEndian(rec[4..]);
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(rec[6..]);
        if (usaCount < 1 || usaOfs + usaCount * 2 > rec.Length || (usaCount - 1) * bytesPerSector > rec.Length) return false;
        var usn = BinaryPrimitives.ReadUInt16LittleEndian(rec[usaOfs..]);
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * bytesPerSector - 2;
            if (BinaryPrimitives.ReadUInt16LittleEndian(rec[end..]) != usn) return false;
            rec[end] = rec[usaOfs + i * 2];
            rec[end + 1] = rec[usaOfs + i * 2 + 1];
        }
        return true;
    }

    /// <summary>Разобрать запись (уже с исправлениями). Не «FILE» или битая - null.</summary>
    public static MftRecord? Parse(ReadOnlySpan<byte> rec, long index)
    {
        if (rec.Length < 48 || rec[0] != (byte)'F' || rec[1] != (byte)'I' || rec[2] != (byte)'L' || rec[3] != (byte)'E') return null;
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(rec[22..]);
        var baseRef = (long)(BinaryPrimitives.ReadUInt64LittleEndian(rec[32..]) & 0x0000FFFFFFFFFFFF);
        int off = BinaryPrimitives.ReadUInt16LittleEndian(rec[20..]);
        var names = new List<MftName>();
        long? size = null;
        var when = DateTime.MinValue;
        var guard = 0;
        while (off + 16 <= rec.Length && guard++ < 64)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(rec[off..]);
            if (type == AttrEnd) break;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[(off + 4)..]);
            if (len < 16 || off + len > rec.Length) return null;
            var nonResident = rec[off + 8] != 0;
            var nameLen = rec[off + 9];
            var a = rec.Slice(off, len);
            if (!nonResident && len >= 24)
            {
                var vLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(a[16..]);
                int vOff = BinaryPrimitives.ReadUInt16LittleEndian(a[20..]);
                if (vLen < 0 || vOff + vLen > len) return null; // длина из битой записи бывает «отрицательной»
                var v = a.Slice(vOff, vLen);
                if (type == AttrStdInfo && v.Length >= 16) when = FileTime(BinaryPrimitives.ReadInt64LittleEndian(v[8..]));
                else if (type == AttrFileName && v.Length >= 66)
                {
                    var parent = (long)(BinaryPrimitives.ReadUInt64LittleEndian(v) & 0x0000FFFFFFFFFFFF);
                    int nLen = v[64];
                    if (66 + nLen * 2 > v.Length) return null;
                    names.Add(new MftName(parent, Encoding.Unicode.GetString(v.Slice(66, nLen * 2)), v[65]));
                }
                else if (type == AttrData && nameLen == 0) size = vLen;
            }
            else if (nonResident && type == AttrData && nameLen == 0 && len >= 56)
            {
                var startVcn = BinaryPrimitives.ReadInt64LittleEndian(a[16..]);
                if (startVcn == 0) size = BinaryPrimitives.ReadInt64LittleEndian(a[48..]); // реальный размер - в первом куске
            }
            off += len;
        }
        return new MftRecord(index, (flags & 1) != 0, (flags & 2) != 0, baseRef, names, size, when);
    }

    private static DateTime FileTime(long ft) => ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue;

    /// <summary>Список отрезков данных (data runs) нерезидентного атрибута: длина и смещение - со знаком, от прошлого.</summary>
    public static List<DataRun> Runs(ReadOnlySpan<byte> runs)
    {
        var list = new List<DataRun>();
        long lcn = 0;
        var i = 0;
        while (i < runs.Length && runs[i] != 0)
        {
            int lenBytes = runs[i] & 0x0F, offBytes = runs[i] >> 4;
            if (lenBytes == 0 || lenBytes > 8 || offBytes > 8 || i + 1 + lenBytes + offBytes > runs.Length) break;
            long length = 0;
            for (var k = 0; k < lenBytes; k++) length |= (long)runs[i + 1 + k] << (8 * k);
            if (offBytes == 0) list.Add(new DataRun(length, null));
            else
            {
                long delta = 0;
                for (var k = 0; k < offBytes; k++) delta |= (long)runs[i + 1 + lenBytes + k] << (8 * k);
                if ((runs[i + lenBytes + offBytes] & 0x80) != 0) delta |= -1L << (8 * offBytes); // знак
                lcn += delta;
                list.Add(new DataRun(length, lcn));
            }
            i += 1 + lenBytes + offBytes;
        }
        return list;
    }

    /// <summary>Отрезки безымянного $DATA записи (для самой $MFT - где лежит таблица на диске).</summary>
    public static List<DataRun>? DataRuns(ReadOnlySpan<byte> rec)
    {
        int off = BinaryPrimitives.ReadUInt16LittleEndian(rec[20..]);
        var guard = 0;
        while (off + 16 <= rec.Length && guard++ < 64)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(rec[off..]);
            if (type == AttrEnd) return null;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[(off + 4)..]);
            if (len < 16 || off + len > rec.Length) return null;
            if (type == AttrData && rec[off + 8] != 0 && rec[off + 9] == 0 && len >= 64)
            {
                int runOff = BinaryPrimitives.ReadUInt16LittleEndian(rec[(off + 32)..]);
                return runOff < len ? Runs(rec.Slice(off + runOff, len - runOff)) : null;
            }
            off += len;
        }
        return null;
    }

    /// <summary>
    /// Дерево из записей: имя - не DOS-вариант, жёсткая ссылка считается один раз (первое имя), размер - из базовой записи
    /// или её продолжений, удалённые записи и сироты (родителя нет) не входят. Корень - запись 5 с путём <paramref name="rootPath"/>.
    /// </summary>
    public static DirNode Build(IEnumerable<MftRecord> records, string rootPath)
    {
        var bases = new Dictionary<long, MftRecord>();
        var extSize = new Dictionary<long, long>();
        var extNames = new Dictionary<long, List<MftName>>();
        foreach (var r in records)
        {
            if (!r.InUse) continue;
            if (r.BaseRecord != 0 && r.BaseRecord != r.Index)
            {
                if (r.DataSize is { } s) extSize[r.BaseRecord] = s;
                if (r.Names.Count > 0) (extNames.TryGetValue(r.BaseRecord, out var l) ? l : extNames[r.BaseRecord] = new()).AddRange(r.Names);
                continue;
            }
            bases[r.Index] = r;
        }
        var root = new DirNode(rootPath, rootPath, true, null);
        var nodes = new Dictionary<long, DirNode> { [RootIndex] = root };
        MftName? NameOf(MftRecord r)
        {
            var all = extNames.TryGetValue(r.Index, out var more) ? r.Names.Concat(more) : r.Names;
            MftName? best = null;
            foreach (var n in all) if (n.Namespace != 2 && (best is null || n.Namespace == 1 || n.Namespace == 3)) { best = n; if (n.Namespace is 1 or 3) break; }
            return best ?? all.Cast<MftName?>().FirstOrDefault();
        }
        var named = new Dictionary<long, MftName>();
        foreach (var r in bases.Values) if (r.Index != RootIndex && NameOf(r) is { } n) named[r.Index] = n;
        DirNode? Get(long idx, int depth)
        {
            if (nodes.TryGetValue(idx, out var have)) return have;
            if (depth > 512 || !bases.TryGetValue(idx, out var r) || !named.TryGetValue(idx, out var nm)) return null;
            if (nm.Parent == idx) return null;
            var parent = Get(nm.Parent, depth + 1);
            if (parent is null || !parent.IsDir) return null;
            var node = new DirNode(nm.Name, Path.Combine(parent.Path, nm.Name), r.IsDir, parent) { LastWriteUtc = r.LastWriteUtc };
            if (!r.IsDir)
            {
                node.Size = Math.Max(0, r.DataSize ?? extSize.GetValueOrDefault(idx));
                node.Files = 1;
            }
            parent.Children.Add(node);
            nodes[idx] = node;
            return node;
        }
        foreach (var idx in named.Keys) Get(idx, 0);
        DiskScanner.Finish(root);
        return root;
    }
}
