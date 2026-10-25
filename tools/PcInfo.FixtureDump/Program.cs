// Снимок ответов настоящих источников этого ПК для тестов и кадров README.
//
//   dotnet run --project tools/PcInfo.FixtureDump -- tests/PcInfo.Tests/Fixtures/pc-home.json
//
// Записываются ровно те запросы, которые делает HardwareCollector (источники обёрнуты
// записывающими). Личное вычищается до записи: Fixture.Scrub (серийники, UUID, MAC, имя
// ПК и пользователя) и Fixture.ScrubEdid (серийник монитора). Сторожит закон
// FixturePrivacyLaws: в снимках нет имени этого ПК и пользователя.
using PcInfo.Core.Hardware;
using PcInfo.Core.Sources;
using PcInfo.Platform;

var output = args.Length > 0 ? args[0] : "pc.json";
var real = RealSources.Hardware();
var fixture = new Fixture();
var secrets = new[] { Environment.MachineName, Environment.UserName, Environment.UserDomainName };

var recording = new HardwareSources(
    new RecordingWmi(real.Wmi, fixture, secrets),
    new RecordingDxgi(real.Dxgi, fixture),
    new RecordingRegistry(real.Registry, fixture),
    new RecordingDisplays(real.Displays, fixture),
    real.Privilege);
fixture.Admin = real.Privilege.IsAdministrator;
var snapshot = HardwareCollector.Collect(recording);
File.WriteAllText(output, fixture.ToJson());
Console.WriteLine($"{output}: {fixture.Wmi.Count} запросов WMI, {snapshot.Disks.Length} дисков, {snapshot.Monitors.Length} мониторов, заметок {snapshot.Notes.Count}");
if (args.Contains("--text")) Console.WriteLine(InfoSections.ToText(InfoSections.Build(snapshot, PcInfo.Core.Lang.Ru)));

sealed class RecordingWmi(IWmiSource inner, Fixture f, string[] secrets) : IWmiSource
{
    public WmiResult Query(string ns, string className)
    {
        var r = inner.Query(ns, className);
        f.Wmi[Fixture.Key(ns, className)] = r with { Rows = r.Rows.Select(row => Fixture.Scrub(className, row, secrets)).ToList(), Message = null };
        return r;
    }
}

sealed class RecordingDxgi(IGpuAdapterSource inner, Fixture f) : IGpuAdapterSource
{
    public IReadOnlyList<DxgiAdapter> Adapters()
    {
        var list = inner.Adapters();
        f.Dxgi.Clear();
        f.Dxgi.AddRange(list);
        return list;
    }
}

sealed class RecordingRegistry(IRegistrySource inner, Fixture f) : IRegistrySource
{
    public object? GetValue(string path, string name)
    {
        var v = inner.GetValue(path, name);
        if (v is byte[] b && name.Equals("EDID", StringComparison.OrdinalIgnoreCase)) v = Fixture.ScrubEdid(b);
        // RegisteredOwner и подобное сюда не попадают: коллектор их не спрашивает.
        f.Registry[Fixture.RegKey(path, name)] = v;
        return v;
    }

    public IReadOnlyList<string> SubKeys(string path)
    {
        var keys = inner.SubKeys(path);
        f.SubKeys[path.ToLowerInvariant()] = keys.ToArray();
        return keys;
    }
}

sealed class RecordingDisplays(IDisplayModeSource inner, Fixture f) : IDisplayModeSource
{
    public IReadOnlyList<DisplayMode> Current()
    {
        var list = inner.Current();
        f.Displays.Clear();
        f.Displays.AddRange(list);
        return list;
    }
}
