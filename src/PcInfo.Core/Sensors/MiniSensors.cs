using System.Globalization;
using PcInfo.Core.Settings;

namespace PcInfo.Core.Sensors;

/// <summary>Строка мини-окна датчиков: подпись, значение с единицей, горячо ли (не ниже порога устройства).</summary>
public sealed record MiniRow(string Key, string Label, string Value, bool Hot);

/// <summary>
/// П-611, ответ Алексея на В-23 (12.12, «Вариант 2»): мини-окно датчиков поверх игр по кнопке, без FPS. В нём только то,
/// что смотрят во время игры: температура и загрузка процессора и видеокарты, самый горячий накопитель. Пороги-паспорта
/// NVMe (SensorRules.IsThreshold) и молчащие/нечисловые датчики не берутся; нет датчика - нет строки.
/// </summary>
public static class MiniSensors
{
    public static readonly string[] Order = { "cpu.temp", "cpu.load", "gpu.temp", "gpu.load", "disk.temp" };

    public static IReadOnlyList<MiniRow> Pick(IEnumerable<SensorReading> readings, Thresholds limits, Lang lang)
    {
        var ok = readings.Where(r => r.Value is double v && double.IsFinite(v) && !SensorRules.IsThreshold(r.Name)).ToList();
        double? Max(DeviceKind d, SensorKind k) =>
            ok.Where(r => r.DeviceKind == d && r.Kind == k).Select(r => r.Value!.Value).DefaultIfEmpty(double.NaN).Max() is var m && double.IsFinite(m) ? m : null;
        // загрузка процессора - «Total», если есть, иначе средняя по ядрам (максимум одного ядра - не загрузка процессора)
        double? CpuLoad()
        {
            var cpu = ok.Where(r => r.DeviceKind == DeviceKind.Cpu && r.Kind == SensorKind.Load).ToList();
            if (cpu.Count == 0) return null;
            var total = cpu.FirstOrDefault(r => r.Name.Contains("total", StringComparison.OrdinalIgnoreCase));
            return total?.Value ?? cpu.Average(r => r.Value!.Value);
        }
        var rows = new List<MiniRow>();
        void Temp(string key, double? v, double limit)
        {
            if (v is double t) rows.Add(new MiniRow(key, Strings.T("Mini." + key, lang), t.ToString("0", CultureInfo.InvariantCulture) + " °C", t >= limit));
        }
        void Load(string key, double? v)
        {
            if (v is double x) rows.Add(new MiniRow(key, Strings.T("Mini." + key, lang), Math.Clamp(x, 0, 100).ToString("0", CultureInfo.InvariantCulture) + " %", false));
        }
        Temp("cpu.temp", Max(DeviceKind.Cpu, SensorKind.Temperature), limits.Cpu);
        Load("cpu.load", CpuLoad());
        Temp("gpu.temp", Max(DeviceKind.Gpu, SensorKind.Temperature), limits.Gpu);
        Load("gpu.load", Max(DeviceKind.Gpu, SensorKind.Load));
        Temp("disk.temp", Max(DeviceKind.Storage, SensorKind.Temperature), limits.Storage);
        return rows;
    }
}
