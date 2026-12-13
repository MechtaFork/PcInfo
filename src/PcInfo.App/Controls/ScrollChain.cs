using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PcInfo.App.Controls;

/// <summary>
/// Колесо мыши в списке со своей прокруткой внутри прокручиваемой страницы: пока список может крутиться - крутится
/// он, упёрся в край - колесо уходит странице (ревью 30.10, В6: «колесо крутит то одну, то другую»). Список портов
/// остаётся виртуальным (450 строк без виртуализации раскладывались 2 секунды).
/// </summary>
public static class ScrollChain
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ScrollChain), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool v) => d.SetValue(IsEnabledProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement u) return;
        u.PreviewMouseWheel -= OnWheel;
        if (e.NewValue is true) u.PreviewMouseWheel += OnWheel;
    }

    /// <summary>Отдать колесо наружу: крутим вверх у верхнего края или вниз у нижнего (или крутить нечего).</summary>
    public static bool PassToParent(int delta, double offset, double scrollable) =>
        scrollable <= 0.5 || (delta > 0 && offset <= 0.5) || (delta < 0 && offset >= scrollable - 0.5);

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject d || e.Handled) return;
        var inner = Find<ScrollViewer>(d);
        if (inner is not null && !PassToParent(e.Delta, inner.VerticalOffset, inner.ScrollableHeight)) return;
        e.Handled = true;
        if (VisualTreeHelper.GetParent(d) is UIElement parent)
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Find<T>(c) is { } deeper) return deeper;
        }
        return null;
    }
}
