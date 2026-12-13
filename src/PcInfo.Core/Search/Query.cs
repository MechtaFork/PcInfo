using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PcInfo.Core.Search;

/// <summary>Узел разобранного запроса.</summary>
public abstract record QNode;
public sealed record QAnd(IReadOnlyList<QNode> Items) : QNode;
public sealed record QOr(IReadOnlyList<QNode> Items) : QNode;
public sealed record QNot(QNode Item) : QNode;
/// <summary>Условие: функция (пусто - текст по имени), значение, модификаторы (регистр, целое слово, путь целиком, без диакритики).</summary>
public sealed record QTerm(string Func, string Value, bool Case = false, bool WholeWord = false, bool WholePath = false, bool NoDiacritics = false) : QNode;

/// <summary>Быстрые фильтры одной кнопкой (расширения - как у Everything, свои списки).</summary>
public enum QuickFilter { All, Audio, Video, Images, Documents, Archives, Programs, Folders }

/// <summary>
/// Язык запросов «Поиска файлов»: слова через пробел - И, «|» - ИЛИ, «!» - НЕ, &lt; &gt; или ( ) - группы, «"...»" - фраза с
/// пробелами, * ? - шаблон имени целиком, regex: - регулярное выражение; функции path: ext: size: dm: dc: da: attrib:
/// parent: depth: dupe: empty: content: file: folder:, модификаторы case: ww: wholepath: nodiacritics:. Разбор не бросает:
/// непонятное - обычный текст. Чистые функции - законы на случайных запросах против простого обхода.
/// </summary>
public static class QueryParser
{
    public static readonly string[] Functions = { "path", "ext", "size", "dm", "dc", "da", "attrib", "parent", "depth", "dupe", "empty", "content", "file", "folder", "regex" };
    private static readonly string[] Modifiers = { "case", "ww", "wholeword", "wholepath", "nodiacritics" };

    public static QNode Parse(string? text)
    {
        var tokens = Lex(text ?? "");
        var pos = 0;
        var node = ParseOr(tokens, ref pos);
        return node;
    }

    private static List<string> Lex(string s)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        void Flush() { if (sb.Length > 0) { res.Add(sb.ToString()); sb.Clear(); } }
        foreach (var c in s)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); continue; }
            if (quoted) { sb.Append(c); continue; }
            if (char.IsWhiteSpace(c)) { Flush(); continue; }
            if (c is '|' or '<' or '>' or '(' or ')')
            {
                // < и > внутри size:/dm: - сравнение, а не группа
                if (c is '<' or '>' && sb.Length > 0 && sb[^1] == ':') { sb.Append(c); continue; }
                if (c is '<' or '>' && sb.Length > 0 && sb.ToString().Contains(':') && sb[^1] != ':' && IsCompare(sb.ToString())) { sb.Append(c); continue; }
                Flush();
                res.Add(c.ToString());
                continue;
            }
            sb.Append(c);
        }
        Flush();
        return res;
    }

    private static bool IsCompare(string s) => Regex.IsMatch(s, @"^(size|dm|dc|da|depth):[<>=]*$", RegexOptions.IgnoreCase);

    private static QNode ParseOr(List<string> t, ref int pos)
    {
        var items = new List<QNode> { ParseAnd(t, ref pos) };
        while (pos < t.Count && t[pos] == "|")
        {
            pos++;
            items.Add(ParseAnd(t, ref pos));
        }
        return items.Count == 1 ? items[0] : new QOr(items);
    }

    private static QNode ParseAnd(List<string> t, ref int pos)
    {
        var items = new List<QNode>();
        while (pos < t.Count && t[pos] is not ("|" or ">" or ")"))
        {
            var n = ParseUnary(t, ref pos);
            if (n is not null) items.Add(n);
        }
        return items.Count == 1 ? items[0] : new QAnd(items);
    }

    private static QNode? ParseUnary(List<string> t, ref int pos)
    {
        var tok = t[pos];
        if (tok is "<" or "(")
        {
            pos++;
            var inner = ParseOr(t, ref pos);
            if (pos < t.Count && t[pos] is ">" or ")") pos++;
            return inner;
        }
        pos++;
        if (tok.StartsWith('!') && tok.Length > 1)
        {
            var rest = tok[1..];
            var tmp = new List<string> { rest };
            var p = 0;
            return ParseUnary(tmp, ref p) is { } x ? new QNot(x) : null;
        }
        if (tok == "!")
        {
            if (pos >= t.Count) return null;
            return ParseUnary(t, ref pos) is { } x ? new QNot(x) : null;
        }
        return Term(tok);
    }

    private static QNode Term(string tok)
    {
        bool cs = false, ww = false, wp = false, nd = false;
        while (true)
        {
            var m = Modifiers.FirstOrDefault(x => tok.StartsWith(x + ":", StringComparison.OrdinalIgnoreCase));
            if (m is null) break;
            tok = tok[(m.Length + 1)..];
            switch (m) { case "case": cs = true; break; case "ww" or "wholeword": ww = true; break; case "wholepath": wp = true; break; default: nd = true; break; }
        }
        var colon = tok.IndexOf(':');
        if (colon > 0)
        {
            var f = tok[..colon].ToLowerInvariant();
            if (Functions.Contains(f)) return new QTerm(f, Unquote(tok[(colon + 1)..]), cs, ww, wp, nd);
        }
        return new QTerm("", Unquote(tok), cs, ww, wp, nd);
    }

    private static string Unquote(string s) => s.Replace("\"", "");

    /// <summary>Расширения быстрых фильтров.</summary>
    public static readonly IReadOnlyDictionary<QuickFilter, string> FilterExt = new Dictionary<QuickFilter, string>
    {
        [QuickFilter.Audio] = "mp3;flac;wav;ogg;m4a;aac;wma;opus;aiff",
        [QuickFilter.Video] = "mp4;mkv;avi;mov;wmv;webm;m4v;flv;mpg;mpeg;ts",
        [QuickFilter.Images] = "jpg;jpeg;png;gif;bmp;webp;tif;tiff;heic;svg;ico;raw;psd",
        [QuickFilter.Documents] = "pdf;doc;docx;xls;xlsx;ppt;pptx;txt;md;rtf;odt;ods;csv;epub",
        [QuickFilter.Archives] = "zip;rar;7z;tar;gz;bz2;xz;iso;cab",
        [QuickFilter.Programs] = "exe;msi;msix;bat;cmd;ps1;com;appx",
    };

    /// <summary>Быстрый фильтр как запрос (добавляется через И).</summary>
    public static QNode? FilterNode(QuickFilter f) => f switch
    {
        QuickFilter.All => null,
        QuickFilter.Folders => new QTerm("folder", ""),
        _ => new QTerm("ext", FilterExt[f]),
    };
}

/// <summary>
/// Выполнение запроса по индексу: условия собираются в функцию один раз, записи проверяются кусками параллельно в порядке
/// выбранной сортировки - результат сразу отсортирован и устойчив. content: (по содержимому) - отдельно, медленно.
/// </summary>
public static class SearchEngine
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static List<int> Run(FileIndex idx, QNode query, SearchSort sort, bool desc, DateTime nowLocal, int limit = int.MaxValue, CancellationToken ct = default)
    {
        lock (idx.Gate)
        {
            var pred = Compile(idx, query, nowLocal);
            var order = idx.Order(sort);
            var n = order.Length;
            var chunk = 32768;
            var parts = new List<int>[(n + chunk - 1) / chunk];
            Parallel.For(0, parts.Length, new ParallelOptions { CancellationToken = ct }, c =>
            {
                var list = new List<int>();
                var from = desc ? n - 1 - c * chunk : c * chunk;
                for (var k = 0; k < chunk; k++)
                {
                    var at = desc ? from - k : from + k;
                    if (at < 0 || at >= n) break;
                    var i = order[at];
                    if (!idx.IsDeleted(i) && pred(i)) list.Add(i);
                }
                parts[c] = list;
            });
            var res = new List<int>();
            foreach (var p in parts)
            {
                res.AddRange(p);
                if (res.Count >= limit) { res.RemoveRange(limit, res.Count - limit); break; }
            }
            return res;
        }
    }

    /// <summary>Есть ли в запросе content: (тогда - по содержимому, с ходом и отменой).</summary>
    public static bool HasContent(QNode q) => q switch
    {
        QTerm t => t.Func == "content",
        QAnd a => a.Items.Any(HasContent),
        QOr o => o.Items.Any(HasContent),
        QNot n => HasContent(n.Item),
        _ => false,
    };

    public static Func<int, bool> Compile(FileIndex idx, QNode q, DateTime nowLocal) => q switch
    {
        QAnd a when a.Items.Count == 0 => _ => true,
        QAnd a => All(a.Items.Select(x => Compile(idx, x, nowLocal)).ToArray()),
        QOr o => Any(o.Items.Select(x => Compile(idx, x, nowLocal)).ToArray()),
        QNot n => Not(Compile(idx, n.Item, nowLocal)),
        QTerm t => Term(idx, t, nowLocal),
        _ => _ => true,
    };

    private static Func<int, bool> All(Func<int, bool>[] f) => i => { foreach (var x in f) if (!x(i)) return false; return true; };
    private static Func<int, bool> Any(Func<int, bool>[] f) => i => { foreach (var x in f) if (x(i)) return true; return false; };
    private static Func<int, bool> Not(Func<int, bool> f) => i => !f(i);

    /// <summary>Без диакритики: «é» = «e», «ё» = «е».</summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Шаблон * ? - регулярное выражение на всю строку.</summary>
    public static Regex Wildcard(string pattern, bool cs) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", (cs ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant);

    private static Func<int, bool> Term(FileIndex idx, QTerm t, DateTime now)
    {
        switch (t.Func)
        {
            case "":
            case "path":
                if (t.Value.Length == 0) return _ => true;
                var usePath = t.Func == "path" || t.WholePath || t.Value.Contains('\\');
                if (t.Value.Contains('*') || t.Value.Contains('?'))
                {
                    var rx = Wildcard(t.NoDiacritics ? Fold(t.Value) : t.Value, t.Case);
                    return i => rx.IsMatch(Text(idx, i, usePath, t.NoDiacritics));
                }
                if (t.WholeWord)
                {
                    var rx = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(t.NoDiacritics ? Fold(t.Value) : t.Value) + @"(?![\p{L}\p{N}])", t.Case ? RegexOptions.None : RegexOptions.IgnoreCase);
                    return i => rx.IsMatch(Text(idx, i, usePath, t.NoDiacritics));
                }
                if (!t.Case && !usePath && !t.NoDiacritics)
                {
                    var v = t.Value.ToLowerInvariant();
                    return i => idx.Lower(i).Contains(v, StringComparison.Ordinal);
                }
                var val = t.NoDiacritics ? Fold(t.Value) : t.Value;
                var cmp = t.Case ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                return i => Text(idx, i, usePath, t.NoDiacritics).Contains(val, cmp);
            case "regex":
                Regex re;
                try { re = new Regex(t.Value, (t.Case ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
                catch (ArgumentException) { return _ => false; } // неверное выражение - ничего не найдено, не падение
                return i =>
                {
                    try { return re.IsMatch(t.WholePath ? idx.Path(i) : idx.Name(i)); }
                    catch (RegexMatchTimeoutException) { return false; }
                };
            case "ext":
                var exts = t.Value.Split(';', ',').Select(e => e.Trim().TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0).ToHashSet();
                return i =>
                {
                    if (idx.IsDir(i)) return false;
                    var l = idx.Lower(i);
                    var dot = l.LastIndexOf('.');
                    return dot >= 0 ? exts.Contains(l[(dot + 1)..]) : exts.Contains("");
                };
            case "size":
                var (lo, hi) = SizeRange(t.Value);
                return i => !idx.IsDir(i) && idx.Size(i) >= lo && idx.Size(i) <= hi;
            case "dm":
            case "dc":
            case "da":
                var (from, to) = DateRange(t.Value, now);
                var kind = t.Func;
                return i =>
                {
                    var d = (kind == "dm" ? idx.Modified(i) : kind == "dc" ? idx.Created(i) : idx.Accessed(i)).ToLocalTime();
                    return d >= from && d < to;
                };
            case "attrib":
                var want = Attr(t.Value);
                return i => ((int)idx.Attributes(i) & want) == want;
            case "parent":
                var pv = t.Value.TrimEnd('\\');
                return i => idx.Parent(i) >= 0 && string.Equals(idx.Path(idx.Parent(i)).TrimEnd('\\'), pv, StringComparison.OrdinalIgnoreCase);
            case "depth":
                var (dlo, dhi) = IntRange(t.Value);
                return i => idx.Depth(i) is var d && d >= dlo && d <= dhi;
            case "dupe":
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var k = 0; k < idx.Capacity; k++) if (!idx.IsDeleted(k)) counts[idx.Lower(k)] = counts.GetValueOrDefault(idx.Lower(k)) + 1;
                return i => counts.GetValueOrDefault(idx.Lower(i)) > 1;
            case "empty":
                return i => idx.IsDir(i) && idx.Children(i) == 0;
            case "file":
                return i => !idx.IsDir(i);
            case "folder":
                return i => idx.IsDir(i);
            case "content":
                return _ => true; // проверяется отдельно (ContentMatches) - медленно, с ходом
            default:
                return _ => true;
        }
    }

    private static string Text(FileIndex idx, int i, bool path, bool fold)
    {
        var s = path ? idx.Path(i) : idx.Name(i);
        return fold ? Fold(s) : s;
    }

    /// <summary>Размер: «>1gb», «1mb..10mb», «&lt;=500kb», «12345», слова empty/tiny/small/medium/large/huge/gigantic (как у Everything).</summary>
    public static (long Lo, long Hi) SizeRange(string v)
    {
        v = v.Trim().ToLowerInvariant();
        switch (v)
        {
            case "empty": return (0, 0);
            case "tiny": return (1, 10 * 1024);
            case "small": return (10 * 1024 + 1, 100 * 1024);
            case "medium": return (100 * 1024 + 1, 1L << 20);
            case "large": return ((1L << 20) + 1, 16L << 20);
            case "huge": return ((16L << 20) + 1, 128L << 20);
            case "gigantic": return ((128L << 20) + 1, long.MaxValue);
        }
        var dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0) return (Bytes(v[..dots]) ?? 0, Bytes(v[(dots + 2)..]) ?? long.MaxValue);
        if (v.StartsWith(">=")) return (Bytes(v[2..]) ?? 0, long.MaxValue);
        if (v.StartsWith("<=")) return (0, Bytes(v[2..]) ?? long.MaxValue);
        if (v.StartsWith('>')) return ((Bytes(v[1..]) ?? -1) + 1, long.MaxValue);
        if (v.StartsWith('<')) return (0, (Bytes(v[1..]) ?? long.MaxValue) - 1);
        if (v.StartsWith('=')) v = v[1..];
        return Bytes(v) is { } b ? (b, b) : (long.MinValue, long.MinValue); // непонятное - ничего
    }

    /// <summary>«10mb» -> байты (k, kb, m, mb, g, gb, t, tb - по 1024); непонятное - null.</summary>
    public static long? Bytes(string s)
    {
        s = s.Trim().ToLowerInvariant();
        long mul = 1;
        foreach (var (suf, m) in new[] { ("tb", 1L << 40), ("gb", 1L << 30), ("mb", 1L << 20), ("kb", 1L << 10), ("t", 1L << 40), ("g", 1L << 30), ("m", 1L << 20), ("k", 1L << 10), ("b", 1L) })
            if (s.EndsWith(suf)) { mul = m; s = s[..^suf.Length]; break; }
        if (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, Inv, out var d) || d < 0 || double.IsNaN(d)) return null;
        var r = d * mul;
        return r >= long.MaxValue ? long.MaxValue : (long)Math.Round(r);
    }

    private static (int, int) IntRange(string v)
    {
        v = v.Trim();
        int P(string x, int dflt) => int.TryParse(x, NumberStyles.Integer, Inv, out var r) ? r : dflt;
        var dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0) return (P(v[..dots], 0), P(v[(dots + 2)..], int.MaxValue));
        if (v.StartsWith(">=")) return (P(v[2..], 0), int.MaxValue);
        if (v.StartsWith("<=")) return (0, P(v[2..], int.MaxValue));
        if (v.StartsWith('>')) return (P(v[1..], -1) + 1, int.MaxValue);
        if (v.StartsWith('<')) return (0, P(v[1..], int.MaxValue) - 1);
        var n = P(v, -1);
        return (n, n);
    }

    /// <summary>
    /// Даты (местное время): today, yesterday, thisweek, lastweek, thismonth, lastmonth, thisyear, lastyear,
    /// сегодня/вчера/наэтойнеделе, ГГГГ-ММ-ДД, ДД.ММ.ГГГГ, диапазон a..b, >дата, &lt;дата. Вернуть [с, до).
    /// </summary>
    public static (DateTime From, DateTime To) DateRange(string v, DateTime now)
    {
        v = v.Trim().ToLowerInvariant();
        var today = now.Date;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        switch (v)
        {
            case "today" or "сегодня": return (today, today.AddDays(1));
            case "yesterday" or "вчера": return (today.AddDays(-1), today);
            case "thisweek" or "наэтойнеделе": return (monday, monday.AddDays(7));
            case "lastweek" or "напрошлойнеделе": return (monday.AddDays(-7), monday);
            case "thismonth": return (new DateTime(today.Year, today.Month, 1), new DateTime(today.Year, today.Month, 1).AddMonths(1));
            case "lastmonth": return (new DateTime(today.Year, today.Month, 1).AddMonths(-1), new DateTime(today.Year, today.Month, 1));
            case "thisyear": return (new DateTime(today.Year, 1, 1), new DateTime(today.Year + 1, 1, 1));
            case "lastyear": return (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year, 1, 1));
        }
        var dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0) return (Date(v[..dots]) ?? DateTime.MinValue, (Date(v[(dots + 2)..]) ?? DateTime.MaxValue.AddDays(-1)).AddDays(1));
        if (v.StartsWith(">=")) return (Date(v[2..]) ?? DateTime.MaxValue, DateTime.MaxValue);
        if (v.StartsWith('>')) return ((Date(v[1..]) ?? DateTime.MaxValue.AddDays(-1)).AddDays(1), DateTime.MaxValue);
        if (v.StartsWith("<=")) return (DateTime.MinValue, (Date(v[2..]) ?? DateTime.MinValue).AddDays(1));
        if (v.StartsWith('<')) return (DateTime.MinValue, Date(v[1..]) ?? DateTime.MinValue);
        return Date(v) is { } d ? (d, d.AddDays(1)) : (DateTime.MaxValue, DateTime.MaxValue);
    }

    private static DateTime? Date(string s) =>
        DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM", "yyyy" }, Inv, DateTimeStyles.None, out var d) ? d.Date : null;

    /// <summary>attrib:HSR - буквы атрибутов (R, H, S, D, A, C, E, T, O); все должны быть.</summary>
    public static int Attr(string v)
    {
        var m = 0;
        foreach (var c in v.ToUpperInvariant())
            m |= c switch
            {
                'R' => (int)FileAttributes.ReadOnly, 'H' => (int)FileAttributes.Hidden, 'S' => (int)FileAttributes.System,
                'D' => (int)FileAttributes.Directory, 'A' => (int)FileAttributes.Archive, 'C' => (int)FileAttributes.Compressed,
                'E' => (int)FileAttributes.Encrypted, 'T' => (int)FileAttributes.Temporary, 'O' => (int)FileAttributes.Offline, _ => 0,
            };
        return m;
    }

    /// <summary>
    /// content: по содержимому - только среди найденного по остальным условиям, только файлы до 20 МБ, текст как UTF-8;
    /// read - чтение файла (в законах - своё). Ход - через progress (сколько проверено), отмена - ct.
    /// </summary>
    public static List<int> ContentFilter(FileIndex idx, QNode q, IReadOnlyList<int> candidates, Func<string, Stream?> read, IProgress<int>? progress, CancellationToken ct)
    {
        var terms = new List<string>();
        void Collect(QNode n)
        {
            switch (n)
            {
                case QTerm t when t.Func == "content": terms.Add(t.Value); break;
                case QAnd a: foreach (var x in a.Items) Collect(x); break;
            }
        }
        Collect(q);
        if (terms.Count == 0) return candidates.ToList();
        var res = new List<int>();
        var done = 0;
        foreach (var i in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (++done % 64 == 0) progress?.Report(done);
            if (idx.IsDir(i) || idx.Size(i) > 20L << 20) continue;
            try
            {
                using var s = read(idx.Path(i));
                if (s is null) continue;
                using var r = new StreamReader(s, Encoding.UTF8, true);
                var text = r.ReadToEnd();
                if (terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) res.Add(i);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        progress?.Report(done);
        return res;
    }

    /// <summary>Подсветка: где в имени совпадение первого текстового слова (для жирного в таблице); нет - (-1, 0).</summary>
    public static (int Start, int Length) Highlight(string name, QNode q)
    {
        var t = First(q);
        if (t is null || t.Value.Length == 0 || t.Value.Contains('*') || t.Value.Contains('?')) return (-1, 0);
        var at = name.IndexOf(t.Value, t.Case ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        return at < 0 ? (-1, 0) : (at, t.Value.Length);
    }

    private static QTerm? First(QNode q) => q switch
    {
        QTerm { Func: "" } t => t,
        QAnd a => a.Items.Select(First).FirstOrDefault(x => x is not null),
        QOr o => o.Items.Select(First).FirstOrDefault(x => x is not null),
        _ => null,
    };
}
