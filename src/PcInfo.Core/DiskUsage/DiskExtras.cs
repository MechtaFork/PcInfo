using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PcInfo.Core.DiskUsage;

/// <summary>Группа одинаковых файлов: размер, хэш, пути; лишнее место = размер × (копий - 1).</summary>
public sealed record DuplicateGroup(long Size, string Hash, IReadOnlyList<string> Paths)
{
    public long Wasted => Size * (Paths.Count - 1);
}

/// <summary>
/// Дубликаты по хэшу (этап 11, «по желанию»): сначала одинаковый размер, потом первые 64 КБ, потом весь файл SHA-256 -
/// большие разные файлы не читаются целиком. Файлы меньше <c>minSize</c> не ищутся (их тысячи, места мало).
/// </summary>
public static class Duplicates
{
    public const int HeadBytes = 64 * 1024;

    public static IReadOnlyList<DuplicateGroup> Find(DirNode root, Func<string, Stream> open, long minSize, CancellationToken ct, IProgress<int>? progress = null)
    {
        var bySize = root.Descendants().Where(n => !n.IsDir && n.Size >= Math.Max(1, minSize)).GroupBy(n => n.Size).Where(g => g.Count() > 1).ToList();
        var groups = new List<DuplicateGroup>();
        var done = 0;
        foreach (var g in bySize)
        {
            ct.ThrowIfCancellationRequested();
            var heads = new Dictionary<string, List<DirNode>>();
            foreach (var n in g)
                if (Hash(open, n.Path, HeadBytes, ct) is { } h) (heads.TryGetValue(h, out var l) ? l : heads[h] = new()).Add(n);
            foreach (var same in heads.Values.Where(l => l.Count > 1))
            {
                var full = new Dictionary<string, List<string>>();
                foreach (var n in same)
                {
                    var h = g.Key <= HeadBytes ? Hash(open, n.Path, HeadBytes, ct) : Hash(open, n.Path, long.MaxValue, ct);
                    if (h is not null) (full.TryGetValue(h, out var l) ? l : full[h] = new()).Add(n.Path);
                }
                foreach (var (h, paths) in full.Where(kv => kv.Value.Count > 1))
                    groups.Add(new DuplicateGroup(g.Key, h, paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()));
            }
            progress?.Report(++done * 100 / bySize.Count);
        }
        return groups.OrderByDescending(x => x.Wasted).ThenBy(x => x.Paths[0], StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Hash(Func<string, Stream> open, string path, long limit, CancellationToken ct)
    {
        try
        {
            using var s = open(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            long left = limit;
            while (left > 0)
            {
                ct.ThrowIfCancellationRequested();
                var n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break;
                sha.AppendData(buf, 0, n);
                left -= n;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // занят или нет прав - не дубликат
    }
}

/// <summary>
/// Кеш скана (повторное открытие показывает прошлый результат сразу, «скан от ...», новый скан идёт поверх). Свой
/// двоичный формат: версия, корень, время, узлы в прямом порядке (имя, папка, размер, время, недоступна, детей).
/// </summary>
public static class ScanCache
{
    private const int Version = 1;

    public static void Save(ScanResult r, DateTime whenUtc, Stream to)
    {
        using var w = new BinaryWriter(to, Encoding.UTF8, leaveOpen: true);
        w.Write(Version);
        w.Write(r.Root.Path);
        w.Write(whenUtc.Ticks);
        w.Write(r.DeniedDirs);
        w.Write(r.Seconds);
        void Node(DirNode n)
        {
            w.Write(n.Name);
            w.Write(n.IsDir);
            w.Write(n.IsDir ? 0 : n.Size);
            w.Write(n.LastWriteUtc.Ticks);
            w.Write(n.Denied);
            w.Write(n.Children.Count);
            foreach (var c in n.Children) Node(c);
        }
        Node(r.Root);
    }

    /// <summary>Прочитать кеш; битый или чужой версии - null (скан заново), а не падение.</summary>
    public static (ScanResult Result, DateTime WhenUtc)? Load(Stream from)
    {
        try
        {
            using var rd = new BinaryReader(from, Encoding.UTF8, leaveOpen: true);
            if (rd.ReadInt32() != Version) return null;
            var rootPath = rd.ReadString();
            var when = new DateTime(rd.ReadInt64(), DateTimeKind.Utc);
            var denied = rd.ReadInt32();
            var seconds = rd.ReadDouble();
            DirNode Node(DirNode? parent, string path, int depth)
            {
                if (depth > 4096) throw new InvalidDataException("глубина");
                var name = rd.ReadString();
                var isDir = rd.ReadBoolean();
                var size = rd.ReadInt64();
                var n = new DirNode(name, parent is null ? path : Path.Combine(parent.Path, name), isDir, parent)
                {
                    Size = Math.Max(0, size), Files = isDir ? 0 : 1, LastWriteUtc = new DateTime(rd.ReadInt64(), DateTimeKind.Utc), Denied = rd.ReadBoolean(),
                };
                var count = rd.ReadInt32();
                if (count < 0 || (!isDir && count > 0)) throw new InvalidDataException("дети");
                for (var i = 0; i < count; i++) n.Children.Add(Node(n, "", depth + 1));
                return n;
            }
            var root = Node(null, rootPath, 0);
            DiskScanner.Finish(root);
            return (new ScanResult(root, denied, seconds), when);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IOException or ArgumentException or FormatException) { return null; }
    }

    /// <summary>Имя файла кеша для корня скана (без личного: хэш пути).</summary>
    public static string FileName(string root) =>
        "scan-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant().TrimEnd('\\'))))[..16] + ".bin";
}

/// <summary>Экспорт скана: CSV (папки и файлы до глубины) и HTML (крупнейшие, расширения, кеш и мусор).</summary>
public static class DiskExport
{
    private static string Csv(string s) => s.IndexOfAny(new[] { ',', '"', '\n', ';' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static string ToCsv(DirNode root, int maxDepth)
    {
        var sb = new StringBuilder("path,type,bytes,files,share\n");
        void Go(DirNode n, int depth)
        {
            sb.Append(Csv(n.Path)).Append(',').Append(n.IsDir ? "dir" : "file").Append(',')
              .Append(n.Size.ToString(CultureInfo.InvariantCulture)).Append(',').Append(n.Files.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(n.Share.ToString("0.####", CultureInfo.InvariantCulture)).Append('\n');
            if (depth < maxDepth) foreach (var c in n.Children) Go(c, depth + 1);
        }
        Go(root, 0);
        return sb.ToString();
    }

    public static string ToHtml(ScanResult r, IReadOnlyList<ExtStat> exts, IReadOnlyList<JunkHit> junk, Lang lang)
    {
        string E(string s) => WebUtility.HtmlEncode(s);
        string T(string k) => E(Strings.T(k, lang));
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(T("Disk.ReportTitle")).Append("</title><style>")
          .Append("body{font-family:Segoe UI,sans-serif;margin:24px;color:#1b1f24}table{border-collapse:collapse;margin:8px 0 20px}")
          .Append("td,th{padding:4px 10px;border-bottom:1px solid #ddd;text-align:left}td.n{text-align:right}</style></head><body>");
        sb.Append("<h1>").Append(T("Disk.ReportTitle")).Append("</h1><p>").Append(E(r.Root.Path)).Append(" - ")
          .Append(E(Units.Bytes(r.Root.Size, lang))).Append(", ").Append(r.Root.Files.ToString("#,0", CultureInfo.InvariantCulture)).Append(' ')
          .Append(T("Disk.FilesWord")).Append("</p>");
        void Table(string titleKey, IEnumerable<(string A, string B, string C)> rows, string h1, string h2, string h3)
        {
            sb.Append("<h2>").Append(T(titleKey)).Append("</h2><table><tr><th>").Append(T(h1)).Append("</th><th>").Append(T(h2)).Append("</th><th>").Append(T(h3)).Append("</th></tr>");
            foreach (var (a, b, c) in rows) sb.Append("<tr><td>").Append(E(a)).Append("</td><td class=\"n\">").Append(E(b)).Append("</td><td class=\"n\">").Append(E(c)).Append("</td></tr>");
            sb.Append("</table>");
        }
        Table("Disk.LargestDirs", DiskScanner.Largest(r.Root, 20, true).Select(n => (n.Path, Units.Bytes(n.Size, lang), Units.Number(n.Share * 100, 1, lang) + " %")), "Disk.Col.Path", "Disk.Col.Size", "Disk.Col.Share");
        Table("Disk.LargestFiles", DiskScanner.Largest(r.Root, 20, false).Select(n => (n.Path, Units.Bytes(n.Size, lang), n.LastWriteUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))), "Disk.Col.Path", "Disk.Col.Size", "Disk.Col.Date");
        Table("Disk.Exts", exts.Take(30).Select(e => (e.Ext.Length == 0 ? Strings.T("Disk.NoExt", lang) : "." + e.Ext, Units.Bytes(e.Bytes, lang), e.Files.ToString("#,0", CultureInfo.InvariantCulture))), "Disk.Col.Ext", "Disk.Col.Size", "Disk.Col.Files");
        if (junk.Count > 0)
            Table("Disk.Junk", junk.Select(j => (Strings.T(j.Location.NameKey, lang) + " - " + j.Path, Units.Bytes(j.Bytes, lang), Strings.T("Junk.Safety." + j.Location.Safety, lang))), "Disk.Col.Path", "Disk.Col.Size", "Disk.Col.Safety");
        sb.Append("</body></html>");
        return Report.Privacy.Redact(sb.ToString(), Array.Empty<string>());
    }
}
