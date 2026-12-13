using System.Globalization;

namespace PcInfo.Core.Bench;

/// <summary>Единица колонки таблицы: от неё зависят перевод числа (байты/с -> ГБ/с) и знаки после запятой.</summary>
public enum CellUnit { Points, GBps, MBps, Iops, Ns, Ms, Fps, Gflops, Mhz, Celsius, Watts, Percent, Seconds, Count, MSamples, Bytes }

/// <summary>Колонка: заголовок (ключ строк) и единица - единица пишется в заголовке, в ячейках только числа.</summary>
public sealed record TableColumn(string TitleKey, CellUnit Unit);

/// <summary>Строка: подпись (ключ строк; «=текст» - как есть) и ключ метрики на каждую колонку (null - пусто).</summary>
public sealed record TableRowSpec(string Label, IReadOnlyList<string?> Keys);

/// <summary>Таблица теста: из каких метрик какой записи истории строится.</summary>
public sealed record TableSpec(string TestId, string FirstColumnKey, IReadOnlyList<TableColumn> Columns, IReadOnlyList<TableRowSpec> Rows);

/// <summary>Ячейка: число этого прогона и (мелко, серым) число прошлого прогона.</summary>
public sealed record TableCell(string Text, string? Prev = null);

/// <summary>
/// Готовая таблица результатов (этап 10, Алексей 30.10: «каждый тест - одинаковая карточка ... ТАБЛИЦА результатов
/// (колонки, числа вправо, единицы в заголовке), история»). <see cref="PrevOnly"/> - в этом сеансе тест не запускали,
/// в таблице прошлый прогон серым с подписью «Прошлый прогон: дата время».
/// </summary>
public sealed record ResultTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<TableCell>> Rows, string? PrevCaption, bool PrevOnly);

public static class BenchTables
{
    public const string Dash = "-";

    private static TableRowSpec R(string label, params string?[] keys) => new(label, keys);
    private static TableColumn C(string key, CellUnit u) => new(key, u);

    public static readonly TableSpec CpuScore = new("cpu.score", "Tbl.Test",
        new[] { C("Tbl.Single", CellUnit.Points), C("Tbl.Multi", CellUnit.Points) },
        new[] { R("Tbl.Sum", "pts.cpu.1", "pts.cpu.n") }
            .Concat(Points.CpuWeights.Keys.Select(id => R("Score." + id, "pts." + id + ".1", "pts." + id + ".n"))).ToArray());

    public static readonly TableSpec Cache = new("mem.cache", "Tbl.Level",
        new[] { C("Tbl.Read", CellUnit.GBps), C("Tbl.Write", CellUnit.GBps), C("Tbl.Copy", CellUnit.GBps), C("Tbl.Latency", CellUnit.Ns) },
        new[] { "l1", "l2", "l3", "ram" }.Select(l => R("=" + l.ToUpperInvariant(), $"mem.{l}.read", $"mem.{l}.write", $"mem.{l}.copy", $"mem.{l}.latency")).ToArray());

    public static readonly TableSpec Memory = new("mem.bench", "Tbl.Test",
        new[] { C("Tbl.Read", CellUnit.GBps), C("Tbl.Write", CellUnit.GBps), C("Tbl.Copy", CellUnit.GBps), C("Tbl.Latency", CellUnit.Ns), C("Tbl.Errors", CellUnit.Count) },
        new[] { R("Tests.Memory", "mem.read", "mem.write", "mem.copy", "mem.latency", "mem.errors") });

    public static readonly TableSpec Stability = new("mem.stability", "Tbl.Test",
        new[] { C("Tbl.Checked", CellUnit.Bytes), C("Tbl.Passes", CellUnit.Count), C("Tbl.Errors", CellUnit.Count) },
        new[] { R("Stab.Title", "mem.checked", "mem.passes", "mem.errors") });

    public static readonly TableSpec Disk = new("disk", "Tbl.Mode",
        new[] { C("Tbl.Write", CellUnit.MBps), C("Tbl.Read", CellUnit.MBps), C("Tbl.WriteIops", CellUnit.Iops), C("Tbl.ReadIops", CellUnit.Iops) },
        new[]
        {
            R("Tbl.Seq", "disk.seq.write", "disk.seq.read", null, null),
            R("Tbl.Rnd", "disk.rnd.write", "disk.rnd.read", "disk.rnd.write.iops", "disk.rnd.read.iops"),
            R("Tbl.RndQ32", "disk.rnd.q32.write", "disk.rnd.q32.read", "disk.rnd.q32.write.iops", "disk.rnd.q32.read.iops"),
        });

    public static readonly TableSpec Latency = new("timer.latency", "Tbl.Test",
        new[] { C("Tbl.Mean", CellUnit.Ms), C("Tbl.P99", CellUnit.Ms), C("Tbl.Max", CellUnit.Ms), C("Tbl.Count", CellUnit.Count) },
        new[]
        {
            R("Lat.Sleep", "timer.jitter.ms", "timer.jitter.p99.ms", "timer.jitter.max.ms", null),
            R("Lat.Gaps", null, null, "thread.gap.max.ms", "thread.missed"),
            R("Lat.Dpc", "dpc.mean.ms", "dpc.p99.ms", "dpc.max.ms", "dpc.count"),
        });

    public static readonly TableSpec Stress = new("cpu.stress", "Tbl.Value",
        new[] { C("Tbl.ClockStart", CellUnit.Mhz), C("Tbl.ClockEnd", CellUnit.Mhz), C("Tbl.Drop", CellUnit.Percent), C("Tbl.TempMax", CellUnit.Celsius), C("Tbl.PowerMax", CellUnit.Watts) },
        new[] { R("Tbl.ThisRun", "cpu.clock.start", "cpu.clock.end", "cpu.drop", "cpu.temp.max", "cpu.power.max") });

    public static readonly TableSpec GpuStress = new("gpu.stress", "Tbl.Value",
        new[] { C("Tbl.Fps", CellUnit.Fps), C("Tbl.Drop", CellUnit.Percent), C("Tbl.TempMax", CellUnit.Celsius), C("Tbl.PowerMax", CellUnit.Watts) },
        new[] { R("Tbl.ThisRun", "gpu.stress.fps", "gpu.drop", "gpu.temp.max", "gpu.power.max") });

    public static readonly TableSpec GpuScenes = new("gpu.3d", "Tbl.Scene",
        new[] { C("Tbl.Fps1080", CellUnit.Fps), C("Tbl.Low1080", CellUnit.Fps), C("Tbl.Fps1440", CellUnit.Fps), C("Tbl.Low1440", CellUnit.Fps), C("Tbl.Points", CellUnit.Points) },
        Points.SceneWeights.Keys.Select(s => R("Gpu.Scene." + s, $"gpu.{s}.1080.fps", $"gpu.{s}.1080.low", $"gpu.{s}.1440.fps", $"gpu.{s}.1440.low", $"pts.scene.{s}"))
            .Append(R("Tbl.Sum", null, null, null, null, "pts.gpu.scenes")).ToArray());

    public static readonly TableSpec GpuCompute = new("gpu.compute", "Tbl.Test",
        new[] { C("Tbl.Fp32", CellUnit.Gflops), C("Tbl.Fp64", CellUnit.Gflops), C("Tbl.GpuMem", CellUnit.GBps) },
        new[] { R("Tbl.ThisRun", "gpu.fp32", "gpu.fp64", "gpu.mem.bps") });

    public static readonly TableSpec Ray = new("rt", "Tbl.Device",
        new[] { C("Tbl.Samples", CellUnit.MSamples), C("Tbl.Seconds", CellUnit.Seconds), C("Tbl.Points", CellUnit.Points) },
        new[] { R("Device.Cpu", "rt.cpu.msps", "rt.cpu.seconds", "pts.rt.cpu"), R("Device.Gpu", "rt.gpu.msps", "rt.gpu.seconds", "pts.rt.gpu") });

    public static readonly TableSpec VideoDecode = new("video.dec", "Tbl.Decoder",
        new[] { C("Tbl.PerStream", CellUnit.Fps), C("Tbl.Dropped", CellUnit.Percent), C("Tbl.Engine", CellUnit.Percent) },
        new[]
        {
            R("Tbl.Gpu1", "video.dec.gpu.1.fps", "video.dec.gpu.1.drop", "video.dec.gpu.1.load"),
            R("Tbl.Gpu4", "video.dec.gpu.4.fps", "video.dec.gpu.4.drop", "video.dec.gpu.4.load"),
            R("Tbl.Gpu9", "video.dec.gpu.9.fps", "video.dec.gpu.9.drop", "video.dec.gpu.9.load"),
            R("Tbl.Cpu1", "video.dec.cpu.1.fps", "video.dec.cpu.1.drop", null),
        });

    public static readonly TableSpec VideoEncode = new("video.enc", "Tbl.Encoder",
        new[] { C("Tbl.Speed", CellUnit.Fps) },
        new[]
        {
            R("Tbl.H264Cpu", "video.enc.h264.cpu"), R("Tbl.H264Gpu", "video.enc.h264.gpu"),
            R("Tbl.HevcCpu", "video.enc.hevc.cpu"), R("Tbl.HevcGpu", "video.enc.hevc.gpu"),
        });

    public static readonly TableSpec Full = new("bench.full", "Tbl.Part",
        new[] { C("Tbl.Points", CellUnit.Points) },
        new[]
        {
            R("Full.Part.Cpu", "pts.cpu"), R("Full.Part.Memory", "pts.mem"), R("Full.Part.Disk", "pts.disk"), R("Full.Part.Gpu", "pts.gpu"),
            R("Full.Total", "pts.total"),
        });

    /// <summary>Все таблицы (законы: у каждой ключи подписей есть в словаре, ключи метрик различны внутри строки).</summary>
    public static IReadOnlyList<TableSpec> All { get; } = new[] { CpuScore, Cache, Memory, Stability, Disk, Latency, Stress, GpuStress, GpuScenes, GpuCompute, Ray, VideoDecode, VideoEncode, Full };

    public static string UnitText(CellUnit u, Lang lang) => (u, lang) switch
    {
        (CellUnit.Points, Lang.Ru) => "баллы", (CellUnit.Points, _) => "points",
        (CellUnit.GBps, Lang.Ru) => "ГБ/с", (CellUnit.GBps, _) => "GB/s",
        (CellUnit.MBps, Lang.Ru) => "МБ/с", (CellUnit.MBps, _) => "MB/s",
        (CellUnit.Iops, _) => "IOPS",
        (CellUnit.Ns, Lang.Ru) => "нс", (CellUnit.Ns, _) => "ns",
        (CellUnit.Ms, Lang.Ru) => "мс", (CellUnit.Ms, _) => "ms",
        (CellUnit.Fps, Lang.Ru) => "кадр/с", (CellUnit.Fps, _) => "FPS",
        (CellUnit.Gflops, Lang.Ru) => "ГФлопс", (CellUnit.Gflops, _) => "GFLOPS",
        (CellUnit.Mhz, Lang.Ru) => "МГц", (CellUnit.Mhz, _) => "MHz",
        (CellUnit.Celsius, _) => "°C",
        (CellUnit.Watts, Lang.Ru) => "Вт", (CellUnit.Watts, _) => "W",
        (CellUnit.Percent, _) => "%",
        (CellUnit.Seconds, Lang.Ru) => "с", (CellUnit.Seconds, _) => "s",
        (CellUnit.MSamples, Lang.Ru) => "млн сэмплов/с", (CellUnit.MSamples, _) => "M samples/s",
        (CellUnit.Bytes, Lang.Ru) => "ГБ", (CellUnit.Bytes, _) => "GB",
        _ => "",
    };

    /// <summary>Заголовок колонки: «Чтение, ГБ/с»; у счётчиков без единицы - только название.</summary>
    public static string Header(TableColumn c, Lang lang)
    {
        var u = UnitText(c.Unit, lang);
        return u.Length == 0 ? Strings.T(c.TitleKey, lang) : Strings.T(c.TitleKey, lang) + ", " + u;
    }

    /// <summary>Число в единицах колонки (байты/с -> ГБ/с и т.д.).</summary>
    public static double Scale(double v, CellUnit u) => u switch
    {
        CellUnit.GBps => v / 1e9,
        CellUnit.MBps => v / 1e6,
        CellUnit.Bytes => v / (1L << 30),
        _ => v,
    };

    /// <summary>Число ячейки: знаков после запятой меньше у больших чисел (3,52 · 35,2 · 352).</summary>
    public static string Format(double v, CellUnit u, Lang lang)
    {
        if (!double.IsFinite(v)) return Dash;
        var x = Scale(v, u);
        var a = Math.Abs(x);
        if (u is CellUnit.Points or CellUnit.Iops or CellUnit.Count && a >= 10000) return Units.Grouped(x, lang);
        var digits = u switch
        {
            CellUnit.Points or CellUnit.Count or CellUnit.Iops or CellUnit.Mhz or CellUnit.Watts or CellUnit.Gflops => 0,
            CellUnit.Celsius or CellUnit.Percent or CellUnit.Seconds => 1,
            CellUnit.Ms => a < 1 ? 3 : 2,
            CellUnit.Fps => a < 10 ? 1 : 0,
            _ => a < 10 ? 2 : a < 100 ? 1 : 0,
        };
        return Units.Number(x, digits, lang);
    }

    private static string Label(string label, Lang lang) => label.StartsWith('=') ? label[1..] : Strings.T(label, lang);

    private static string? Cell(IReadOnlyDictionary<string, double>? m, string? key, CellUnit u, Lang lang) =>
        key is null || m is null ? null : m.TryGetValue(key, out var v) && double.IsFinite(v) ? Format(v, u, lang) : null;

    /// <summary>Подпись метрики по таблицам: «Ночной город, 1080p среднее, кадр/с» (история, сравнение). Нет в таблицах - null.</summary>
    public static string? MetricLabel(string key, Lang lang)
    {
        foreach (var spec in All)
            foreach (var r in spec.Rows)
                for (var i = 0; i < r.Keys.Count; i++)
                    if (r.Keys[i] == key)
                        return spec.Columns.Count == 1 ? Label(r.Label, lang) + ", " + UnitText(spec.Columns[i].Unit, lang)
                            : Label(r.Label, lang) + " · " + Header(spec.Columns[i], lang);
        return null;
    }

    /// <summary>Число метрики в единицах её колонки (без единицы), null - метрики нет в таблицах.</summary>
    public static string? MetricValue(string key, double v, Lang lang)
    {
        foreach (var spec in All)
            foreach (var r in spec.Rows)
                for (var i = 0; i < r.Keys.Count; i++)
                    if (r.Keys[i] == key) return Format(v, spec.Columns[i].Unit, lang);
        return null;
    }

    /// <summary>Подпись прошлого прогона: «Прошлый прогон: 12.12.2026 14:30».</summary>
    public static string PrevCaption(DateTime when, Lang lang) =>
        Strings.F("Tbl.PrevRun", lang, when.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));

    /// <summary>
    /// Таблица по записи этого прогона <paramref name="current"/> и прошлой <paramref name="prev"/> (обе могут быть null).
    /// Метрики дополняются баллами (<see cref="Points.Derive"/>). Строки, где нет ни одного числа ни в одной записи,
    /// не показываются; нет ничего - null.
    /// </summary>
    public static ResultTable? Build(TableSpec spec, BenchRecord? current, BenchRecord? prev, Lang lang)
    {
        if (current is null && prev is null) return null;
        var cur = current is null ? null : WithDerived(spec, current.Metrics);
        var old = prev is null ? null : WithDerived(spec, prev.Metrics);
        var prevOnly = cur is null;
        var main = cur ?? old;
        var rows = new List<IReadOnlyList<TableCell>>();
        foreach (var r in spec.Rows)
        {
            var cells = new List<TableCell> { new(Label(r.Label, lang)) };
            var any = false;
            for (var i = 0; i < spec.Columns.Count; i++)
            {
                var key = i < r.Keys.Count ? r.Keys[i] : null;
                var u = spec.Columns[i].Unit;
                var text = Cell(main, key, u, lang);
                var p = prevOnly ? null : Cell(old, key, u, lang);
                any |= text is not null;
                // колонки без числа у этой строки (сумма у сцен) - пусто, а не прочерк «не замерено»
                cells.Add(new TableCell(text ?? (key is null ? "" : Dash), p));
            }
            if (any) rows.Add(cells);
        }
        if (rows.Count == 0) return null;
        var headers = new[] { Strings.T(spec.FirstColumnKey, lang) }.Concat(spec.Columns.Select(c => Header(c, lang))).ToList();
        var caption = prev is null ? null : PrevCaption(prev.When, lang);
        return new ResultTable(headers, rows, caption, prevOnly);
    }

    /// <summary>Метрики записи с баллами и суммами, которые таблицам нужны сверх <see cref="Points.Derive"/>.</summary>
    public static Dictionary<string, double> WithDerived(TableSpec spec, IReadOnlyDictionary<string, double> m)
    {
        var d = Points.Derive(m);
        double scenes = 0;
        var any = false;
        foreach (var s in Points.SceneWeights.Keys)
        {
            double sum = 0;
            var has = false;
            foreach (var (res, _, _) in Points.Resolutions)
                if (d.TryGetValue($"pts.{s}.{res}", out var p)) { sum += p; has = true; }
            if (has) { d[$"pts.scene.{s}"] = sum; scenes += sum; any = true; }
        }
        if (any) d["pts.gpu.scenes"] = scenes;
        if (d.TryGetValue("gpu.mem", out var gm)) d["gpu.mem.bps"] = gm * 1e9;
        return d;
    }
}
