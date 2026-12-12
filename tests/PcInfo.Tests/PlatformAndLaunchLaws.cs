using System.Diagnostics;
using System.Text.RegularExpressions;
using PcInfo.Core;
using PcInfo.Core.Bench;
using PcInfo.Core.Hardware;
using PcInfo.Core.Ports;
using PcInfo.Core.Report;
using PcInfo.Core.Sources;
using PcInfo.Platform;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Настоящие источники этого ПК: не падают и дают правдоподобное (только чтение).</summary>
public class PlatformLaws
{
    [Fact]
    public void Железо_этого_ПК_собирается_без_исключений()
    {
        var s = HardwareCollector.Collect(RealSources.Hardware());
        Assert.NotEmpty(s.Cpus);
        Assert.NotNull(s.Memory.TotalBytes);
        Assert.StartsWith("Windows", s.Windows.Name);
        Assert.Empty(Privacy.Find(ReportBuilder.Markdown(s, Lang.Ru, "t", DateTime.Today, Privacy.LocalSecrets()), Privacy.LocalSecrets()));
    }

    [Fact]
    public void WMI_отказ_и_нет_класса_приходят_состоянием()
    {
        var wmi = new WmiSource();
        Assert.Equal(SourceStatus.Ok, wmi.Query(WmiNs.Cimv2, "Win32_Processor").Status);
        Assert.Equal(SourceStatus.NotAvailable, wmi.Query(WmiNs.Cimv2, "Win32_НетТакогоКласса").Status is SourceStatus.NotAvailable or SourceStatus.Error
            ? SourceStatus.NotAvailable : SourceStatus.Ok);
        Assert.NotEqual(SourceStatus.Ok, wmi.Query(@"root\НетТакого", "X").Status);
        Assert.Equal(SourceStatus.AccessDenied, WmiSource.ClassifyHr(unchecked((int)0x80041003)));
        Assert.Equal(SourceStatus.NotAvailable, WmiSource.ClassifyHr(unchecked((int)0x80041010)));
        Assert.Equal(SourceStatus.Error, WmiSource.ClassifyHr(1));
        Assert.Equal(SourceStatus.AccessDenied, WmiSource.Classify(System.Management.ManagementStatus.AccessDenied));
        Assert.Equal(SourceStatus.NotAvailable, WmiSource.Classify(System.Management.ManagementStatus.InvalidClass));
        Assert.Equal(SourceStatus.Error, WmiSource.Classify(System.Management.ManagementStatus.Failed));
    }

    [Fact]
    public void DXGI_реестр_экраны_права()
    {
        var dx = new DxgiSource().Adapters();
        Assert.All(dx, a => Assert.True(a.DedicatedVideoMemory >= 0));
        var reg = new RegistrySource();
        Assert.NotNull(reg.GetValue(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild"));
        Assert.Null(reg.GetValue(@"SOFTWARE\НетТакогоКлюча", "x"));
        Assert.Empty(reg.SubKeys(@"SOFTWARE\НетТакогоКлюча"));
        Assert.NotEmpty(reg.SubKeys(@"SOFTWARE\Microsoft"));
        var modes = new DisplayModeSource().Current();
        Assert.All(modes, m => Assert.True(m.Width > 0 && m.Height > 0));
        _ = new PrivilegeSource().IsAdministrator;
    }

    [Fact]
    public void Таблицы_портов_и_процессы_этого_ПК()
    {
        var ports = new IpHelperPortSource();
        var procs = new ProcessInfoSource();
        var rows = PortList.Listening(ports, procs, Lang.Ru);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.InRange(r.Entry.LocalPort, 0, 65535));
        Assert.NotNull(procs.Get(Environment.ProcessId)?.Path);
        Assert.Null(procs.Get(int.MaxValue - 7));
        _ = PortList.Connections(ports, procs, Lang.En);
    }

    [Fact]
    public void Дерево_USB_этого_ПК_строится()
    {
        var nodes = new UsbSource().Devices();
        Assert.NotEmpty(nodes); // устройства есть всегда (хотя бы корневые); USB у виртуальной машины CI может не быть
        Assert.All(nodes, n => Assert.False(string.IsNullOrEmpty(n.InstanceId)));
        var tree = DeviceTree.Usb(nodes);
        Assert.Equal(tree.Count, tree.Select(t => t.Node.InstanceId).Distinct().Count());
        // Имена портов (Алексей 25.10): у подключённых USB-устройств Windows знает «Port_#N.Hub_#M».
        var usb = tree.Where(t => t.Level > 0 && !DeviceTree.IsRootHub(t.Node)).ToList();
        if (usb.Count > 0) Assert.Contains(usb, t => UsbNames.ParseLocation(t.Node.Location) is not null);
        var free = new UsbSource().FreePorts();
        Assert.All(free, f => Assert.InRange(f.Port, 1, 255));
        var dump = Environment.GetEnvironmentVariable("PCINFO_USB_DUMP");
        if (!string.IsNullOrEmpty(dump))
            File.WriteAllLines(dump, tree.Select(t => PcInfo.App.ViewModels.PortsViewModel.Row(t, Lang.Ru, free)).Select(r => new string(' ', r.Level * 2) + r.Name + " | " + r.Details));
    }

    [Fact]
    public void Датчики_этого_ПК_открываются_и_закрываются()
    {
        using var lhm = new LhmSensorSource(false);
        Assert.True(lhm.Status.Started, lhm.Status.Error);
        var a = lhm.Read();
        Assert.All(a, r => Assert.True(r.Value is null || double.IsFinite(r.Value.Value)));
        Assert.All(a.Where(r => r.Kind == PcInfo.Core.Sensors.SensorKind.Temperature), r => Assert.True(r.Value is null or > 0));
        Assert.Equal(lhm.Status.DriverInstalled, LhmSensorSource.PawnIoInstalled());
        lhm.Dispose();
        Assert.Empty(lhm.Read());
    }

    [Fact]
    public void Настоящий_тест_диска_на_маленьком_файле_удаляет_его()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PcInfo-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            var fs = new BenchFileSystem();
            var res = DiskBenchmark.Run(fs, dir, new DiskOptions(8L << 20, RndSeconds: 0.1, RndMaxOps: 500), null, CancellationToken.None);
            Assert.True(res.SeqWrite > 1e6 && res.SeqRead > 1e6);
            Assert.Empty(Directory.GetFiles(dir));
            Assert.NotNull(fs.FreeSpace(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>
/// Настоящий запуск программы 20 раз (--smoke: окно за краем экрана x=-20000, без фокуса и
/// панели задач, настройки не трогаются): каждый раз код 0, хэндлы этого процесса не растут,
/// своих процессов после не остаётся.
/// </summary>
public class LaunchLaws
{
    private static string Exe()
    {
        var config = AppContext.BaseDirectory.Contains(@"\Release\") ? "Release" : "Debug";
        return Path.Combine(Fixtures.RepoRoot, "src", "PcInfo.App", "bin", config, "net8.0-windows", "PcInfo.exe");
    }

    [Fact]
    [Trait("Kind", "Launch")]
    public void Двадцать_запусков_подряд()
    {
        var exe = Exe();
        Assert.True(File.Exists(exe), exe);
        var n = int.TryParse(Environment.GetEnvironmentVariable("PCINFO_LAUNCHES"), out var v) ? v : 20;
        var handles = new List<int>();
        var times = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var sw = Stopwatch.StartNew();
            using var p = Process.Start(new ProcessStartInfo(exe, "--smoke") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(90_000))
            {
                p.Kill(); // только свой PID
                Assert.Fail($"запуск {i + 1} висит дольше 90 с");
            }
            Assert.True(p.ExitCode == 0, $"запуск {i + 1}: код {p.ExitCode}\n{output.Result}");
            Assert.Matches(new Regex(@"smoke: sections=7"), output.Result);
            times.Add(sw.Elapsed.TotalSeconds);
            // хэндлы самой программы в конце запуска (раньше мерились хэндлы процесса законов - их шевелят параллельные законы)
            handles.Add(int.Parse(Regex.Match(output.Result, @"handles=(\d+)").Groups[1].Value));
        }
        // каждый запуск - новый процесс: число хэндлов программы от запуска к запуску не растёт (кеш, файлы, история)
        var k = Math.Max(1, Math.Min(5, handles.Count / 3));
        Assert.True(handles.TakeLast(k).Min() - handles.Skip(1).Take(k).Max() < 40, "хэндлы: " + string.Join(",", handles));
        Assert.True(times.Skip(1).Max() < 60, "время: " + string.Join(",", times.Select(t => t.ToString("F1"))));
    }
}

/// <summary>Версия и документы совпадают с кодом.</summary>
public class ProjectFilesLaws
{
    [Fact]
    public void Версия_в_csproj_и_в_установщике_одна_и_есть_в_CHANGELOG()
    {
        var root = Fixtures.RepoRoot;
        var csproj = File.ReadAllText(Path.Combine(root, "src", "PcInfo.App", "PcInfo.App.csproj"));
        var version = Regex.Match(csproj, "<Version>([^<]+)</Version>").Groups[1].Value;
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        var iss = Path.Combine(root, "installer", "PcInfo.iss");
        if (File.Exists(iss)) Assert.Contains($"#define MyAppVersion \"{version}\"", File.ReadAllText(iss));
        Assert.Contains("## " + version, File.ReadAllText(Path.Combine(root, "CHANGELOG.md")));
    }

    [Fact]
    public void Число_законов_в_README_совпадает_с_кодом()
    {
        // Пробы подбора эталона (Kind=Calibrate) - не законы; у теорий считаются их случаи (InlineData и MemberData).
        static bool Calibrate(System.Reflection.MethodInfo m) => m.GetCustomAttributes(typeof(TraitAttribute), false).Length > 0
            && m.CustomAttributes.Any(a => a.AttributeType == typeof(TraitAttribute) && a.ConstructorArguments.Count == 2
                && (string?)a.ConstructorArguments[1].Value == "Calibrate");
        static int MemberCases(System.Reflection.MethodInfo m) => m.GetCustomAttributes(typeof(MemberDataAttribute), false).Cast<MemberDataAttribute>()
            .Sum(md => (m.DeclaringType!.GetMethod(md.MemberName)?.Invoke(null, null) as IEnumerable<object[]>)?.Count() ?? 0);
        var cases = typeof(ProjectFilesLaws).Assembly.GetTypes().SelectMany(t => t.GetMethods()).Where(m => !Calibrate(m))
            .Sum(m => m.GetCustomAttributes(typeof(TheoryAttribute), false).Length > 0
                ? m.GetCustomAttributes(typeof(InlineDataAttribute), false).Length + MemberCases(m)
                : m.GetCustomAttributes(typeof(FactAttribute), false).Length);
        var root = Fixtures.RepoRoot;
        Assert.Contains($"{cases} законов xUnit", File.ReadAllText(Path.Combine(root, "README.ru.md")));
        Assert.Contains($"{cases} xUnit laws", File.ReadAllText(Path.Combine(root, "README.md")));
    }
}
