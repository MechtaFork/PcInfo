using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcInfo.Core.Sources;

/// <summary>
/// Снимок ответов источников в JSON: им тесты и кадры README подменяют настоящий ПК.
/// Снимается программой tools/PcInfo.FixtureDump с этого же ПК, личное вычищается
/// <see cref="Scrub"/> ещё до записи (закон FixturePrivacyLaws).
/// </summary>
public sealed class Fixture
{
    public Dictionary<string, WmiResult> Wmi { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DxgiAdapter> Dxgi { get; } = new();
    public Dictionary<string, object?> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string[]> SubKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DisplayMode> Displays { get; } = new();
    public bool Admin { get; set; }

    public static string Key(string ns, string cls) => ns.ToLowerInvariant() + "|" + cls.ToLowerInvariant();
    public static string RegKey(string path, string name) => path.ToLowerInvariant() + "|" + name.ToLowerInvariant();

    // ---------- Личное ----------

    /// <summary>Свойства, которые не попадают в снимок ни при каких условиях.</summary>
    private static readonly Regex PrivateProperty = new(
        @"serial|uuid|uniqueid|objectid|processorid|macaddress|permanentaddress|^name$|csname|systemname|dnshostname|username|owner|domain|workgroup|organization|registered|identifyingnumber|^__|^description$|^caption$|^installdate$|^lastbootuptime$|^localdatetime$|^currenttimezone$|^volumeserial|^tag$|^sku$|^oemstringarray$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>У этих классов имя («Name», «Caption») - это модель железа, а не имя ПК.</summary>
    private static readonly HashSet<string> NameIsHardware = new(StringComparer.OrdinalIgnoreCase)
    {
        "Win32_Processor", "Win32_VideoController", "Win32_BaseBoard", "Win32_BIOS", "Win32_DiskDrive",
        "Win32_OperatingSystem", "Win32_PnPEntity", "Win32_USBController", "Win32_USBHub",
    };

    /// <summary>
    /// Вычистить личное из строки ответа: серийники, UUID, MAC, имя ПК и пользователя,
    /// а в значениях - встречи имени ПК и пользователя (они попадают в пути и описания).
    /// </summary>
    public static WmiRow Scrub(string cls, WmiRow row, IEnumerable<string> secrets)
    {
        var secretList = secrets.Where(s => !string.IsNullOrWhiteSpace(s) && s.Length >= 3).ToList();
        var kept = new List<KeyValuePair<string, object?>>();
        foreach (var (k, v) in row.Values)
        {
            var keepName = NameIsHardware.Contains(cls) && (k.Equals("Name", StringComparison.OrdinalIgnoreCase) || k.Equals("Caption", StringComparison.OrdinalIgnoreCase));
            if (cls.Equals("Win32_OperatingSystem", StringComparison.OrdinalIgnoreCase) && k.Equals("InstallDate", StringComparison.OrdinalIgnoreCase)) keepName = true;
            if (!keepName && PrivateProperty.IsMatch(k)) continue;
            kept.Add(new KeyValuePair<string, object?>(k, ScrubValue(v, secretList)));
        }
        return new WmiRow(kept);
    }

    private static object? ScrubValue(object? v, List<string> secrets)
    {
        if (v is string s)
        {
            foreach (var secret in secrets) s = Regex.Replace(s, Regex.Escape(secret), "XXXX", RegexOptions.IgnoreCase);
            return s;
        }
        if (v is string[] arr) return arr.Select(x => (string?)ScrubValue(x, secrets)).ToArray();
        return v;
    }

    /// <summary>
    /// EDID без серийника: байты 12-15 (номер) и дескрипторы 0xFF (строка серийника)
    /// обнуляются, контрольная сумма пересчитывается - иначе снимок «битый».
    /// </summary>
    public static byte[] ScrubEdid(byte[] edid)
    {
        var e = (byte[])edid.Clone();
        if (e.Length < 128) return e;
        for (var i = 12; i < 16; i++) e[i] = 0;
        for (var d = 0; d < 4; d++)
        {
            var o = 54 + d * 18;
            if (e[o] == 0 && e[o + 1] == 0 && e[o + 3] == 0xFF)
            {
                e[o + 3] = 0x10; // «пустой» дескриптор
                for (var i = o + 4; i < o + 18; i++) e[i] = 0;
            }
        }
        var sum = 0;
        for (var i = 0; i < 127; i++) sum += e[i];
        e[127] = (byte)((256 - (sum & 0xFF)) & 0xFF);
        return e;
    }

    // ---------- JSON ----------

    public string ToJson()
    {
        var root = new JsonObject
        {
            ["admin"] = Admin,
            ["wmi"] = new JsonObject(Wmi.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, new JsonObject
            {
                ["status"] = kv.Value.Status.ToString(),
                ["rows"] = new JsonArray(kv.Value.Rows.Select(r => (JsonNode?)new JsonObject(
                    r.Values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, ToNode(p.Value))))).ToArray()),
            }))),
            ["dxgi"] = new JsonArray(Dxgi.Select(a => (JsonNode?)JsonSerializer.SerializeToNode(a)).ToArray()),
            ["registry"] = new JsonObject(Registry.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, ToNode(kv.Value)))),
            ["subkeys"] = new JsonObject(SubKeys.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, new JsonArray(kv.Value.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())))),
            ["displays"] = new JsonArray(Displays.Select(d => (JsonNode?)JsonSerializer.SerializeToNode(d)).ToArray()),
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static JsonNode? ToNode(object? v) => v switch
    {
        null => null,
        byte[] b => new JsonObject { ["$bytes"] = Convert.ToBase64String(b) },
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        Array a => new JsonArray(a.Cast<object?>().Select(ToNode).ToArray()),
        DateTime d => JsonValue.Create(d.ToString("yyyyMMddHHmmss.000000+000", System.Globalization.CultureInfo.InvariantCulture)),
        sbyte or byte or short or ushort or int or uint or long or ulong =>
            JsonValue.Create(Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture)),
        float or double => JsonValue.Create(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)),
        _ => JsonValue.Create(v.ToString()),
    };

    public static Fixture FromJson(string json)
    {
        var f = new Fixture();
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("снимок - не объект JSON");
        f.Admin = root["admin"]?.GetValue<bool>() ?? false;
        if (root["wmi"] is JsonObject wmi)
        {
            foreach (var (key, node) in wmi)
            {
                if (node is not JsonObject q) continue;
                var status = Enum.TryParse<SourceStatus>(q["status"]?.GetValue<string>(), out var st) ? st : SourceStatus.Error;
                var rows = (q["rows"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                    .Select(r => new WmiRow(r.Select(p => new KeyValuePair<string, object?>(p.Key, FromNode(p.Value))))).ToList();
                f.Wmi[key] = new WmiResult(status, rows);
            }
        }
        if (root["dxgi"] is JsonArray dx)
            f.Dxgi.AddRange(dx.Select(n => n.Deserialize<DxgiAdapter>()).Where(a => a is not null)!);
        if (root["registry"] is JsonObject reg)
            foreach (var (key, node) in reg) f.Registry[key] = FromNode(node);
        if (root["subkeys"] is JsonObject sk)
            foreach (var (key, node) in sk)
                f.SubKeys[key] = (node as JsonArray ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? "").ToArray();
        if (root["displays"] is JsonArray ds)
            f.Displays.AddRange(ds.Select(n => n.Deserialize<DisplayMode>()).Where(a => a is not null)!);
        return f;
    }

    private static object? FromNode(JsonNode? n)
    {
        switch (n)
        {
            case null: return null;
            case JsonObject o when o["$bytes"] is JsonValue b: return Convert.FromBase64String(b.GetValue<string>());
            case JsonArray a:
                var items = a.Select(FromNode).ToArray();
                if (items.Length > 0 && items.All(x => x is long l && l is >= 0 and <= ushort.MaxValue))
                    return items.Select(x => (ushort)(long)x!).ToArray();
                if (items.All(x => x is string)) return items.Cast<string>().ToArray();
                return items;
            case JsonValue v:
                if (v.TryGetValue<bool>(out var bo)) return bo;
                if (v.TryGetValue<string>(out var s)) return s;
                if (v.TryGetValue<long>(out var l)) return l;
                if (v.TryGetValue<double>(out var d)) return d;
                return v.ToString();
            default: return null;
        }
    }
}

/// <summary>Поддельные источники из снимка: блок «Железо» без настоящего ПК.</summary>
public sealed class FixtureSources : IWmiSource, IGpuAdapterSource, IRegistrySource, IDisplayModeSource, IPrivilegeSource
{
    private readonly Fixture _f;

    public FixtureSources(Fixture f) => _f = f;

    public static HardwareSources Load(string json)
    {
        var s = new FixtureSources(Fixture.FromJson(json));
        return new HardwareSources(s, s, s, s, s);
    }

    public HardwareSources All() => new(this, this, this, this, this);

    public WmiResult Query(string ns, string className) =>
        _f.Wmi.TryGetValue(Fixture.Key(ns, className), out var r) ? r : WmiResult.Fail(SourceStatus.NotAvailable);

    public IReadOnlyList<DxgiAdapter> Adapters() => _f.Dxgi;

    public object? GetValue(string path, string name) =>
        _f.Registry.TryGetValue(Fixture.RegKey(path, name), out var v) ? v : null;

    public IReadOnlyList<string> SubKeys(string path) =>
        _f.SubKeys.TryGetValue(path.ToLowerInvariant(), out var v) ? v : Array.Empty<string>();

    public IReadOnlyList<DisplayMode> Current() => _f.Displays;

    public bool IsAdministrator => _f.Admin;
}
