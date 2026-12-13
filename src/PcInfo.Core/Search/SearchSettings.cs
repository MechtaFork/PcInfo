using System.Globalization;
using System.Text;

namespace PcInfo.Core.Search;

/// <summary>Закладка: имя и запрос (с быстрым фильтром).</summary>
public sealed record SearchBookmark(string Name, string Query);

/// <summary>
/// Настройки «Поиска файлов» (свой файл search.ini рядом с индексом): что индексировать, что исключить, скрытые и
/// системные, горячая клавиша вызова окна, история поиска (последние 30, новые сверху, без повторов) и закладки.
/// Битый файл - настройки по умолчанию, ничего не падает.
/// </summary>
public sealed record SearchSettings(
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> Exclude,
    bool Hidden = true,
    bool System = false,
    bool Hotkey = true,
    int RescanHours = 24)
{
    public const int HistoryMax = 30;
    public static readonly int[] RescanChoices = { 0, 6, 24, 168 };

    public IReadOnlyList<string> History { get; init; } = Array.Empty<string>();
    public IReadOnlyList<SearchBookmark> Bookmarks { get; init; } = Array.Empty<SearchBookmark>();

    /// <summary>По умолчанию: корни - все диски (пусто = «все несъёмные диски»), исключения - корзина и тома теней.</summary>
    public static SearchSettings Default => new(Array.Empty<string>(), new[] { @"?:\$Recycle.Bin", @"?:\System Volume Information" });

    /// <summary>Исключения с «?:» в начале - для каждого диска из корней.</summary>
    public IReadOnlyList<string> ExcludeFor(IEnumerable<string> roots)
    {
        var drives = roots.Where(r => r.Length >= 2 && r[1] == ':').Select(r => char.ToUpperInvariant(r[0])).Distinct().ToList();
        var res = new List<string>();
        foreach (var x in Exclude)
        {
            if (x.StartsWith("?:", StringComparison.Ordinal)) res.AddRange(drives.Select(d => d + x[1..]));
            else res.Add(x);
        }
        return res;
    }

    /// <summary>Добавить запрос в историю: сверху, повтор поднимается, пустой не пишется, не больше <see cref="HistoryMax"/>.</summary>
    public SearchSettings Remember(string query)
    {
        var q = query.Trim();
        if (q.Length == 0 || q.Contains('\n')) return this;
        var list = new List<string> { q };
        list.AddRange(History.Where(h => !string.Equals(h, q, StringComparison.Ordinal)));
        return this with { History = list.Take(HistoryMax).ToList() };
    }

    public SearchSettings AddBookmark(string name, string query)
    {
        name = name.Trim().Replace('\n', ' ').Replace('\t', ' ');
        query = query.Trim().Replace('\n', ' ').Replace('\t', ' ');
        if (name.Length == 0 || query.Length == 0) return this;
        var list = Bookmarks.Where(b => !string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(new SearchBookmark(name, query));
        return this with { Bookmarks = list };
    }

    public SearchSettings RemoveBookmark(string name) =>
        this with { Bookmarks = Bookmarks.Where(b => !string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)).ToList() };

    public string Format()
    {
        var sb = new StringBuilder();
        foreach (var r in Roots) sb.Append("root=").Append(r).Append('\n');
        foreach (var x in Exclude) sb.Append("exclude=").Append(x).Append('\n');
        if (Exclude.Count == 0) sb.Append("exclude=\n"); // пустой список - тоже выбор, не «по умолчанию»
        sb.Append("hidden=").Append(Hidden ? '1' : '0').Append('\n');
        sb.Append("system=").Append(System ? '1' : '0').Append('\n');
        sb.Append("hotkey=").Append(Hotkey ? '1' : '0').Append('\n');
        sb.Append("rescan=").Append(RescanHours.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (var h in History) sb.Append("history=").Append(h).Append('\n');
        foreach (var b in Bookmarks) sb.Append("bookmark=").Append(b.Name).Append('\t').Append(b.Query).Append('\n');
        return sb.ToString();
    }

    public static SearchSettings Parse(string? text)
    {
        var d = Default;
        if (string.IsNullOrEmpty(text)) return d;
        var roots = new List<string>();
        var exclude = new List<string>();
        var history = new List<string>();
        var marks = new List<SearchBookmark>();
        bool hidden = d.Hidden, system = d.System, hotkey = d.Hotkey, sawExclude = false;
        var rescan = d.RescanHours;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().ToLowerInvariant();
            var val = line[(eq + 1)..];
            switch (key)
            {
                case "root": if (ValidPath(val)) roots.Add(val.Trim()); break;
                case "exclude": sawExclude = true; if (ValidPath(val.Replace("?:", "C:"))) exclude.Add(val.Trim()); break;
                case "hidden": hidden = val.Trim() == "1"; break;
                case "system": system = val.Trim() == "1"; break;
                case "hotkey": hotkey = val.Trim() == "1"; break;
                case "rescan":
                    if (int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && RescanChoices.Contains(h)) rescan = h;
                    break;
                case "history": if (val.Trim().Length > 0 && history.Count < HistoryMax && !history.Contains(val.Trim())) history.Add(val.Trim()); break;
                case "bookmark":
                    var tab = val.IndexOf('\t');
                    if (tab > 0 && tab < val.Length - 1) marks.Add(new SearchBookmark(val[..tab].Trim(), val[(tab + 1)..].Trim()));
                    break;
            }
        }
        return new SearchSettings(roots, sawExclude ? exclude : d.Exclude, hidden, system, hotkey, rescan) { History = history, Bookmarks = marks };
    }

    private static bool ValidPath(string v)
    {
        v = v.Trim();
        return v.Length is >= 3 and < 1024 && v.IndexOfAny(Path.GetInvalidPathChars()) < 0 && (v[1] == ':' || v.StartsWith(@"\\", StringComparison.Ordinal));
    }
}

/// <summary>Выгрузка найденного: CSV (с заголовком, кавычки по правилам), TXT (пути строками), EFU-подобный список.</summary>
public static class SearchExport
{
    public static string Csv(FileIndex idx, IEnumerable<int> rows)
    {
        var sb = new StringBuilder("Name,Path,Size,Modified,Created,Attributes\r\n");
        foreach (var i in rows)
            sb.Append(Q(idx.Name(i))).Append(',').Append(Q(Folder(idx, i))).Append(',')
              .Append(idx.IsDir(i) ? "" : idx.Size(i).ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(idx.Modified(i).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
              .Append(idx.Created(i).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
              .Append(Attr(idx.Attributes(i))).Append("\r\n");
        return sb.ToString();
    }

    public static string Txt(FileIndex idx, IEnumerable<int> rows) => string.Concat(rows.Select(i => idx.Path(i) + "\r\n"));

    /// <summary>Список файлов: полный путь, размер, даты как FILETIME, атрибуты числом (читается другими программами поиска).</summary>
    public static string Efu(FileIndex idx, IEnumerable<int> rows)
    {
        var sb = new StringBuilder("Filename,Size,Date Modified,Date Created,Attributes\r\n");
        foreach (var i in rows)
            sb.Append(Q(idx.Path(i))).Append(',').Append(idx.IsDir(i) ? "" : idx.Size(i).ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(Ft(idx.Modified(i))).Append(',').Append(Ft(idx.Created(i))).Append(',')
              .Append(((int)idx.Attributes(i)).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        return sb.ToString();
    }

    private static string Ft(DateTime utc) => utc.Ticks >= 504911232000000000L ? utc.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Папка записи (путь родителя; у корня - пусто).</summary>
    public static string Folder(FileIndex idx, int i) => idx.Parent(i) >= 0 ? idx.Path(idx.Parent(i)) : "";

    /// <summary>Атрибуты буквами: R H S A C E T O (папка - отдельно, не буквой).</summary>
    public static string Attr(FileAttributes a)
    {
        var sb = new StringBuilder();
        if ((a & FileAttributes.ReadOnly) != 0) sb.Append('R');
        if ((a & FileAttributes.Hidden) != 0) sb.Append('H');
        if ((a & FileAttributes.System) != 0) sb.Append('S');
        if ((a & FileAttributes.Archive) != 0) sb.Append('A');
        if ((a & FileAttributes.Compressed) != 0) sb.Append('C');
        if ((a & FileAttributes.Encrypted) != 0) sb.Append('E');
        if ((a & FileAttributes.Temporary) != 0) sb.Append('T');
        if ((a & FileAttributes.Offline) != 0) sb.Append('O');
        return sb.ToString();
    }

    private static string Q(string s) => s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
