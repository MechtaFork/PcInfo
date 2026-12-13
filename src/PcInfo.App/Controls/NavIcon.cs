using System.Windows;

namespace PcInfo.App.Controls;

/// <summary>Значок пункта навигации (Segoe Fluent Icons), задание 79: «иконки одного набора и размера».</summary>
public static class NavIcon
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(NavIcon), new PropertyMetadata(null));

    public static string? GetGlyph(DependencyObject d) => (string?)d.GetValue(GlyphProperty);

    public static void SetGlyph(DependencyObject d, string? value) => d.SetValue(GlyphProperty, value);
}
