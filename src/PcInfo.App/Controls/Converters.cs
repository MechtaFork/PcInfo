using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PcInfo.App.Controls;

/// <summary>null или пустая строка - Collapsed, иначе Visible.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    /// <summary>Наоборот: видно, когда значения нет.</summary>
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is null || value is string { Length: 0 }) ^ Invert ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Число - в ширину колонки сетки (отступ строки дерева).</summary>
public sealed class ToGridLengthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new GridLength(value is double d && double.IsFinite(d) && d >= 0 ? d : 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Заголовок группы датчиков: тип устройства и модель («Накопитель · AGI1T0G43AI818»). Привязки: DeviceKind, Device,
/// Loc.Lang - при смене языка заголовок перестраивается сам (Алексей 25.10: «подписывать, что за комплектующие»).
/// </summary>
public sealed class DeviceTitleConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var device = values.Length > 1 ? values[1] as string ?? "" : "";
        if (values.Length < 3 || values[0] is not PcInfo.Core.Sensors.DeviceKind kind || values[2] is not PcInfo.Core.Lang lang) return device;
        var label = PcInfo.Core.Strings.T(PcInfo.Core.Sensors.SensorRules.DeviceKey(kind), lang);
        return device.Length == 0 ? label : $"{label} · {device}";
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Логическое «не» (кнопка недоступна, пока идёт тест).</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}
