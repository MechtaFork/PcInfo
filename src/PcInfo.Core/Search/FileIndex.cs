using System.Text;

namespace PcInfo.Core.Search;

/// <summary>Запись для индекса: имя, папка ли, размер, времена (UTC), атрибуты Windows.</summary>
public readonly record struct IndexEntry(string Name, bool IsDir, long Size, DateTime ModifiedUtc, DateTime CreatedUtc, DateTime AccessedUtc, FileAttributes Attributes);

/// <summary>Сортировка результатов поиска.</summary>
public enum SearchSort { Name, Path, Size, Modified }

/// <summary>
/// Индекс имён файлов (этап 14, «как Everything»): плоские массивы (имя, родитель, размер, времена, атрибуты), имена в
/// нижнем регистре для поиска, порядки сортировки по имени, пути, размеру и дате заранее - результат идёт уже
/// отсортированным, без сортировки миллиона строк на каждую букву. Живые изменения: добавить, удалить (метка),
/// переименовать; сохранение на диск и загрузка без пересканирования.
/// </summary>
public sealed class FileIndex
{
    private readonly List<string> _names = new();
    private readonly List<string> _lower = new();
    private readonly List<int> _parent = new();
    private readonly List<long> _size = new();
    private readonly List<long> _mod = new(), _cre = new(), _acc = new();
    private readonly List<int> _attr = new();
    private readonly List<bool> _deleted = new();
    private readonly List<int> _kids = new();
    private readonly Dictionary<(int, string), int> _byName = new(new KeyComparer());
    private int[]? _byNameOrder, _byPathOrder, _bySizeOrder, _byModOrder;
    private readonly object _gate = new();

    private sealed class KeyComparer : IEqualityComparer<(int, string)>
    {
        public bool Equals((int, string) a, (int, string) b) => a.Item1 == b.Item1 && string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((int, string) k) => HashCode.Combine(k.Item1, StringComparer.OrdinalIgnoreCase.GetHashCode(k.Item2));
    }

    /// <summary>Корни индекса («C:\», своя папка): у корня родитель -1 и имя - весь путь.</summary>
    public List<string> Roots { get; } = new();
    public DateTime BuiltUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public int Capacity => _names.Count;
    public int Count { get; private set; }
    public int Folders { get; private set; }

    public object Gate => _gate;

    public string Name(int i) => _names[i];
    public string Lower(int i) => _lower[i];
    public int Parent(int i) => _parent[i];
    public long Size(int i) => _size[i];
    public DateTime Modified(int i) => new(_mod[i], DateTimeKind.Utc);
    public DateTime Created(int i) => new(_cre[i], DateTimeKind.Utc);
    public DateTime Accessed(int i) => new(_acc[i], DateTimeKind.Utc);
    public FileAttributes Attributes(int i) => (FileAttributes)_attr[i];
    public bool IsDir(int i) => (_attr[i] & (int)FileAttributes.Directory) != 0;
    public bool IsDeleted(int i) => _deleted[i];
    public int Children(int i) => _kids[i];

    /// <summary>Полный путь записи по цепочке родителей.</summary>
    public string Path(int i)
    {
        var parts = new List<string>();
        for (var p = i; p >= 0 && parts.Count < 512; p = _parent[p]) parts.Add(_names[p]);
        parts.Reverse();
        var sb = new StringBuilder(parts[0]);
        for (var k = 1; k < parts.Count; k++)
        {
            if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
            sb.Append(parts[k]);
        }
        return sb.ToString();
    }

    /// <summary>Глубина от корня (корень - 0).</summary>
    public int Depth(int i)
    {
        var d = 0;
        for (var p = _parent[i]; p >= 0 && d < 512; p = _parent[p]) d++;
        return d;
    }

    /// <summary>Добавить запись под родителем (-1 - корень). Вернуть номер. Повтор имени в той же папке - обновить существующую.</summary>
    public int Add(int parent, IndexEntry e)
    {
        lock (_gate)
        {
            if (_byName.TryGetValue((parent, e.Name), out var old) && !_deleted[old])
            {
                _size[old] = e.Size;
                _mod[old] = e.ModifiedUtc.Ticks;
                _attr[old] = (int)e.Attributes | (e.IsDir ? (int)FileAttributes.Directory : 0);
                return old;
            }
            var i = _names.Count;
            _names.Add(e.Name);
            _lower.Add(e.Name.ToLowerInvariant());
            _parent.Add(parent);
            _size.Add(e.Size);
            _mod.Add(e.ModifiedUtc.Ticks);
            _cre.Add(e.CreatedUtc.Ticks);
            _acc.Add(e.AccessedUtc.Ticks);
            _attr.Add((int)e.Attributes | (e.IsDir ? (int)FileAttributes.Directory : 0));
            _deleted.Add(false);
            _kids.Add(0);
            if (parent >= 0) _kids[parent]++;
            _byName[(parent, e.Name)] = i;
            Count++;
            if (e.IsDir) Folders++;
            if (_byNameOrder is not null) InsertOrdered(i);
            if (parent < 0) Roots.Add(e.Name);
            return i;
        }
    }

    /// <summary>Номер записи по родителю и имени (без регистра); нет - -1.</summary>
    public int Find(int parent, string name) =>
        _byName.TryGetValue((parent, name), out var i) && !_deleted[i] ? i : -1;

    /// <summary>Номер по полному пути от корня индекса; нет - -1.</summary>
    public int FindPath(string path)
    {
        foreach (var r in Roots)
        {
            if (!path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) continue;
            var cur = Find(-1, r);
            if (cur < 0) continue;
            var rest = path[r.Length..].Trim('\\');
            if (rest.Length == 0) return cur;
            foreach (var part in rest.Split('\\'))
            {
                cur = Find(cur, part);
                if (cur < 0) break;
            }
            if (cur >= 0) return cur;
        }
        return -1;
    }

    /// <summary>Удалить запись и всё внутри (метка, место не освобождается до пересборки).</summary>
    public int Remove(int i)
    {
        lock (_gate)
        {
            if (i < 0 || _deleted[i]) return 0;
            var n = 0;
            var stack = new Stack<int>();
            stack.Push(i);
            var all = new HashSet<int> { i };
            // дети - по родителю (обход всех записей: удаление папки - редкость)
            if (IsDir(i))
                for (var k = 0; k < _names.Count; k++)
                    if (!_deleted[k] && Under(k, i)) all.Add(k);
            foreach (var k in all)
            {
                _deleted[k] = true;
                _byName.Remove((_parent[k], _names[k]));
                Count--;
                if (IsDir(k)) Folders--;
                n++;
            }
            if (_parent[i] >= 0) _kids[_parent[i]]--;
            return n;
        }
    }

    private bool Under(int k, int ancestor)
    {
        for (var p = _parent[k]; p >= 0; p = _parent[p]) if (p == ancestor) return true;
        return false;
    }

    /// <summary>Переименовать на месте (дети остаются под ней - их пути меняются сами).</summary>
    public void Rename(int i, string newName)
    {
        lock (_gate)
        {
            _byName.Remove((_parent[i], _names[i]));
            _names[i] = newName;
            _lower[i] = newName.ToLowerInvariant();
            _byName[(_parent[i], newName)] = i;
            // у папки меняются пути всех вложенных - порядок по пути пересчитать целиком (лениво), у файла - переставить одну запись
            if (IsDir(i)) _byNameOrder = _bySizeOrder = _byModOrder = _byPathOrder = null;
            else if (_byNameOrder is not null) { RemoveOrdered(i); InsertOrdered(i); }
        }
    }

    // ---- порядки сортировки ----

    private int Compare(SearchSort s, int a, int b)
    {
        var c = s switch
        {
            SearchSort.Name => string.CompareOrdinal(_lower[a], _lower[b]),
            SearchSort.Size => _size[a].CompareTo(_size[b]),
            SearchSort.Modified => _mod[a].CompareTo(_mod[b]),
            _ => string.Compare(Path(a), Path(b), StringComparison.OrdinalIgnoreCase),
        };
        return c != 0 ? c : a.CompareTo(b); // равные - по номеру: устойчиво
    }

    /// <summary>Посчитать порядки сортировки (после сборки индекса; дальше живые изменения вставляются в них).</summary>
    public void BuildOrders()
    {
        lock (_gate)
        {
            var n = _names.Count;
            int[] Ord(SearchSort s)
            {
                var a = Enumerable.Range(0, n).ToArray();
                if (s == SearchSort.Path)
                {
                    var paths = new string[n];
                    for (var i = 0; i < n; i++) paths[i] = Path(i);
                    Array.Sort(a, (x, y) => { var c = string.Compare(paths[x], paths[y], StringComparison.OrdinalIgnoreCase); return c != 0 ? c : x.CompareTo(y); });
                }
                else Array.Sort(a, (x, y) => Compare(s, x, y));
                return a;
            }
            _byNameOrder = Ord(SearchSort.Name);
            _bySizeOrder = Ord(SearchSort.Size);
            _byModOrder = Ord(SearchSort.Modified);
            _byPathOrder = Ord(SearchSort.Path);
        }
    }

    public int[] Order(SearchSort s)
    {
        if (_byNameOrder is null) BuildOrders();
        return s switch { SearchSort.Name => _byNameOrder!, SearchSort.Size => _bySizeOrder!, SearchSort.Modified => _byModOrder!, _ => _byPathOrder! };
    }

    private void InsertOrdered(int i)
    {
        foreach (var s in new[] { SearchSort.Name, SearchSort.Size, SearchSort.Modified, SearchSort.Path })
        {
            ref var arr = ref OrderRef(s);
            var lo = 0;
            var hi = arr!.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (Compare(s, arr[mid], i) < 0) lo = mid + 1; else hi = mid;
            }
            var next = new int[arr.Length + 1];
            Array.Copy(arr, 0, next, 0, lo);
            next[lo] = i;
            Array.Copy(arr, lo, next, lo + 1, arr.Length - lo);
            arr = next;
        }
    }

    private void RemoveOrdered(int i)
    {
        foreach (var s in new[] { SearchSort.Name, SearchSort.Size, SearchSort.Modified, SearchSort.Path })
        {
            ref var arr = ref OrderRef(s);
            arr = arr!.Where(x => x != i).ToArray();
        }
    }

    private ref int[]? OrderRef(SearchSort s)
    {
        switch (s)
        {
            case SearchSort.Name: return ref _byNameOrder;
            case SearchSort.Size: return ref _bySizeOrder;
            case SearchSort.Modified: return ref _byModOrder;
            default: return ref _byPathOrder;
        }
    }

    // ---- сохранение ----

    private const int Magic = 0x58444950; // «PIDX»
    private const int Version = 1;

    /// <summary>Сохранить индекс (без удалённых): запуск без полного пересканирования.</summary>
    public void Save(Stream s)
    {
        lock (_gate)
        {
            var live = Enumerable.Range(0, _names.Count).Where(i => !_deleted[i]).ToList();
            var map = new Dictionary<int, int>();
            for (var k = 0; k < live.Count; k++) map[live[k]] = k;
            using var w = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
            w.Write(Magic);
            w.Write(Version);
            w.Write(BuiltUtc.Ticks);
            w.Write(UpdatedUtc.Ticks);
            w.Write(live.Count);
            foreach (var i in live)
            {
                w.Write(_names[i]);
                w.Write(_parent[i] >= 0 && map.TryGetValue(_parent[i], out var p) ? p : -1);
                w.Write(_size[i]);
                w.Write(_mod[i]);
                w.Write(_cre[i]);
                w.Write(_acc[i]);
                w.Write(_attr[i]);
            }
        }
    }

    /// <summary>Загрузить сохранённый индекс; чужой или битый файл - null (тогда сканировать заново).</summary>
    public static FileIndex? Load(Stream s)
    {
        try
        {
            using var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Magic || r.ReadInt32() != Version) return null;
            var idx = new FileIndex { BuiltUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc), UpdatedUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc) };
            var n = r.ReadInt32();
            if (n < 0 || n > 100_000_000) return null;
            for (var k = 0; k < n; k++)
            {
                var name = r.ReadString();
                var parent = r.ReadInt32();
                if (parent >= k) return null; // родитель всегда раньше ребёнка
                var size = r.ReadInt64();
                long mod = r.ReadInt64(), cre = r.ReadInt64(), acc = r.ReadInt64();
                var attr = r.ReadInt32();
                if (mod < 0 || mod > DateTime.MaxValue.Ticks || cre < 0 || cre > DateTime.MaxValue.Ticks || acc < 0 || acc > DateTime.MaxValue.Ticks) return null;
                idx.Add(parent, new IndexEntry(name, (attr & (int)FileAttributes.Directory) != 0, size, new DateTime(mod, DateTimeKind.Utc),
                    new DateTime(cre, DateTimeKind.Utc), new DateTime(acc, DateTimeKind.Utc), (FileAttributes)attr));
            }
            return idx;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or FormatException or ArgumentException) { return null; }
    }
}
