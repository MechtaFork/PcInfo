using System.Text.RegularExpressions;
using PcInfo.Core.Search;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 14, поиск файлов: индекс и язык запросов против простого обхода на случайных деревьях - те же записи, в порядке
/// сортировки; живые изменения (добавить, удалить, переименовать) не расходятся с пересборкой; сохранение и загрузка.
/// </summary>
public class Stage14Laws
{
    private static readonly DateTime Now = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Local);
    private static readonly string[] Words = { "report", "отчёт", "photo", "Café", "data", "backup", "main", "readme", "x" };
    private static readonly string[] Exts = { "txt", "mp3", "mp4", "jpg", "zip", "exe", "pdf", "", "TXT" };

    private static FileIndex Random(int seed, int n)
    {
        var rnd = new Random(seed);
        var idx = new FileIndex();
        var root = idx.Add(-1, new IndexEntry(@"C:\", true, 0, Now.ToUniversalTime(), Now.ToUniversalTime(), Now.ToUniversalTime(), FileAttributes.Directory));
        var dirs = new List<int> { root };
        for (var i = 0; i < n; i++)
        {
            var parent = dirs[rnd.Next(dirs.Count)];
            var dir = rnd.Next(5) == 0;
            var ext = Exts[rnd.Next(Exts.Length)];
            var name = Words[rnd.Next(Words.Length)] + rnd.Next(100) + (dir || ext.Length == 0 ? "" : "." + ext);
            var mod = Now.ToUniversalTime().AddHours(-rnd.Next(0, 24 * 400));
            var attr = (dir ? FileAttributes.Directory : 0) | (rnd.Next(6) == 0 ? FileAttributes.Hidden : 0) | (rnd.Next(8) == 0 ? FileAttributes.ReadOnly : 0);
            var k = idx.Add(parent, new IndexEntry(name, dir, dir ? 0 : rnd.NextInt64(0, 300L << 20), mod, mod.AddDays(-rnd.Next(30)), mod, attr));
            if (dir && !dirs.Contains(k)) dirs.Add(k);
        }
        return idx;
    }

    /// <summary>Простой обход: все живые записи, проверка тем же предикатом, сортировка заново.</summary>
    private static List<int> Naive(FileIndex idx, QNode q, SearchSort sort, bool desc)
    {
        var pred = SearchEngine.Compile(idx, q, Now);
        var all = Enumerable.Range(0, idx.Capacity).Where(i => !idx.IsDeleted(i) && pred(i)).ToList();
        Comparison<int> cmp = sort switch
        {
            SearchSort.Name => (a, b) => string.CompareOrdinal(idx.Lower(a), idx.Lower(b)) is var c && c != 0 ? c : a.CompareTo(b),
            SearchSort.Size => (a, b) => idx.Size(a).CompareTo(idx.Size(b)) is var c && c != 0 ? c : a.CompareTo(b),
            SearchSort.Modified => (a, b) => idx.Modified(a).CompareTo(idx.Modified(b)) is var c && c != 0 ? c : a.CompareTo(b),
            SearchSort.Created => (a, b) => idx.Created(a).CompareTo(idx.Created(b)) is var c && c != 0 ? c : a.CompareTo(b),
            _ => (a, b) => string.Compare(idx.Path(a), idx.Path(b), StringComparison.OrdinalIgnoreCase) is var c && c != 0 ? c : a.CompareTo(b),
        };
        all.Sort(cmp);
        if (desc) all.Reverse();
        return all;
    }

    private static readonly string[] Queries =
    {
        "", "report", "REPORT", "case:Report", "отч", "rep|photo", "!x", "data !zip", "<photo | report> ext:jpg;mp4", "*.txt", "photo??.jpg",
        "ext:mp3", "size:>10mb", "size:1mb..50mb", "size:<=1kb", "size:huge", "dm:today", "dm:thisweek", "dm:lastyear", "dm:2026-11-01..2026-12-01",
        "attrib:H", "attrib:HR", "folder:", "file: report", "empty:", "dupe:", "depth:2", "depth:>=3", "regex:^data\\d+\\.", "regex:[", "nodiacritics:cafe",
        "ww:x", "wholepath:c:\\report", "path:\\data", "parent:C:\\", "\"main 1\"", "!!x", "|", "<", "size:", "dm:never", "ext:",
    };

    [Fact]
    public void Запросы_совпадают_с_простым_обходом_в_порядке_сортировки()
    {
        foreach (var seed in new[] { 1401, 1402, 1403 })
        {
            var idx = Random(seed, 3000);
            foreach (var text in Queries)
            {
                var q = QueryParser.Parse(text);
                foreach (var sort in Enum.GetValues<SearchSort>())
                    foreach (var desc in new[] { false, true })
                        Assert.True(Naive(idx, q, sort, desc).SequenceEqual(SearchEngine.Run(idx, q, sort, desc, Now)), $"{seed} «{text}» {sort} {desc}");
            }
        }
    }

    [Fact]
    public void Разбор_запросов_и_функции_по_отдельности()
    {
        Assert.Equal(new QTerm("", "report"), QueryParser.Parse("report"));
        Assert.IsType<QOr>(QueryParser.Parse("a|b"));
        Assert.Equal(new QNot(new QTerm("", "a")), QueryParser.Parse("!a"));
        Assert.Equal(new QTerm("", "main 1"), QueryParser.Parse("\"main 1\""));
        Assert.Equal(new QTerm("size", ">1gb"), QueryParser.Parse("size:>1gb"));
        Assert.Equal(new QTerm("", "x", Case: true, WholeWord: true), QueryParser.Parse("case:ww:x"));
        Assert.Equal(new QTerm("", "foo:bar"), QueryParser.Parse("foo:bar"));
        var g = Assert.IsType<QAnd>(QueryParser.Parse("<a|b> c"));
        Assert.IsType<QOr>(g.Items[0]);
        Assert.Equal((1L << 30) + 1, SearchEngine.SizeRange(">1gb").Lo);
        Assert.Equal((0L, 1023L), SearchEngine.SizeRange("<1kb"));
        Assert.Equal((1L << 20, 10L << 20), SearchEngine.SizeRange("1mb..10mb"));
        Assert.Equal((12345L, 12345L), SearchEngine.SizeRange("12345"));
        Assert.Equal(1536L, SearchEngine.Bytes("1,5k"));
        Assert.Null(SearchEngine.Bytes("abc"));
        var (f, t) = SearchEngine.DateRange("thisweek", new DateTime(2026, 12, 12)); // суббота
        Assert.Equal((new DateTime(2026, 12, 7), new DateTime(2026, 12, 14)), (f, t));
        Assert.Equal((new DateTime(2026, 12, 11), new DateTime(2026, 12, 12)), SearchEngine.DateRange("вчера", new DateTime(2026, 12, 12, 10, 0, 0)));
        Assert.Equal((new DateTime(2026, 11, 1), new DateTime(2026, 12, 1)), SearchEngine.DateRange("lastmonth", new DateTime(2026, 12, 12)));
        Assert.Equal((new DateTime(2026, 3, 5), new DateTime(2026, 3, 6)), SearchEngine.DateRange("05.03.2026", Now));
        Assert.Equal((int)(FileAttributes.Hidden | FileAttributes.System), SearchEngine.Attr("hs"));
        Assert.Equal("Cafe ёлка".Replace("ё", "е"), SearchEngine.Fold("Café ёлка"));
        Assert.Equal((2, 4), SearchEngine.Highlight("MyReport.txt", QueryParser.Parse("ext:txt repo")));
        Assert.Equal((-1, 0), SearchEngine.Highlight("a.txt", QueryParser.Parse("*.txt")));
        Assert.True(SearchEngine.HasContent(QueryParser.Parse("a !content:b")));
        Assert.Null(QueryParser.FilterNode(QuickFilter.All));
        Assert.Equal(new QTerm("folder", ""), QueryParser.FilterNode(QuickFilter.Folders));
        // случайные строки не роняют разбор и поиск
        var rnd = new Random(1404);
        var idx = Random(1405, 300);
        const string alphabet = "ab|!<>()\":*?.\\ size:dm:ext:regex:case:1gb..>";
        for (var i = 0; i < 3000; i++)
        {
            var s = new string(Enumerable.Range(0, rnd.Next(0, 24)).Select(_ => alphabet[rnd.Next(alphabet.Length)]).ToArray());
            _ = SearchEngine.Run(idx, QueryParser.Parse(s), SearchSort.Name, false, Now);
        }
    }

    [Fact]
    public void Живые_изменения_не_расходятся_с_пересборкой_и_сохранение()
    {
        var rnd = new Random(1406);
        var idx = Random(1407, 2000);
        idx.BuildOrders();
        for (var step = 0; step < 300; step++)
        {
            var live = Enumerable.Range(0, idx.Capacity).Where(i => !idx.IsDeleted(i)).ToList();
            var i = live[rnd.Next(live.Count)];
            switch (rnd.Next(3))
            {
                case 0 when idx.IsDir(i):
                    idx.Add(i, new IndexEntry("new" + step + ".txt", false, step, Now.ToUniversalTime(), Now.ToUniversalTime(), Now.ToUniversalTime(), 0));
                    break;
                case 1 when idx.Parent(i) >= 0:
                    var before = idx.Count;
                    var n = idx.Remove(i);
                    Assert.Equal(before - n, idx.Count);
                    Assert.Equal(-1, idx.FindPath(idx.Path(i)) is var f && f == i ? 0 : -1);
                    break;
                case 2 when idx.Parent(i) >= 0:
                    var name = "ren" + step + (idx.IsDir(i) ? "" : ".dat");
                    if (idx.Find(idx.Parent(i), name) < 0) idx.Rename(i, name);
                    Assert.Equal(i, idx.FindPath(idx.Path(i)));
                    break;
            }
        }
        // пересборка через сохранение: те же пути у тех же запросов
        var ms = new MemoryStream();
        idx.Save(ms);
        ms.Position = 0;
        var loaded = FileIndex.Load(ms)!;
        Assert.Equal(idx.Count, loaded.Count);
        Assert.Equal(idx.Folders, loaded.Folders);
        foreach (var text in Queries.Take(25))
        {
            var q = QueryParser.Parse(text);
            Assert.Equal(SearchEngine.Run(idx, q, SearchSort.Path, false, Now).Select(idx.Path), SearchEngine.Run(loaded, q, SearchSort.Path, false, Now).Select(loaded.Path));
            Assert.Equal(Naive(idx, q, SearchSort.Name, false), SearchEngine.Run(idx, q, SearchSort.Name, false, Now));
        }
        // чужой и битый файл - null
        Assert.Null(FileIndex.Load(new MemoryStream(new byte[] { 1, 2, 3 })));
        var bytes = ms.ToArray();
        for (var k = 0; k < 200; k++)
        {
            var bad = bytes.Take(rnd.Next(bytes.Length)).ToArray();
            _ = FileIndex.Load(new MemoryStream(bad));
        }
    }

    [Fact]
    public void Поиск_по_содержимому_только_среди_найденного_и_с_отменой()
    {
        var idx = new FileIndex();
        var u = Now.ToUniversalTime();
        var r = idx.Add(-1, new IndexEntry(@"D:\", true, 0, u, u, u, FileAttributes.Directory));
        var a = idx.Add(r, new IndexEntry("a.txt", false, 10, u, u, u, 0));
        var b = idx.Add(r, new IndexEntry("b.txt", false, 10, u, u, u, 0));
        idx.Add(r, new IndexEntry("big.txt", false, 30L << 20, u, u, u, 0));
        var files = new Dictionary<string, string> { [@"D:\a.txt"] = "hello WORLD", [@"D:\b.txt"] = "nothing", [@"D:\big.txt"] = "world" };
        var q = QueryParser.Parse("ext:txt content:world");
        var cand = SearchEngine.Run(idx, q, SearchSort.Name, false, Now);
        var read = new List<string>();
        var res = SearchEngine.ContentFilter(idx, q, cand, p => { read.Add(p); return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(files[p])); }, null, default);
        Assert.Equal(new[] { a }, res);
        Assert.DoesNotContain(@"D:\big.txt", read); // больше 20 МБ не читается
        Assert.Contains(b, cand);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SearchEngine.ContentFilter(idx, q, cand, _ => null, null, cts.Token));
    }
}
