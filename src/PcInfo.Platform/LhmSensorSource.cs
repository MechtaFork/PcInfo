using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using PcInfo.Core.Sensors;

namespace PcInfo.Platform;

/// <summary>
/// Датчики через LibreHardwareMonitorLib (MPL-2.0). Драйвер ядра библиотека НЕ ставит:
/// она пользуется драйвером PawnIO, только если он уже установлен (ключ Uninstall\PawnIO).
/// Без прав администратора и без драйвера часть датчиков молчит - это показывается
/// пометкой, а не ошибкой.
/// </summary>
public sealed class LhmSensorSource : ISensorSource
{
    private readonly Computer _computer;
    private readonly object _gate = new();
    private bool _disposed;

    public LhmSensorSource(bool isAdmin)
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            IsControllerEnabled = true,
            IsNetworkEnabled = false,
            IsPsuEnabled = false,
            IsBatteryEnabled = false,
        };
        string? error = null;
        var started = false;
        try
        {
            _computer.Open();
            started = true;
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
        }
        Status = new SensorStatus(started, error, PawnIoInstalled(), isAdmin);
    }

    public SensorStatus Status { get; }

    /// <summary>Установлен ли драйвер PawnIO (так проверяет и сама библиотека).</summary>
    public static bool PawnIoInstalled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (k is not null) return true;
            using var s = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return s is not null;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<SensorReading> Read()
    {
        var list = new List<SensorReading>();
        if (!Status.Started) return list;
        lock (_gate)
        {
            if (_disposed) return list;
            foreach (var hw in _computer.Hardware) Collect(hw, null, list);
        }
        return list;
    }

    private static void Collect(IHardware hw, IHardware? parent, List<SensorReading> list)
    {
        try { hw.Update(); }
        catch { return; }
        var top = parent ?? hw;
        var device = top.Name;
        var kind = Kind(top.HardwareType);
        foreach (var s in hw.Sensors)
        {
            var sk = Kind(s.SensorType);
            if (sk is null || SensorRules.IsThreshold(s.Name)) continue;   // пороги из паспорта диска - не показания
            double? v = s.Value is { } f && float.IsFinite(f) ? f : null;
            // Без прав библиотека отдаёт температуру 0 - это «нет данных», а не 0 °C.
            if (sk == SensorKind.Temperature && v <= 0) v = null;
            list.Add(new SensorReading(s.Identifier.ToString(), device, kind, parent is null ? s.Name : $"{hw.Name}: {s.Name}", sk.Value, v));
        }
        foreach (var sub in hw.SubHardware) Collect(sub, top, list);
    }

    public static DeviceKind Kind(HardwareType t) => t switch
    {
        HardwareType.Cpu => DeviceKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceKind.Gpu,
        HardwareType.Storage => DeviceKind.Storage,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => DeviceKind.Board,
        HardwareType.Memory => DeviceKind.Memory,
        _ => DeviceKind.Other,
    };

    public static SensorKind? Kind(SensorType t) => t switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Power => SensorKind.Power,
        _ => null,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _computer.Close(); }
            catch { /* закрытие библиотеки не должно ронять выход из программы */ }
        }
    }
}
