namespace PcInfo.Core.Sources;

/// <summary>Запросы WMI/CIM. Настоящий - в PcInfo.Platform, в тестах - поддельный из fixtures.</summary>
public interface IWmiSource
{
    /// <summary>Все экземпляры класса <paramref name="className"/> в пространстве <paramref name="ns"/>.</summary>
    WmiResult Query(string ns, string className);
}

/// <summary>Видеоадаптер так, как его отдаёт DXGI (там честная VRAM, у WMI она обрезана 4 ГБ).</summary>
public sealed record DxgiAdapter(string Description, uint VendorId, uint DeviceId, long DedicatedVideoMemory,
    long SharedSystemMemory, bool IsSoftware);

public interface IGpuAdapterSource
{
    IReadOnlyList<DxgiAdapter> Adapters();
}

/// <summary>Чтение HKLM. Нет ключа или значения - null / пустой список.</summary>
public interface IRegistrySource
{
    object? GetValue(string path, string name);
    IReadOnlyList<string> SubKeys(string path);
}

/// <summary>Текущий режим одного экрана (EnumDisplaySettings).</summary>
public sealed record DisplayMode(string DeviceName, string? MonitorId, int Width, int Height, int RefreshHz, bool Primary);

public interface IDisplayModeSource
{
    IReadOnlyList<DisplayMode> Current();
}

public interface IPrivilegeSource
{
    bool IsAdministrator { get; }
}

/// <summary>Всё, из чего собирается блок «Железо».</summary>
public sealed record HardwareSources(IWmiSource Wmi, IGpuAdapterSource Dxgi, IRegistrySource Registry,
    IDisplayModeSource Displays, IPrivilegeSource Privilege);

/// <summary>Пространства имён WMI, с которыми работает программа.</summary>
public static class WmiNs
{
    public const string Cimv2 = @"root\cimv2";
    public const string Wmi = @"root\wmi";
    public const string Storage = @"root\Microsoft\Windows\Storage";
}
