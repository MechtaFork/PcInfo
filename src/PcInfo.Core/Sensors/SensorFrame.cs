namespace PcInfo.Core.Sensors;

/// <summary>
/// Кадр показаний «как отдала библиотека» -> кадр для окна. Вынесено из LhmSensorSource, чтобы законы
/// проверяли правила на поддельных ответах, а не только на том ПК, где их гоняют (ревью 30.10, В11).
/// </summary>
public static class SensorFrame
{
    /// <summary>Код показания частоты процессора, взятого у Windows (когда библиотека без прав молчит).</summary>
    public const string WindowsCpuClockId = "/windows/cpu/clock";

    /// <summary>Имя этого показания (подпись строки датчика).</summary>
    public const string WindowsCpuClockName = "CPU Clock (Windows)";

    /// <summary>
    /// Правила кадра:
    /// - пороги из паспорта диска («Warning Temperature») - не показания, их нет;
    /// - NaN и бесконечность - «нет данных»; температура 0 и ниже - «нет данных» всегда, а частота и мощность 0 -
    ///   «нет данных» без прав администратора (библиотека так молчит: «0 МГц», «0 Вт» выглядели настоящими, А2);
    /// - коды в кадре уникальны: у LHM 0.9.6 «GPU Bus» и «GPU Memory» приходят с одним кодом и сливались (Б2) -
    ///   повтор получает хвост «~2», «~3» по порядку, а порядок у библиотеки постоянный;
    /// - имена у одного устройства и типа различимы: шесть «D3D Copy» становятся «D3D Copy 1..6» (В4);
    /// - без прав частоты процессора нет - берётся у Windows (счётчик «% Processor Performance» × базовая частота).
    /// </summary>
    public static IReadOnlyList<SensorReading> Normalize(IEnumerable<SensorReading?> raw, bool isAdmin, double? windowsCpuMhz = null)
    {
        var list = new List<SensorReading>();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in raw)
        {
            if (r is null || string.IsNullOrEmpty(r.Id) || SensorRules.IsThreshold(r.Name)) continue;
            var v = IsNoData(r.Kind, r.Value, isAdmin) ? null : r.Value;
            var n = ids.GetValueOrDefault(r.Id) + 1;
            ids[r.Id] = n;
            list.Add(r with { Value = v, Id = n == 1 ? r.Id : r.Id + "~" + n });
        }
        // Коды с хвостом могли совпасть с настоящими кодами («x~2» уже был) - добиваем до уникальности.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var id = list[i].Id;
            for (var k = 2; !seen.Add(id); k++) id = list[i].Id + "~" + k;
            if (!ReferenceEquals(id, list[i].Id)) list[i] = list[i] with { Id = id };
        }

        // Одинаковые имена у одного устройства и типа - с номером по порядку.
        foreach (var g in list.Select((x, i) => (x, i)).GroupBy(p => (p.x.Device, p.x.Kind, p.x.Name)).Where(g => g.Count() > 1).ToList())
        {
            var k = 0;
            foreach (var (x, i) in g) list[i] = x with { Name = $"{x.Name} {++k}" };
        }
        // Номер мог совпасть с настоящим именем («Core 1» и два «Core») - тогда хвост ещё и кодом.
        foreach (var g in list.Select((x, i) => (x, i)).GroupBy(p => (p.x.Device, p.x.Kind, p.x.Name)).Where(g => g.Count() > 1).ToList())
            foreach (var (x, i) in g.Skip(1)) list[i] = x with { Name = $"{x.Name} ({x.Id})" };

        var cpuHasClock = list.Any(x => x.DeviceKind == DeviceKind.Cpu && x.Kind == SensorKind.Clock && x.Value is not null);
        if (!cpuHasClock && windowsCpuMhz is { } mhz && double.IsFinite(mhz) && mhz > 0 && !seen.Contains(WindowsCpuClockId))
        {
            var device = list.FirstOrDefault(x => x.DeviceKind == DeviceKind.Cpu)?.Device ?? "CPU";
            list.Add(new SensorReading(WindowsCpuClockId, device, DeviceKind.Cpu, WindowsCpuClockName, SensorKind.Clock, mhz));
        }
        return list;
    }

    /// <summary>Значение - не число, а «нет данных».</summary>
    public static bool IsNoData(SensorKind kind, double? value, bool isAdmin)
    {
        if (value is not { } v || !double.IsFinite(v)) return true;
        if (v > 0) return false;
        return kind switch
        {
            SensorKind.Temperature => true,
            SensorKind.Clock or SensorKind.Power => !isAdmin,
            _ => false,
        };
    }
}
