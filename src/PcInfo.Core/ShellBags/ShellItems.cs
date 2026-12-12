using System.Buffers.Binary;
using System.Text;

namespace PcInfo.Core.ShellBags;

/// <summary>Вид записи истории папок (shell item).</summary>
public enum ShellItemKind { Root, Drive, Folder, File, Network, Uri, ControlPanel, Delegate, Device, Archive, Unknown }

/// <summary>
/// Разобранный shell item: имя для пути, вид, короткое имя 8.3, времена из записи (UTC), номер записи MFT и
/// последовательность, GUID корня. Damaged - запись обрезана или не по формату (показывается, не роняет).
/// </summary>
public sealed record ShellItem(ShellItemKind Kind, string Name, string? ShortName = null, DateTime? ModifiedUtc = null, DateTime? CreatedUtc = null,
    DateTime? AccessedUtc = null, long? MftEntry = null, int? MftSequence = null, Guid? Guid = null, long? FileSize = null, bool Damaged = false);

/// <summary>
/// Разбор shell items (ключи BagMRU реестра) всех частых типов: корень (GUID известных папок), диск, папка и файл с блоком
/// расширения BEEF0004 (длинное имя, создание, доступ, MFT), сеть (UNC), URI, панель управления, делегат (папки
/// пользователя), устройства (MTP, строки свойств). Чистые функции: законы на построенных и случайных байтах.
/// </summary>
public static class ShellItems
{
    /// <summary>Известные корневые папки по GUID (имена - как в Проводнике).</summary>
    public static readonly IReadOnlyDictionary<Guid, (string Ru, string En)> KnownRoots = new Dictionary<Guid, (string, string)>
    {
        [new("20D04FE0-3AEA-1069-A2D8-08002B30309D")] = ("Этот компьютер", "This PC"),
        [new("450D8FBA-AD25-11D0-98A8-0800361B1103")] = ("Документы", "Documents"),
        [new("59031A47-3F72-44A7-89C5-5595FE6B30EE")] = ("Папка пользователя", "User folder"),
        [new("208D2C60-3AEA-1069-A2D7-08002B30309D")] = ("Сеть", "Network"),
        [new("F02C1A0D-BE21-4350-88B0-7367FC96EF3C")] = ("Сеть", "Network"),
        [new("645FF040-5081-101B-9F08-00AA002F954E")] = ("Корзина", "Recycle Bin"),
        [new("26EE0668-A00A-44D7-9371-BEB064C98683")] = ("Панель управления", "Control Panel"),
        [new("21EC2020-3AEA-1069-A2DD-08002B30309D")] = ("Панель управления (все элементы)", "All Control Panel items"),
        [new("031E4825-7B94-4DC3-B131-E946B44C8DD5")] = ("Библиотеки", "Libraries"),
        [new("679F85CB-0220-4080-B29B-5540CC05AAB6")] = ("Быстрый доступ", "Quick access"),
        [new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")] = ("Рабочий стол", "Desktop"),
        [new("374DE290-123F-4565-9164-39C4925E467B")] = ("Загрузки", "Downloads"),
        [new("088E3905-0323-4B02-9826-5D99428E115F")] = ("Загрузки", "Downloads"),
        [new("1CF1260C-4DD0-4EBB-811F-33C572699FDE")] = ("Музыка", "Music"),
        [new("3ADD1653-EB32-4CB0-BBD7-DFA0ABB5ACCA")] = ("Изображения", "Pictures"),
        [new("A0953C92-50DC-43BF-BE83-3742FED03C9C")] = ("Видео", "Videos"),
        [new("018D5C66-4533-4307-9B53-224DE2ED1FE6")] = ("OneDrive", "OneDrive"),
        [new("E88DCCE0-B7B3-11D1-A9F0-00AA0060FA31")] = ("Сжатая папка", "Compressed folder"),
    };

    /// <summary>Разобрать одну запись (вместе с двумя байтами размера). Ничего не бросает: битое - Damaged.</summary>
    public static ShellItem Parse(ReadOnlySpan<byte> b, Lang lang = Lang.Ru)
    {
        try { return ParseCore(b, lang); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or ArgumentException or DecoderFallbackException)
        {
            return new ShellItem(ShellItemKind.Unknown, Hex(b, 16), Damaged: true);
        }
    }

    private static ShellItem ParseCore(ReadOnlySpan<byte> b, Lang lang)
    {
        if (b.Length < 3) return new ShellItem(ShellItemKind.Unknown, "?", Damaged: true);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(b);
        var damaged = size > b.Length || size < 3;
        if (!damaged) b = b[..size];
        var type = b[2];
        switch (type)
        {
            case 0x1F:
                if (b.Length < 20) return new ShellItem(ShellItemKind.Root, "?", Damaged: true);
                var g = new Guid(b.Slice(4, 16));
                var name = KnownRoots.TryGetValue(g, out var n) ? (lang == Lang.Ru ? n.Ru : n.En) : "{" + g.ToString().ToUpperInvariant() + "}";
                return new ShellItem(ShellItemKind.Root, name, Guid: g, Damaged: damaged);
            case >= 0x20 and <= 0x2F:
                var drive = Ascii(b, 3, 20).TrimEnd('\\');
                if (drive.Length == 0) return new ShellItem(ShellItemKind.Drive, "?", Damaged: true);
                return new ShellItem(ShellItemKind.Drive, drive + "\\", Damaged: damaged);
            case >= 0x30 and <= 0x3F:
                return FileEntry(b, type, damaged);
            case >= 0x40 and <= 0x4F:
                var at = -1;
                for (var i = 3; i <= Math.Min(6, b.Length - 1); i++) if (b[i] == (byte)'\\') { at = i; break; }
                var loc = at > 0 ? Ascii(b, at, 260) : "";
                return new ShellItem(ShellItemKind.Network, loc.Length > 0 ? loc : "?", Damaged: damaged || loc.Length == 0);
            case 0x61:
                var uri = LongestString(b[3..]);
                return new ShellItem(ShellItemKind.Uri, uri ?? "?", Damaged: damaged || uri is null);
            case 0x71:
                if (b.Length >= 30)
                {
                    var cg = new Guid(b.Slice(14, 16));
                    var cn = KnownRoots.TryGetValue(cg, out var k) ? (lang == Lang.Ru ? k.Ru : k.En) : "{" + cg.ToString().ToUpperInvariant() + "}";
                    return new ShellItem(ShellItemKind.ControlPanel, cn, Guid: cg, Damaged: damaged);
                }
                return new ShellItem(ShellItemKind.ControlPanel, LongestString(b[3..]) ?? "?", Damaged: true);
            case 0x74:
                // делегат папки пользователя: внутри запись папки после подписи «CFSF»
                if (b.Length > 12 && b[6] == 'C' && b[7] == 'F' && b[8] == 'S' && b[9] == 'F')
                {
                    return FileEntry(b[10..], b[12], damaged);
                }
                return new ShellItem(ShellItemKind.Delegate, LongestString(b[3..]) ?? "?", Damaged: true);
            default:
                // устройства (MTP, телефон) и прочие свойства: имя - самая длинная строка
                var s = LongestString(b[2..]);
                return new ShellItem(s is null ? ShellItemKind.Unknown : ShellItemKind.Device, s ?? Hex(b, 16), Damaged: damaged || s is null);
        }
    }

    /// <summary>Папка или файл: размер, время изменения DOS, атрибуты, короткое имя, блок BEEF0004 (длинное имя, создание, доступ, MFT).</summary>
    private static ShellItem FileEntry(ReadOnlySpan<byte> b, byte type, bool damaged)
    {
        if (b.Length < 14) return new ShellItem(ShellItemKind.Folder, "?", Damaged: true);
        var isFolder = (type & 0x01) != 0 || (type & 0x02) == 0;
        var unicode = (type & 0x04) != 0;
        var fileSize = BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
        var modified = Dos(b[8..]);
        var attrs = BinaryPrimitives.ReadUInt16LittleEndian(b[12..]);
        if ((attrs & 0x10) != 0) isFolder = true;
        string shortName;
        int end;
        if (unicode)
        {
            end = 14;
            while (end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
            shortName = Encoding.Unicode.GetString(b[14..Math.Min(end, b.Length)]);
            end += 2;
        }
        else
        {
            end = 14;
            while (end < b.Length && b[end] != 0) end++;
            shortName = Encoding.Latin1.GetString(b[14..end]);
            end++;
            if (end % 2 == 1) end++; // выравнивание до чётного
        }
        string? longName = null;
        DateTime? created = null, accessed = null;
        long? mft = null;
        int? seq = null;
        var ext = FindBeef(b, Math.Min(end, b.Length));
        if (ext >= 0 && ext + 18 <= b.Length)
        {
            var e = b[ext..];
            var esize = BinaryPrimitives.ReadUInt16LittleEndian(e);
            var ver = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
            if (esize <= e.Length) e = e[..esize];
            else damaged = true;
            created = Dos(e[8..]);
            accessed = Dos(e[12..]);
            if (ver >= 7 && e.Length >= 28)
            {
                var refLow = BinaryPrimitives.ReadUInt32LittleEndian(e[20..]);
                var refHigh = BinaryPrimitives.ReadUInt16LittleEndian(e[24..]);
                mft = refLow | (long)refHigh << 32;
                seq = BinaryPrimitives.ReadUInt16LittleEndian(e[26..]);
                if (mft == 0) { mft = null; seq = null; }
            }
            var nameAt = ver >= 9 ? 46 : ver >= 8 ? 42 : ver >= 7 ? 38 : 20;
            if (nameAt < e.Length)
            {
                var stop = nameAt;
                while (stop + 1 < e.Length && (e[stop] != 0 || e[stop + 1] != 0)) stop += 2;
                if (stop > nameAt && stop + 1 < e.Length) longName = Encoding.Unicode.GetString(e[nameAt..stop]);
                else if (stop > nameAt) damaged = true; // имя без конца
            }
        }
        var display = !string.IsNullOrEmpty(longName) ? longName! : shortName;
        if (display.Length == 0) { display = "?"; damaged = true; }
        var kind = isFolder ? ShellItemKind.Folder : ShellItemKind.File;
        if (!isFolder && display.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) kind = ShellItemKind.Archive;
        return new ShellItem(kind, display, shortName.Length > 0 && shortName != display ? shortName : null, modified, created, accessed, mft, seq,
            FileSize: isFolder ? null : fileSize, Damaged: damaged);
    }

    private static int FindBeef(ReadOnlySpan<byte> b, int from)
    {
        for (var i = Math.Max(4, from + 4); i + 4 <= b.Length; i++)
            if (b[i] == 0x04 && b[i + 1] == 0x00 && b[i + 2] == 0xEF && b[i + 3] == 0xBE) return i - 4;
        return -1;
    }

    /// <summary>Дата и время DOS (дата, потом время) - UTC; нули и мусор - null.</summary>
    public static DateTime? Dos(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4) return null;
        var date = BinaryPrimitives.ReadUInt16LittleEndian(b);
        var time = BinaryPrimitives.ReadUInt16LittleEndian(b[2..]);
        if (date == 0) return null;
        int day = date & 0x1F, month = (date >> 5) & 0x0F, year = 1980 + (date >> 9);
        int sec = (time & 0x1F) * 2, min = (time >> 5) & 0x3F, hour = time >> 11;
        if (day is < 1 or > 31 || month is < 1 or > 12 || hour > 23 || min > 59 || sec > 59 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day, hour, min, sec, DateTimeKind.Utc);
    }

    /// <summary>Обратное к Dos (для построения записей в законах): секунды - чётные.</summary>
    public static byte[] DosBytes(DateTime utc)
    {
        var date = (ushort)(((utc.Year - 1980) << 9) | (utc.Month << 5) | utc.Day);
        var time = (ushort)((utc.Hour << 11) | (utc.Minute << 5) | (utc.Second / 2));
        var r = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(r, date);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(2), time);
        return r;
    }

    private static string Ascii(ReadOnlySpan<byte> b, int at, int max)
    {
        if (at >= b.Length) return "";
        var end = at;
        while (end < b.Length && end - at < max && b[end] != 0) end++;
        return Encoding.Latin1.GetString(b[at..end]);
    }

    /// <summary>Самая длинная читаемая строка (UTF-16 или ASCII, от 3 символов) - имя устройства или адрес.</summary>
    public static string? LongestString(ReadOnlySpan<byte> b)
    {
        string? best = null;
        for (var i = 0; i + 1 < b.Length; i++)
        {
            var j = i;
            var sb = new StringBuilder();
            while (j + 1 < b.Length && b[j + 1] == 0 && b[j] >= 0x20 && b[j] < 0x7F) { sb.Append((char)b[j]); j += 2; }
            if (sb.Length >= 3 && (best is null || sb.Length > best.Length)) best = sb.ToString();
            // юникод вне ASCII (кириллица): пары, где второй байт 0x04
            j = i;
            var sb2 = new StringBuilder();
            while (j + 1 < b.Length)
            {
                var c = (char)(b[j] | b[j + 1] << 8);
                if (c < 0x20 || char.IsSurrogate(c) || c == 0xFFFF) break;
                sb2.Append(c);
                j += 2;
            }
            if (sb2.Length >= 3 && sb2.ToString().Any(ch => ch >= 0x400 && ch <= 0x4FF) && (best is null || sb2.Length > best.Length)) best = sb2.ToString();
        }
        for (var i = 0; i < b.Length; i++)
        {
            var j = i;
            while (j < b.Length && b[j] >= 0x20 && b[j] < 0x7F) j++;
            if (j - i >= 4 && (best is null || j - i > best.Length)) best = Encoding.ASCII.GetString(b[i..j]);
            i = j;
        }
        return best;
    }

    public static string Hex(ReadOnlySpan<byte> b, int max = int.MaxValue)
    {
        var n = Math.Min(b.Length, max);
        var sb = new StringBuilder(n * 3);
        for (var i = 0; i < n; i++) sb.Append(b[i].ToString("X2")).Append(i + 1 < n ? " " : "");
        if (n < b.Length) sb.Append(" ...");
        return sb.ToString();
    }

    /// <summary>Сырые байты для панели подробностей: строки по 16 байт, смещение, hex и символы.</summary>
    public static string HexDump(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder();
        for (var o = 0; o < b.Length; o += 16)
        {
            var row = b.Slice(o, Math.Min(16, b.Length - o));
            sb.Append(o.ToString("X4")).Append("  ").Append(Hex(row).PadRight(16 * 3)).Append(' ');
            foreach (var c in row) sb.Append(c is >= 0x20 and < 0x7F ? (char)c : '.');
            if (o + 16 < b.Length) sb.Append('\n');
        }
        return sb.ToString();
    }
}
