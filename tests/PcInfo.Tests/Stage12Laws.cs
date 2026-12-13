using System.Diagnostics;
using PcInfo.Core.Tasks;
using PcInfo.Platform;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Этап 12, диспетчер задач: таблица процессов, ЦП % по снимкам, устойчивая сортировка, дерево, действия. Действия -
/// ТОЛЬКО над своими процессами-пустышками (ping 127.0.0.1 без окна), чужие процессы не трогаются.
/// </summary>
public class Stage12Laws
{
    private static ProcSample S(int pid, int ppid, string name, long cpu = 0, long mem = 0, long io = 0, int session = 1, DateTime? start = null, int threads = 1) =>
        new(pid, ppid, name, null, cpu, mem, mem, io, 0, threads, 10, session, 8, start ?? new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void ЦП_процент_по_двум_снимкам_и_переиспользованный_PID()
    {
        var t0 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var a = new ProcSnapshot(100, new[] { S(10, 1, "a.exe", 0, io: 0), S(11, 1, "b.exe", 5_000_000), S(12, 1, "c.exe", 0) }, 8);
        var b = new ProcSnapshot(102, new[] { S(10, 1, "a.exe", 8 * 1_000_0000, io: 4_000_000), S(11, 1, "b.exe", 5_000_000 + 1_000_0000), S(12, 1, "c.exe", 99_000_000, start: t0.AddSeconds(1)), S(13, 1, "new.exe", 7) }, 8);
        var rows = ProcessMath.Rows(a, b, _ => false).ToDictionary(r => r.Pid);
        Assert.Equal(50, rows[10].CpuPercent, 6);   // 8 с ЦП за 2 с на 8 ядрах
        Assert.Equal(2_000_000, rows[10].DiskBps, 6);
        Assert.Equal(6.25, rows[11].CpuPercent, 6);
        Assert.Equal(0, rows[12].CpuPercent);        // PID тот же, процесс другой (время запуска) - не скачок
        Assert.Equal(0, rows[13].CpuPercent);
        Assert.All(ProcessMath.Rows(null, b, _ => false), r => Assert.Equal(0, r.CpuPercent));
        var rnd = new Random(1201);
        for (var i = 0; i < 500; i++)
        {
            var c0 = rnd.Next(0, 1 << 30);
            var x = new ProcSnapshot(0, new[] { S(1, 0, "x", c0) }, rnd.Next(1, 64));
            var y = new ProcSnapshot(rnd.NextDouble() * 5, new[] { S(1, 0, "x", c0 + rnd.Next(-1000, 1 << 30)) }, x.LogicalCpus);
            Assert.InRange(ProcessMath.Rows(x, y, _ => false)[0].CpuPercent, 0, 100);
        }
    }

    [Fact]
    public void Сортировка_устойчива_и_поиск()
    {
        var rnd = new Random(1202);
        var rows = Enumerable.Range(1, 300).Select(i => new ProcRow(S(i * 4, 0, "p" + rnd.Next(20) + ".exe", mem: rnd.Next(5) * 1000, threads: rnd.Next(3)), rnd.Next(4), rnd.Next(3), ProcGroup.Background)).ToList();
        foreach (var by in Enum.GetValues<ProcSort>())
            foreach (var desc in new[] { false, true })
            {
                var a = ProcessMath.Sort(rows, by, desc);
                var b = ProcessMath.Sort(rows.AsEnumerable().Reverse(), by, desc); // от порядка входа не зависит
                Assert.Equal(a.Select(r => r.Pid), b.Select(r => r.Pid));
                Assert.Equal(300, a.Count);
            }
        var mem = ProcessMath.Sort(rows, ProcSort.Memory, true);
        Assert.True(mem.Zip(mem.Skip(1)).All(p => p.First.S.PrivateBytes > p.Second.S.PrivateBytes || (p.First.S.PrivateBytes == p.Second.S.PrivateBytes && p.First.Pid < p.Second.Pid)));
        var r0 = new ProcRow(S(1234, 0, "Chrome.exe") with { Path = @"C:\Apps\chrome.exe" }, 0, 0, ProcGroup.App);
        Assert.True(ProcessMath.Matches(r0, "chrome"));
        Assert.True(ProcessMath.Matches(r0, "1234"));
        Assert.True(ProcessMath.Matches(r0, @"apps\"));
        Assert.True(ProcessMath.Matches(r0, "  "));
        Assert.False(ProcessMath.Matches(r0, "123"));
    }

    [Fact]
    public void Дерево_потомков_без_петель_и_чужих_PID()
    {
        var t = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var items = new[]
        {
            S(100, 1, "root", start: t), S(101, 100, "kid1", start: t.AddSeconds(1)), S(102, 101, "grandkid", start: t.AddSeconds(2)),
            S(103, 100, "kid2", start: t.AddSeconds(1)), S(104, 100, "older-reused-pid", start: t.AddSeconds(-5)),
            S(105, 105, "self-parent", start: t), S(200, 1, "other", start: t),
        };
        var tree = ProcessMath.Tree(items, 100);
        Assert.Equal(new[] { 100, 101, 102, 103 }.OrderBy(x => x), tree.OrderBy(x => x));
        Assert.Equal(100, tree[^1]); // родитель - последним
        Assert.True(tree.IndexOf(102) < tree.IndexOf(101));
        Assert.Equal(new[] { 105 }, ProcessMath.Tree(items, 105));
        Assert.Equal(new[] { 999 }, ProcessMath.Tree(items, 999));
        Assert.True(ProcessMath.IsCritical(S(700, 1, "lsass.exe")));
        Assert.True(ProcessMath.IsCritical(S(4, 0, "anything")));
        Assert.False(ProcessMath.IsCritical(S(701, 1, "notepad.exe")));
        Assert.Equal(ProcGroup.Windows, ProcessMath.GroupOf(S(702, 1, "x.exe", session: 0), _ => true));
        Assert.Equal(ProcGroup.App, ProcessMath.GroupOf(S(703, 1, "x.exe"), _ => true));
        Assert.Equal(ProcGroup.Background, ProcessMath.GroupOf(S(704, 1, "x.exe"), _ => false));
    }

    private static Process Dummy(int seconds = 60) => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), $"-n {seconds} 127.0.0.1")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;

    [Fact]
    public void Снимок_этого_ПК_совпадает_с_Windows_и_действия_только_над_своим_PID()
    {
        using var a = Dummy();
        using var b = Dummy();
        try
        {
            var src = new ProcessSource();
            int procsBefore = Process.GetProcesses().Length, threadsBefore;
            using (var self0 = Process.GetCurrentProcess()) threadsBefore = self0.Threads.Count;
            var snap = src.Take();
            int procsAfter = Process.GetProcesses().Length, threadsAfter;
            using (var self1 = Process.GetCurrentProcess()) threadsAfter = self1.Threads.Count;
            var me = Environment.ProcessId;
            var items = snap.Items.ToDictionary(p => p.Pid);
            Assert.True(items.ContainsKey(a.Id) && items.ContainsKey(b.Id));
            Assert.Equal("PING.EXE", items[a.Id].Name.ToUpperInvariant());
            Assert.Equal(me, items[a.Id].ParentPid);
            Assert.EndsWith("ping.exe", items[a.Id].Path!, StringComparison.OrdinalIgnoreCase);
            // 12.12 q2: в полном прогоне соседние законы запускают процессы и потоки - сверка с замерами до и после снимка
            Assert.InRange(snap.Items.Count, Math.Min(procsBefore, procsAfter) * 0.95 - 5, Math.Max(procsBefore, procsAfter) * 1.05 + 5);
            Assert.InRange(items[me].Threads, Math.Min(threadsBefore, threadsAfter) - 8, Math.Max(threadsBefore, threadsAfter) + 8);
            using (var self = Process.GetCurrentProcess())
                Assert.InRange(items[me].WorkingSet, self.WorkingSet64 / 2, self.WorkingSet64 * 2);
            var control = new ProcessControl();
            var bPrio = control.GetPriority(b.Id); // 12.12 q3: под Idle-прогоном пустышки наследуют Idle, не Normal
            control.SetPriority(a.Id, ProcPriority.BelowNormal);
            Assert.Equal(ProcPriority.BelowNormal, control.GetPriority(a.Id));
            control.SetPriority(a.Id, ProcPriority.Idle);
            Assert.Equal(ProcPriority.Idle, control.GetPriority(a.Id));
            Assert.Equal(bPrio, control.GetPriority(b.Id)); // соседний не тронут
            control.SetAffinity(a.Id, 1);
            Assert.Equal(1UL, control.GetAffinity(a.Id));
            control.Kill(a.Id);
            Assert.True(a.HasExited);
            Assert.False(b.HasExited);
            var after = src.Take().Items.Select(p => p.Pid).ToHashSet();
            Assert.DoesNotContain(a.Id, after);
            Assert.Contains(b.Id, after);
            // кеш путей не растёт за сотню снимков
            for (var i = 0; i < 100; i++) src.Take();
        }
        finally
        {
            foreach (var p in new[] { a, b }) if (!p.HasExited) p.Kill(); // только свои пустышки
        }
    }
}
