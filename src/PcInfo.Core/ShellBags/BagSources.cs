namespace PcInfo.Core.ShellBags;

/// <summary>Корень BagMRU: откуда (NTUSER, UsrClass, файл), путь ключа, снимок дерева; Live - живой реестр (только его можно чистить).</summary>
public sealed record BagRoot(string Source, string KeyPath, IRegNode Node, bool Live);

/// <summary>История папок живого реестра (Platform; в законах - свои деревья).</summary>
public interface IShellBagSource
{
    IReadOnlyList<BagRoot> Live();
}

/// <summary>Очистка (Platform; в законах - запись вызовов): копия ключа в .reg, потом удаление значения и подключа.</summary>
public interface IBagCleaner
{
    string Backup(string keyPath, string file);
    void Remove(string parentKey, string valueName);
}

/// <summary>Офлайн-кусты: NTUSER.DAT или UsrClass.dat (или их копии) - разбор файла без загрузки в реестр.</summary>
public static class OfflineHives
{
    public const string NtUserBagMru = @"Software\Microsoft\Windows\Shell\BagMRU";
    public const string UsrClassBagMru = @"Local Settings\Software\Microsoft\Windows\Shell\BagMRU";

    /// <summary>Корни BagMRU из куста (какой бы файл ни выбрали - ищутся обе ветки); проблемы разбора - в problems.</summary>
    public static List<BagRoot> Roots(byte[] hive, string fileName, List<string> problems)
    {
        var h = new RegfHive(hive);
        problems.AddRange(h.Problems.Take(20));
        var res = new List<BagRoot>();
        foreach (var path in new[] { NtUserBagMru, UsrClassBagMru })
            if (h.Find(path) is { } n) res.Add(new BagRoot(fileName, fileName + "\\" + path, n, false));
        return res;
    }

    /// <summary>Сначала свежее: время последнего открытия, потом время ключа (для временной шкалы и сортировки).</summary>
    public static DateTime? When(BagEntry e) => e.LastOpenUtc ?? e.KeyLastWriteUtc;

    /// <summary>Открытия по дням (местное время) за последние days дней до today включительно: (день, число).</summary>
    public static List<(DateTime Day, int Count)> Timeline(IEnumerable<BagEntry> rows, DateTime todayLocal, int days, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        var first = todayLocal.Date.AddDays(-(days - 1));
        var counts = new Dictionary<DateTime, int>();
        foreach (var r in rows)
            if (When(r) is { } u)
            {
                var d = TimeZoneInfo.ConvertTimeFromUtc(u, tz).Date;
                if (d >= first && d <= todayLocal.Date) counts[d] = counts.GetValueOrDefault(d) + 1;
            }
        return Enumerable.Range(0, days).Select(i => first.AddDays(i)).Select(d => (d, counts.GetValueOrDefault(d))).ToList();
    }
}
