namespace PcInfo.Core.DiskUsage;

/// <summary>Насколько безопасно удалять: «можно» (кеш, сам пересоздаётся), «проверьте сами» (нужна галочка), только показ.</summary>
public enum JunkSafety { Safe, Review, ShowOnly }

/// <summary>
/// Известное место кеша или мусора: шаблоны путей от переменных окружения (без личных путей в коде), «*» - одна папка
/// любого имени (профили браузера), что это и безопасно ли. Для файлов - фильтр по расширению и возрасту.
/// </summary>
public sealed record JunkLocation(string Id, string NameKey, string NoteKey, JunkSafety Safety, IReadOnlyList<string> Templates,
    bool NeedsAdmin = false, IReadOnlyList<string>? FileMasks = null, int MinAgeDays = 0);

/// <summary>Найденное место: какая запись, путь, размер, файлов.</summary>
public sealed record JunkHit(JunkLocation Location, string Path, long Bytes, long Files);

/// <summary>Удаление в Корзину (в законах - поддельное, пишет, что просили удалить).</summary>
public interface IRecycler
{
    /// <summary>Отправить пути в Корзину Windows. Вернуть, сколько отправлено.</summary>
    int Recycle(IReadOnlyList<string> paths);
}

/// <summary>
/// Кеш и мусор отдельным разделом (этап 11, Алексей 31.10: «видеть отдельно кеш и то, что можно удалить»). «Можно
/// удалить» - только из этого белого списка; удаление - только в Корзину, по подтверждению, только выбранное;
/// системные файлы, профили и данные программ без явной галочки не трогаются, само ничего не удаляется.
/// </summary>
public static class Junk
{
    public static readonly IReadOnlyList<JunkLocation> Known = new JunkLocation[]
    {
        new("temp", "Junk.Temp", "Junk.Temp.Note", JunkSafety.Safe, new[] { "%TEMP%" }),
        new("wintemp", "Junk.WinTemp", "Junk.WinTemp.Note", JunkSafety.Safe, new[] { "%WINDIR%\\Temp" }, NeedsAdmin: true),
        new("chrome", "Junk.Chrome", "Junk.Browser.Note", JunkSafety.Safe, new[]
        {
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache", "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\GPUCache",
        }),
        new("edge", "Junk.Edge", "Junk.Browser.Note", JunkSafety.Safe, new[]
        {
            "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\Cache", "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\GPUCache",
        }),
        new("firefox", "Junk.Firefox", "Junk.Browser.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\Mozilla\\Firefox\\Profiles\\*\\cache2" }),
        new("wupdate", "Junk.WinUpdate", "Junk.WinUpdate.Note", JunkSafety.Safe, new[] { "%WINDIR%\\SoftwareDistribution\\Download" }, NeedsAdmin: true),
        new("shader", "Junk.Shader", "Junk.Shader.Note", JunkSafety.Safe, new[]
        {
            "%LOCALAPPDATA%\\D3DSCache", "%LOCALAPPDATA%\\NVIDIA\\DXCache", "%LOCALAPPDATA%\\NVIDIA\\GLCache", "%LOCALAPPDATA%\\AMD\\DxCache",
        }),
        new("npm", "Junk.Npm", "Junk.Pkg.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\npm-cache", "%APPDATA%\\npm-cache" }),
        new("pip", "Junk.Pip", "Junk.Pkg.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\pip\\Cache" }),
        new("nuget", "Junk.Nuget", "Junk.Pkg.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\NuGet\\v3-cache", "%LOCALAPPDATA%\\NuGet\\plugins-cache" }),
        new("gradle", "Junk.Gradle", "Junk.Pkg.Note", JunkSafety.Safe, new[] { "%USERPROFILE%\\.gradle\\caches" }),
        new("dumps", "Junk.Dumps", "Junk.Dumps.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\CrashDumps" }),
        new("minidump", "Junk.Minidump", "Junk.Dumps.Note", JunkSafety.Safe, new[] { "%WINDIR%\\Minidump" }, NeedsAdmin: true),
        new("wer", "Junk.Wer", "Junk.Wer.Note", JunkSafety.Safe, new[] { "%LOCALAPPDATA%\\Microsoft\\Windows\\WER\\ReportArchive", "%PROGRAMDATA%\\Microsoft\\Windows\\WER\\ReportArchive" }),
        new("installers", "Junk.Installers", "Junk.Installers.Note", JunkSafety.Review, new[] { "%USERPROFILE%\\Downloads" },
            FileMasks: new[] { "*.exe", "*.msi", "*.msix", "*setup*.zip", "*portable*.zip" }, MinAgeDays: 30),
        new("winlogs", "Junk.WinLogs", "Junk.WinLogs.Note", JunkSafety.Review, new[] { "%WINDIR%\\Logs\\CBS", "%WINDIR%\\Logs\\DISM", "%WINDIR%\\Panther" },
            NeedsAdmin: true, FileMasks: new[] { "*.log", "*.cab", "*.etl" }, MinAgeDays: 14),
        new("recycle", "Junk.Recycle", "Junk.Recycle.Note", JunkSafety.ShowOnly, Array.Empty<string>()),
    };

    /// <summary>
    /// Найти места мусора и посчитать размер каждого (для мест с масками - только подходящие файлы старше срока).
    /// Корзина считается отдельно (<paramref name="recycleBytes"/>), её не очищаем - только показ.
    /// </summary>
    public static IReadOnlyList<JunkHit> Scan(Func<string, string?> env, IFileWalker fs, Func<string, IEnumerable<string>> dirs, Func<string, bool> exists,
        DateTime nowUtc, CancellationToken ct, Func<(long Bytes, long Files)?>? recycleBytes = null)
    {
        var hits = new List<JunkHit>();
        foreach (var loc in Known)
        {
            ct.ThrowIfCancellationRequested();
            if (loc.Id == "recycle")
            {
                if (recycleBytes?.Invoke() is { } rb && rb.Bytes > 0) hits.Add(new JunkHit(loc, "", rb.Bytes, rb.Files));
                continue;
            }
            foreach (var path in Resolve(loc, env, dirs, exists))
            {
                var tree = DiskScanner.Scan(path, fs, null, ct, threads: 1).Root;
                long bytes, files;
                if (loc.FileMasks is { } masks)
                {
                    var hit = tree.Children.Where(c => !c.IsDir && masks.Any(m => Match(c.Name, m)) && (nowUtc - c.LastWriteUtc).TotalDays >= loc.MinAgeDays).ToList();
                    bytes = hit.Sum(c => c.Size);
                    files = hit.Count;
                }
                else { bytes = tree.Size; files = tree.Files; }
                if (bytes > 0) hits.Add(new JunkHit(loc, path, bytes, files));
            }
        }
        return hits.OrderByDescending(h => h.Bytes).ToList();
    }

    /// <summary>Подставить переменные окружения; переменной нет - шаблон не годится (null).</summary>
    public static string? Expand(string template, Func<string, string?> env)
    {
        var s = template;
        while (true)
        {
            var a = s.IndexOf('%');
            if (a < 0) return s;
            var b = s.IndexOf('%', a + 1);
            if (b < 0) return null;
            var v = env(s[(a + 1)..b]);
            if (string.IsNullOrWhiteSpace(v)) return null;
            s = s[..a] + v.TrimEnd('\\', '/') + s[(b + 1)..];
        }
    }

    /// <summary>
    /// Папки места: шаблон раскрыт, «*» заменена на существующие папки (профили). <paramref name="dirs"/> - список
    /// подпапок (в законах поддельный).
    /// </summary>
    public static IReadOnlyList<string> Resolve(JunkLocation loc, Func<string, string?> env, Func<string, IEnumerable<string>> dirs, Func<string, bool> exists)
    {
        var list = new List<string>();
        foreach (var t in loc.Templates)
        {
            var p = Expand(t, env);
            if (p is null) continue;
            var parts = p.Split('\\');
            var star = Array.IndexOf(parts, "*");
            if (star < 0) { if (exists(p)) list.Add(p); continue; }
            var head = string.Join('\\', parts[..star]);
            var tail = string.Join('\\', parts[(star + 1)..]);
            if (!exists(head)) continue;
            IEnumerable<string> subs;
            try { subs = dirs(head).ToList(); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            foreach (var sub in subs)
            {
                var full = tail.Length == 0 ? sub : sub + "\\" + tail;
                if (exists(full)) list.Add(full);
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Лежит ли путь внутри одной из папок белого списка (закон «можно удалить - только из списка»).</summary>
    public static bool IsInside(string path, IEnumerable<string> roots)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
        var n = Norm(path);
        if (n.Contains("\\..\\", StringComparison.Ordinal)) return false;
        return roots.Any(r => n.StartsWith(Norm(r), StringComparison.OrdinalIgnoreCase) && n.Length > Norm(r).Length);
    }

    /// <summary>Совпадает ли имя файла с маской «*.exe», «*setup*.zip» (без регистра).</summary>
    public static bool Match(string name, string mask)
    {
        var parts = mask.ToLowerInvariant().Split('*');
        var s = name.ToLowerInvariant();
        if (!s.StartsWith(parts[0], StringComparison.Ordinal)) return false;
        var pos = parts[0].Length;
        for (var i = 1; i < parts.Length; i++)
        {
            if (i == parts.Length - 1) return s.Length - pos >= parts[i].Length && s.EndsWith(parts[i], StringComparison.Ordinal);
            var at = s.IndexOf(parts[i], pos, StringComparison.Ordinal);
            if (at < 0) return false;
            pos = at + parts[i].Length;
        }
        return pos == s.Length;
    }

    /// <summary>
    /// Что удалить по выбору: для мест с масками - подходящие файлы старше срока, иначе - содержимое папки (сама папка
    /// остаётся: программа её ждёт). Каждый путь - внутри своей папки белого списка.
    /// </summary>
    public static IReadOnlyList<string> Targets(JunkHit hit, IFileWalker fs, DateTime nowUtc)
    {
        var res = new List<string>();
        IEnumerable<FsEntry> entries;
        try { entries = fs.List(hit.Path).ToList(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return res; }
        foreach (var e in entries)
        {
            if (hit.Location.FileMasks is { } masks)
            {
                if (e.IsDir || !masks.Any(m => Match(e.Name, m))) continue;
                if ((nowUtc - e.LastWriteUtc).TotalDays < hit.Location.MinAgeDays) continue;
            }
            res.Add(fs.Combine(hit.Path, e.Name));
        }
        return res.Where(p => IsInside(p, new[] { hit.Path })).ToList();
    }
}
