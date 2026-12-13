using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Hardware;
using PcInfo.Core.Overview;
using PcInfo.Core.Settings;
using PcInfo.Core.Tasks;
using PcInfo.Platform;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 12 до конца: движки видеокарты, энергопотребление, группы приложений, пользователи, журнал, автозагрузка,
/// сходство; подробности «Обзора» (части памяти, счётчики); страница «Диспетчер задач» - действия только над выбранным,
/// предупреждения, отказ в доступе и UAC, вид во всех темах. Действия - на поддельных источниках; настоящий ПК - только чтение.
/// </summary>
[Collection("wpf")]
public class Stage12bLaws
{
    private static ProcSample S(int pid, string name, int session = 1, long cpu = 0, long mem = 0, int threads = 1) =>
        new(pid, 1, name, null, cpu, mem, mem, 0, 0, threads, 10, session, 8, new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc));

    private static ProcRow R(int pid, string name, double cpu, long mem = 0, ProcGroup g = ProcGroup.Background, int session = 1, double gpu = 0) =>
        new(S(pid, name, session, mem: mem), cpu, 0, g, gpu);

    // ---------- ядро ----------

    [Fact]
    public void Движки_видеокарты_разбор_и_сумма()
    {
        var rnd = new Random(1210);
        Assert.Null(TaskMath.ParseEngine("garbage", 5));
        Assert.Null(TaskMath.ParseEngine(null, 5));
        Assert.Null(TaskMath.ParseEngine("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", double.NaN));
        var e = TaskMath.ParseEngine("pid_4120_luid_0x00000000_0x0000D1E2_phys_0_eng_3_engtype_VideoDecode", 250)!;
        Assert.Equal((4120, "luid_0x00000000_0x0000d1e2_phys_0", 3, "VideoDecode", 100.0), (e.Pid, e.Adapter, e.Engine, e.EngineType, e.Percent));
        for (var k = 0; k < 300; k++)
        {
            var samples = Enumerable.Range(0, rnd.Next(1, 40)).Select(_ => new GpuEngineSample(rnd.Next(1, 8), "a" + rnd.Next(2), rnd.Next(4), new[] { "3D", "Copy", "VideoDecode" }[rnd.Next(3)], rnd.NextDouble() * 60)).ToList();
            var types = TaskMath.EngineTypes(samples);
            // эталон: сумма процессов по движку (не больше 100), у типа - самый занятый движок
            foreach (var ((a, t), v) in types)
            {
                var expect = samples.Where(s => s.Adapter == a && s.EngineType == t).GroupBy(s => s.Engine).Max(g => Math.Min(100, g.Sum(s => s.Percent)));
                Assert.Equal(expect, v, 9);
                Assert.InRange(v, 0, 100);
            }
            var per = TaskMath.PerProcess(samples);
            foreach (var (pid, (pct, label)) in per)
            {
                Assert.InRange(pct, 0, 100);
                Assert.True(samples.Where(s => s.Pid == pid).All(s => s.Percent <= pct + 1e-9), "процент процесса меньше его отсчёта");
                Assert.Contains(samples.Where(s => s.Pid == pid), s => label.EndsWith(" - " + s.EngineType));
            }
        }
    }

    [Fact]
    public void Энергопотребление_монотонно()
    {
        var rnd = new Random(1211);
        Assert.Equal(PowerLevel.VeryLow, TaskMath.Power(0, 0, 0));
        Assert.Equal(PowerLevel.VeryLow, TaskMath.Power(double.NaN, -5, double.PositiveInfinity));
        Assert.Equal(PowerLevel.VeryHigh, TaskMath.Power(60, 0, 0));
        for (var i = 0; i < 2000; i++)
        {
            double c = rnd.NextDouble() * 100, g = rnd.NextDouble() * 100, d = rnd.NextDouble() * 5e8;
            var p = TaskMath.Power(c, g, d);
            Assert.True(TaskMath.Power(c + rnd.NextDouble() * 10, g, d) >= p);
            Assert.True(TaskMath.Power(c, g + rnd.NextDouble() * 10, d) >= p);
            Assert.True(TaskMath.Power(c, g, d + rnd.NextDouble() * 1e8) >= p);
        }
    }

    [Fact]
    public void Группы_приложений_сохраняют_суммы_и_сортировка_устойчива()
    {
        var rnd = new Random(1212);
        for (var k = 0; k < 200; k++)
        {
            var rows = Enumerable.Range(1, rnd.Next(1, 60)).Select(i => R(i * 4, new[] { "a.exe", "B.exe", "b.exe", "c.exe" }[rnd.Next(4)], rnd.NextDouble() * 40, rnd.Next(1000), (ProcGroup)rnd.Next(3), gpu: rnd.Next(3))).ToList();
            var groups = TaskMath.Groups(rows);
            Assert.Equal(rows.Count, groups.Sum(g => g.Members.Count));
            Assert.Equal(groups.Count, groups.Select(g => g.Name.ToLowerInvariant()).Distinct().Count()); // B.exe и b.exe - одно приложение
            foreach (var g in groups)
            {
                Assert.Equal(Math.Min(100, g.Members.Sum(m => m.CpuPercent)), g.CpuPercent, 9);
                Assert.Equal(g.Members.Sum(m => m.S.PrivateBytes), g.Memory);
                Assert.Equal(g.Members.Min(m => m.Group), g.Group); // есть окно хоть у одного - строка в «Приложениях»
            }
            foreach (var by in Enum.GetValues<ProcSort>())
                foreach (var desc in new[] { true, false })
                {
                    var a = TaskMath.SortGroups(groups, by, desc);
                    var b = TaskMath.SortGroups(groups.AsEnumerable().Reverse(), by, desc);
                    Assert.Equal(a.Select(x => x.MinPid), b.Select(x => x.MinPid));
                    Assert.True(a.Zip(a.Skip(1)).All(p => p.First.Group <= p.Second.Group), "приложения, фоновые, Windows - по порядку");
                }
            var cpu = TaskMath.SortGroups(groups, ProcSort.Cpu, true);
            Assert.True(cpu.Zip(cpu.Skip(1)).All(p => p.First.Group != p.Second.Group || p.First.CpuPercent >= p.Second.CpuPercent));
        }
    }

    [Fact]
    public void Пользователи_и_журнал_сохраняют_суммы()
    {
        var rnd = new Random(1213);
        for (var k = 0; k < 200; k++)
        {
            var rows = Enumerable.Range(1, rnd.Next(1, 50)).Select(i => R(i * 4, "p" + rnd.Next(5), rnd.NextDouble() * 5, rnd.Next(1, 1000), session: rnd.Next(3))).ToList();
            var sessions = new[] { new UserSession(1, "u1", "Active"), new UserSession(2, "u2", "Disconnected"), new UserSession(2, "dup", "Active") };
            var users = TaskMath.Users(rows, sessions);
            Assert.Equal(2, users.Count); // повтор сеанса не удваивает
            Assert.Equal(rows.Count(r => r.S.SessionId is 1 or 2), users.Sum(u => u.Processes));
            Assert.Equal(rows.Where(r => r.S.SessionId is 1 or 2).Sum(r => r.S.PrivateBytes), users.Sum(u => u.Memory));
            var items = rows.Select(r => r.S with { CpuTime100ns = rnd.Next(0, 1 << 30), IoReadBytes = rnd.Next(), IoWriteBytes = rnd.Next() }).ToList();
            var hist = TaskMath.History(items);
            var real = items.Where(s => s.Pid is not (0 or 4)).ToList(); // простой и System - не приложения
            Assert.Equal(real.Sum(s => s.CpuTime100ns) / 1e7, hist.Sum(h => h.CpuSeconds), 3);
            Assert.Equal(real.Sum(s => s.IoReadBytes), hist.Sum(h => h.ReadBytes));
            Assert.True(hist.Zip(hist.Skip(1)).All(p => p.First.CpuSeconds >= p.Second.CpuSeconds));
        }
        Assert.Empty(TaskMath.History(new[] { S(0, "System Idle Process", cpu: 999), S(4, "System", cpu: 5) }));
    }

    [Fact]
    public void Автозагрузка_флаг_и_сходство_туда_и_обратно()
    {
        Assert.True(TaskMath.StartupEnabled(null));
        Assert.True(TaskMath.StartupEnabled(Array.Empty<byte>()));
        Assert.True(TaskMath.StartupEnabled(new byte[] { 2, 0, 0, 0 }));
        Assert.True(TaskMath.StartupEnabled(new byte[] { 6 }));
        Assert.False(TaskMath.StartupEnabled(new byte[] { 3, 0, 0, 0 }));
        Assert.False(TaskMath.StartupEnabled(new byte[] { 7 }));
        var when = new DateTime(2026, 12, 12, 15, 30, 0, DateTimeKind.Utc);
        foreach (var on in new[] { true, false })
        {
            var v = TaskMath.StartupValue(on, when);
            Assert.Equal(12, v.Length);
            Assert.Equal(on, TaskMath.StartupEnabled(v));
            if (!on) Assert.Equal(when, DateTime.FromFileTimeUtc(BitConverter.ToInt64(v, 4)));
        }
        var rnd = new Random(1214);
        for (var i = 0; i < 500; i++)
        {
            var n = rnd.Next(1, 65);
            var cpus = Enumerable.Range(0, n).Where(_ => rnd.Next(2) == 1).ToList();
            var mask = TaskMath.AffinityMask(cpus, n);
            Assert.Equal(cpus, TaskMath.AffinityCpus(mask, n));
            Assert.Equal(cpus.Count == 0, mask == 0);
        }
        Assert.Equal(0UL, TaskMath.AffinityMask(new[] { 0, 16 }, 16)); // ЦП, которого нет, - маску не ставим
        Assert.Equal(0UL, TaskMath.AffinityMask(new[] { -1 }, 8));
        Assert.Equal(0.5, TaskMath.Interval(RefreshSpeed.High));
        Assert.True(TaskMath.Interval(RefreshSpeed.Normal) < TaskMath.Interval(RefreshSpeed.Low));
        Assert.Null(TaskMath.Interval(RefreshSpeed.Paused));
    }

    [Fact]
    public void Команда_автозагрузки_и_группа_службы()
    {
        Assert.Equal(@"C:\a b\x.exe", StartupPath.FileOf("\"C:\\a b\\x.exe\" -silent"));
        Assert.Equal(@"C:\x.exe", StartupPath.FileOf(@"C:\x.exe /background"));
        Assert.Equal(@"C:\Program Files\x.exe", StartupPath.FileOf(@"C:\Program Files\x.exe /b"));
        Assert.Equal("rundll32", StartupPath.FileOf("rundll32 shell32.dll,Control_RunDLL"));
        Assert.Null(StartupPath.FileOf("  "));
        Assert.Equal("open", StartupPath.FileOf("\"open")); // кавычка без пары
        Assert.Equal("netsvcs", StartupPath.SvchostGroup(@"C:\Windows\system32\svchost.exe -k netsvcs -p"));
        Assert.Equal("LocalService", StartupPath.SvchostGroup(@"%SystemRoot%\System32\svchost.exe -k LocalService"));
        Assert.Null(StartupPath.SvchostGroup(@"C:\x\service.exe"));
        Assert.Null(StartupPath.SvchostGroup(null));
    }

    [Fact]
    public void Части_памяти_не_меньше_нуля_и_в_сумме_всего()
    {
        var rnd = new Random(1215);
        Assert.Null(PerfDetails.Parts(null));
        Assert.Null(PerfDetails.Parts(new MemoryDetail(null, 5, null, null, null, null, null, null, null, null, null, null)));
        for (var i = 0; i < 3000; i++)
        {
            long? N() => rnd.Next(5) == 0 ? null : (long)(rnd.NextDouble() * 80e9) - (long)5e9; // бывают и отрицательные, и больше всего
            var total = (long)(rnd.NextDouble() * 64e9) + 1;
            var m = new MemoryDetail(total, N() ?? 0, N(), N(), N(), N(), N(), N(), N(), N(), N(), null);
            var p = PerfDetails.Parts(m)!;
            Assert.Equal(total, p.Total);
            Assert.True(p.InUse >= 0 && p.Modified >= 0 && p.Standby >= 0 && p.Free >= 0, $"{p}");
            Assert.Equal(Math.Clamp(m.Available!.Value, 0, total), p.Standby + p.Free); // доступно = ожидание + свободно
            Assert.True(PerfDetails.Reserved(m) is null or >= 0);
        }
        Assert.Equal(1L << 30, PerfDetails.Reserved(new MemoryDetail(31L << 30, 0, null, null, null, null, null, null, null, null, 32L << 30, null)));
    }

    [Fact]
    public void Подробности_обзора_по_видам_устройств()
    {
        var x = DemoSystemStats.Extra(0.3);
        var hw = HardwareCollector.Collect(Fixtures.Sources("pc-home.json"));
        var lang = Lang.Ru;
        string[] Labels(OverviewItem i) => PerfDetails.Rows(i, x, hw, lang).Select(r => r.Label).ToArray();
        var cpu = new OverviewItem(OverviewBuilder.CpuId, OverviewKind.Cpu, "CPU", null, 5, null, null, null, null, null, null);
        Assert.Contains(Strings.T("Ov.Uptime", lang), Labels(cpu));
        Assert.Contains(Strings.T("Ov.Handles", lang), Labels(cpu));
        Assert.Contains(Strings.T("Ov.Logical", lang), Labels(cpu));
        Assert.Equal("3:04:25:07", PerfDetails.Rows(cpu, x, hw, lang).Single(r => r.Label == Strings.T("Ov.Uptime", lang)).Value);
        var mem = new OverviewItem(OverviewBuilder.MemoryId, OverviewKind.Memory, "Mem", null, 40, null, null, 12L << 30, 32L << 30, null, null);
        foreach (var k in new[] { "Ov.InUse", "Ov.Available", "Ov.Committed", "Ov.Cached", "Ov.PagedPool", "Ov.NonPagedPool", "Ov.Slots" })
            Assert.Contains(Strings.T(k, lang), Labels(mem));
        var gpu = new OverviewItem("ov/gpu/x", OverviewKind.Gpu, "GPU", "NVIDIA GeForce RTX 5060 Ti", 12, 46, null, 2L << 30, 8L << 30, null, null);
        var g = Labels(gpu);
        Assert.Equal(new[] { "3D", "Копирование", "Кодирование видео", "Декодирование видео" }, g.Take(4)); // порядок Диспетчера задач
        Assert.Contains(Strings.T("Ov.GpuDedicated", lang), g);
        Assert.Contains(Strings.T("Ov.GpuShared", lang), g);
        // имена не сошлись и адаптер один - всё равно он; адаптеров нет - движков нет
        Assert.NotNull(PerfDetails.AdapterFor("Другое имя", x));
        Assert.Null(PerfDetails.AdapterFor("X", PerfExtra.Empty));
        var disk = new OverviewItem("ov/disk/1", OverviewKind.Disk, "D", null, 1, null, null, null, null, null, null);
        Assert.Contains(Strings.T("Ov.Response", lang), Labels(disk));
        var net = new OverviewItem("ov/net/eth0", OverviewKind.Network, "N", null, null, null, null, null, null, 1, 1);
        Assert.Contains(Strings.T("Ov.Addresses", lang), Labels(net));
        // пустые сведения не роняют и не выдумывают
        foreach (var i in new[] { cpu, mem, gpu, disk, net })
        {
            Assert.All(PerfDetails.Rows(i, null, null, lang), r => Assert.False(string.IsNullOrEmpty(r.Value)));
            Assert.All(PerfDetails.Rows(i, PerfExtra.Empty, null, Lang.En), r => Assert.False(string.IsNullOrEmpty(r.Value)));
        }
        Assert.Equal("0:00:00:00", PerfDetails.Uptime(double.NaN));
        Assert.Equal("1:00:00:01", PerfDetails.Uptime(86401.7));
    }

    // ---------- страница ----------

    private static (TasksViewModel Vm, FakeProcessControl Ctl, FakeTaskActions Act, DemoTaskSource Src) Make()
    {
        var src = new DemoTaskSource();
        var ctl = new FakeProcessControl { Source = src };
        var act = new FakeTaskActions();
        var services = UiHarness.Services(Fixtures.Sources("pc-home.json")) with { Tasks = src, ProcControl = ctl, TaskActions = act };
        var vm = new TasksViewModel(services);
        vm.Refresh();
        vm.Refresh();
        return (vm, ctl, act, src);
    }

    private static TaskRowVm Row(TasksViewModel vm, string name) => vm.Rows.First(r => !r.IsHeader && r.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Процессы_группы_раскрытие_поиск_и_выбор_не_прыгает()
    {
        var (vm, _, _, _) = Make();
        Assert.Contains(vm.Rows, r => r.Header == ProcGroup.App);
        Assert.Contains(vm.Rows, r => r.Header == ProcGroup.Windows);
        var chrome = Row(vm, "chrome.exe");
        Assert.Equal("chrome.exe (3)", chrome.Name);
        Assert.True(chrome.CanExpand);
        var at = vm.Rows.IndexOf(chrome);
        Assert.True(vm.Rows.Take(at).Last(r => r.IsHeader).Header == ProcGroup.App, "приложение с окном - в «Приложениях»");
        vm.Toggle(chrome);
        Assert.Equal(new[] { 4120, 4188, 4204 }.OrderBy(x => x), vm.Rows.Skip(at + 1).Take(3).Select(r => r.Pid).OrderBy(x => x));
        Assert.All(vm.Rows.Skip(at + 1).Take(3), r => Assert.Equal(1, r.Depth));
        vm.Pick(chrome);
        vm.Refresh();
        Assert.Same(chrome, vm.Selected); // обновление не сбрасывает выбор
        Assert.True(chrome.IsSelected);
        vm.Query = "vlc";
        Assert.Equal(new[] { "vlc.exe" }, vm.Rows.Where(r => !r.IsHeader).Select(r => r.Name));
        vm.Query = "6110";
        Assert.Single(vm.Rows, r => !r.IsHeader);
        vm.Query = "";
        Assert.DoesNotContain(vm.Rows, r => r.Name.StartsWith("System Idle", StringComparison.Ordinal)); // простой - не процесс
        vm.SortColumn(ProcSort.Cpu); // был ЦП по убыванию - станет по возрастанию
        Assert.False(vm.SortDesc);
        Assert.Contains("\uE70E", vm.Headers[1].Arrow);
        vm.SortColumn(ProcSort.Name);
        Assert.False(vm.SortDesc);
        var apps = vm.Rows.SkipWhile(r => r.Header != ProcGroup.App).Skip(1).TakeWhile(r => !r.IsHeader && r.Depth == 0 || r.Depth == 1).Where(r => r.Depth == 0).Select(r => r.Name).ToList();
        Assert.Equal(apps.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), apps);
        vm.Dispose();
    }

    [Fact]
    public void Снять_задачу_только_выбранное_системное_с_предупреждением()
    {
        var (vm, ctl, _, _) = Make();
        Assert.Equal(0, vm.TryEndTask()); // ничего не выбрано - ничего не снимается
        Assert.Empty(ctl.Calls);
        vm.Pick(Row(vm, "chrome.exe"));
        var asked = 0;
        vm.Confirm = _ => { asked++; return false; };
        Assert.Equal(3, vm.TryEndTask()); // приложение - все его процессы, без вопроса
        Assert.Equal(0, asked);
        Assert.Equal(new[] { "kill 4120", "kill 4188", "kill 4204" }, ctl.Calls);
        Assert.DoesNotContain(vm.Rows, r => r.Name.StartsWith("chrome", StringComparison.Ordinal)); // список обновлён
        ctl.Calls.Clear();
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "details"));
        vm.Pick(vm.Rows.Single(r => r.Pid == 980)); // lsass
        Assert.Equal(0, vm.TryEndTask());
        Assert.Equal(1, asked);
        Assert.Empty(ctl.Calls);
        vm.Confirm = _ => true;
        Assert.Equal(1, vm.TryEndTask());
        Assert.Equal(new[] { "kill 980" }, ctl.Calls);
        vm.Dispose();
    }

    [Fact]
    public void Завершить_дерево_дети_первыми_по_подтверждению()
    {
        var (vm, ctl, _, _) = Make();
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "details"));
        vm.Pick(vm.Rows.Single(r => r.Pid == 4120));
        string? text = null;
        vm.Confirm = t => { text = t; return false; };
        Assert.Equal(0, vm.TryEndTree());
        Assert.Contains("3", text);
        Assert.Empty(ctl.Calls);
        vm.Confirm = _ => true;
        Assert.Equal(3, vm.TryEndTree());
        Assert.Equal("kill 4120", ctl.Calls[^1]); // родитель - последним
        Assert.Equal(new[] { "kill 4188", "kill 4204" }, ctl.Calls.Take(2).OrderBy(x => x));
        vm.Dispose();
    }

    [Fact]
    public void Приоритет_сходство_и_отказ_в_доступе_через_UAC()
    {
        var (vm, ctl, act, _) = Make();
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "details"));
        vm.Pick(vm.Rows.Single(r => r.Pid == 6110));
        var asked = false;
        vm.Confirm = _ => { asked = true; return false; };
        Assert.False(vm.TrySetPriority(ProcPriority.Realtime));
        Assert.True(asked);
        Assert.True(vm.TrySetPriority(ProcPriority.BelowNormal));
        Assert.Equal(ProcPriority.BelowNormal, ctl.Priorities[6110]);
        vm.OpenAffinityCommand.Execute(null);
        Assert.Equal(16, vm.Cpus.Count);
        Assert.All(vm.Cpus, c => Assert.True(c.IsChecked));
        foreach (var c in vm.Cpus) c.IsChecked = false;
        Assert.False(vm.TryApplyAffinity()); // ни одного ЦП - не ставим
        Assert.False(ctl.Affinity.ContainsKey(6110));
        vm.OpenAffinityCommand.Execute(null);
        foreach (var c in vm.Cpus.Skip(2)) c.IsChecked = false;
        Assert.True(vm.TryApplyAffinity());
        Assert.Equal(3UL, ctl.Affinity[6110]);
        ctl.Denied.Add(6110);
        Assert.False(vm.TrySetPriority(ProcPriority.High));
        Assert.True(vm.HasPendingAdmin);
        Assert.Equal(("priority", "6110 High"), vm.PendingAdmin);
        act.ElevateResult = false; // в UAC нажали «Нет»
        Assert.False(vm.TryRetryAsAdmin());
        Assert.Equal("elevate priority 6110 High", act.Calls[^1]);
        Assert.False(vm.HasPendingAdmin);
        Assert.Equal(Strings.T("Task.Cancelled", Loc.Instance.Lang), vm.Status);
        Assert.False(vm.TryRetryAsAdmin()); // нечего повторять
        vm.Dispose();
    }

    [Fact]
    public void Автозагрузка_службы_и_прочие_действия()
    {
        var (vm, _, act, src) = Make();
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "startup"));
        Assert.Equal(src.StartupItems.Count, vm.Rows.Count);
        var steam = vm.Rows.Single(r => r.Name == "Steam");
        Assert.Equal(Strings.T("Task.Disabled", Loc.Instance.Lang), steam.C2);
        vm.Pick(steam);
        Assert.True(vm.HasStartupSelection);
        Assert.True(vm.TryToggleStartup());
        Assert.Equal("startup Steam True", act.Calls[^1]); // выключенный - включить
        act.Deny = true;
        vm.Pick(vm.Rows.Single(r => r.Name == "SecurityHealth"));
        Assert.False(vm.TryToggleStartup());
        Assert.Equal("startup", vm.PendingAdmin!.Value.Verb);
        Assert.Contains("SecurityHealth", vm.PendingAdmin!.Value.Arg);
        act.Deny = false;
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "services"));
        vm.Pick(vm.Rows.Single(r => r.Name == "Spooler"));
        vm.Confirm = _ => false;
        Assert.False(vm.TryStopService()); // остановка - только по подтверждению
        Assert.DoesNotContain(act.Calls, c => c.StartsWith("stop", StringComparison.Ordinal));
        Assert.True(vm.TryStartService());
        Assert.Equal("start Spooler", act.Calls[^1]);
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "users"));
        Assert.Single(vm.Rows);
        Assert.Equal(DemoTaskSource.Procs.Count(p => p.Session == 1).ToString(), vm.Rows[0].C2);
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "history"));
        Assert.Contains(vm.Rows, r => r.Name == "chrome.exe" && r.C1 == "3");
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "details"));
        vm.Pick(vm.Rows.Single(r => r.Pid == 6110));
        vm.OpenLocationCommand.Execute(null);
        vm.SearchOnlineCommand.Execute(null);
        Assert.NotNull(vm.TryDump());
        Assert.True(vm.TryEfficiency());
        Assert.Equal(new[] { @"open C:\Program Files\VideoLAN\VLC\vlc.exe", "search vlc.exe", "dump 6110", "efficiency 6110 True" }, act.Calls.TakeLast(4));
        vm.Confirm = _ => false;
        Assert.False(vm.TryRestartExplorer());
        Assert.DoesNotContain("explorer", act.Calls);
        vm.RunText = "notepad";
        Assert.True(vm.TryRunTask());
        Assert.Equal("run notepad False", act.Calls[^1]);
        Assert.Equal("", vm.RunText);
        Assert.False(vm.TryRunTask()); // пустая строка - ничего
        vm.SelectSpeedCommand.Execute(vm.Speeds.Single(s => s.Key == "Paused"));
        Assert.Equal(RefreshSpeed.Paused, vm.Speed);
        vm.Dispose();
    }

    [Fact]
    public void Колонки_прячутся_в_узком_окне_и_клавиши_страниц()
    {
        var (vm, _, _, _) = Make();
        vm.SetAvailableWidth(1100);
        Assert.Equal(6, vm.VisibleColumns);
        vm.SetAvailableWidth(520);
        Assert.Equal(3, vm.VisibleColumns);
        Assert.True(200 + Enumerable.Range(0, 3).Sum(i => vm.ColumnScale[i] * TasksViewModel.ColWidth) <= 520); // влезают целиком
        Assert.Equal(0, vm.W4.Value);
        Assert.Equal("", vm.Headers[4].Text); // спрятанная колонка без заголовка
        vm.SetAvailableWidth(100);
        Assert.Equal(1, vm.VisibleColumns);
        vm.SelectTabCommand.Execute(vm.Tabs.Single(t => t.Key == "startup"));
        vm.SetAvailableWidth(2000);
        Assert.Equal(3, vm.VisibleColumns); // у автозагрузки колонок меньше
        Assert.Equal(Math.Round(TasksViewModel.ColWidth * vm.ColumnScale[0]), vm.W1.Value);
        vm.Dispose();
        var n = Enum.GetValues<AppPage>().Length;
        Assert.Equal(AppPage.Tasks, MainWindow.PageOfKey(Key.D1 + (int)AppPage.Tasks));
        Assert.Equal((AppPage)(n - 1), MainWindow.PageOfKey(n == 10 ? Key.D0 : Key.D1 + n - 1));
        if (n < 9) Assert.Null(MainWindow.PageOfKey(Key.D9));
        Assert.Null(MainWindow.PageOfKey(Key.A));
    }

    [Fact]
    public void Страница_читаема_во_всех_темах_и_вкладках()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var problems = new List<string>();
            try
            {
                ui.Vm.Tasks.Refresh();
                ui.Vm.Tasks.Refresh();
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var tab in TasksViewModel.TabKeys)
                    {
                        ui.Vm.Tasks.SelectTabCommand.Execute(ui.Vm.Tasks.Tabs.Single(t => t.Key == tab));
                        foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                        {
                            if (tab is not ("procs" or "details") && w < 1000) continue;
                            ui.Render(AppPage.Tasks, w, h);
                            ((PcInfo.App.Views.TasksView)ui.Window.FindName("TasksPage")).SyncWidth();
                            var bmp = ui.Render(AppPage.Tasks, w, h);
                            problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"tasks-{tab}-{theme}-{w}x{h}"));
                            if (theme is "EmeraldGlass" or "Mac84" || tab == "procs") ViewChecks.Save(bmp, $"tasks-{tab}-{theme}-{w}x{h}");
                        }
                    }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        });
    }

    [Fact]
    public void Таблица_и_главная_кнопка_на_первом_экране_даже_в_узком_окне()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Vm.Tasks.Refresh();
                ui.Vm.Tasks.Refresh();
                foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                {
                    ui.Render(AppPage.Tasks, w, h);
                    var page = (PcInfo.App.Views.TasksView)ui.Window.FindName("TasksPage");
                    var table = (FrameworkElement)page.FindName("Table");
                    var end = (FrameworkElement)page.FindName("EndTaskButton");
                    var t = table.TransformToAncestor(ui.Root).TransformBounds(new Rect(table.RenderSize));
                    var b = end.TransformToAncestor(ui.Root).TransformBounds(new Rect(end.RenderSize));
                    Assert.True(t.Height >= 110, $"{w}x{h}: таблицы почти не видно ({t})"); // не меньше четырёх строк
                    Assert.True(b.Bottom <= h && b.Right <= w, $"{w}x{h}: «Снять задачу» за краем ({b})");
                    Assert.Equal(w < MainWindow.CompactWidth, ui.Vm.Tasks.Compact);
                }
                ui.Vm.Tasks.MoreOpen = true; // «Ещё» показывает остальное
                Assert.True(ui.Vm.Tasks.ShowSecondary);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Обзор_структура_памяти_и_движки_видеокарты_видны()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var problems = new List<string>();
            try
            {
                var ov = ui.Vm.Overview;
                ov.Select(ov.Rows.Single(r => r.Kind == OverviewKind.Memory));
                Assert.True(ov.HasParts);
                Assert.Equal(32L << 30, ov.Parts!.Total);
                Assert.Contains(ov.DetailRows, r => r.Label == Strings.T("Ov.Committed", Loc.Instance.Lang));
                var labels = ov.DetailRows.Select(r => r.Label).ToList();
                Assert.Equal(labels.Count, labels.Distinct().Count()); // строки не повторяются
                Assert.DoesNotContain(Strings.T("Ov.Used", Loc.Instance.Lang), labels); // «Занято» = «Используется»
                Assert.DoesNotContain(Strings.T("Ov.Reserved", Loc.Instance.Lang), labels); // ноль не показываем
                foreach (var theme in new[] { "EmeraldGlass", "Mac84", "Retro95" })
                {
                    ui.ApplyTheme(theme);
                    var bmp = ui.Render(AppPage.Overview, 1280, 800);
                    problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"ov-mem-{theme}"));
                    ViewChecks.Save(bmp, $"ov-mem-{theme}");
                }
                ov.Select(ov.Rows.First(r => r.Kind == OverviewKind.Gpu));
                var demo = new DemoSensorSource(9);
                var stats = new DemoSystemStats();
                for (var i = 0; i < 5; i++) ov.Apply(200 + i, demo.Read(), stats.Read());
                Assert.False(ov.HasParts);
                Assert.Equal(4, ov.Engines.Count);
                Assert.Equal("3D", ov.Engines[0].Title);
                Assert.All(ov.Engines, e => Assert.NotEmpty(e.Points));
                var bmp2 = ui.Render(AppPage.Overview, 1280, 800);
                problems.AddRange(ViewChecks.Problems(ui.Root, bmp2, "ov-gpu"));
                ViewChecks.Save(bmp2, "ov-gpu");
                var bmp3 = ui.Render(AppPage.Overview, 640, 520);
                problems.AddRange(ViewChecks.Problems(ui.Root, bmp3, "ov-gpu-narrow"));
                ViewChecks.Save(bmp3, "ov-gpu-narrow");
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        });
    }

    // ---------- этот ПК (только чтение) ----------

    [Fact]
    public void Этот_ПК_сведения_процесса_службы_сеансы_и_память()
    {
        using var src = new TaskSource();
        var snap = src.Take();
        var me = snap.Items.Single(p => p.Pid == Environment.ProcessId);
        var x = src.Extra(me);
        Assert.False(string.IsNullOrEmpty(x.User));
        Assert.Equal(Environment.Is64BitProcess ? "x64" : "x86", x.Arch);
        Assert.Contains("testhost", x.CommandLine ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Same(x, src.Extra(me)); // кеш
        var svcs = src.Services();
        Assert.True(svcs.Count > 50, $"служб {svcs.Count}");
        Assert.Contains(svcs, s => s.Name.Equals("RpcSs", StringComparison.OrdinalIgnoreCase) && s.State == ServiceState.Running && s.Pid > 0);
        Assert.Contains(svcs, s => s.Group is not null);
        using (var self = Process.GetCurrentProcess())
            Assert.Contains(src.Sessions(), s => s.SessionId == self.SessionId);
        _ = src.Startup();
        _ = src.WindowPids();
        Assert.All(src.GpuEngines(), e => Assert.InRange(e.Percent, 0, 100));
        // сумма частной памяти процессов не больше занятой памяти системы
        var mem = MemoryStatus.Read()!.Value;
        Assert.True(snap.Items.Sum(p => p.PrivateBytes) <= (mem.Total - mem.Free) * 1.05, "процессы заняли больше, чем занято");
        using var stats = new SystemStatsSource();
        stats.Read();
        var s2 = stats.Read();
        var e2 = s2.Extra!;
        Assert.NotNull(e2.Memory?.Committed);
        Assert.True(e2.Counts?.Processes > 20);
        Assert.True(e2.Counts?.UptimeSeconds > 0);
        var parts = PerfDetails.Parts(e2.Memory);
        Assert.NotNull(parts);
        Assert.Equal(e2.Memory!.Total, parts!.Total);
        Assert.InRange(Math.Abs((double)(e2.Counts!.Processes!.Value - snap.Items.Count)), 0, snap.Items.Count * 0.1 + 10);
    }
}
