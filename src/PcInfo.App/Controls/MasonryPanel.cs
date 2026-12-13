using System.Windows;
using System.Windows.Controls;

namespace PcInfo.App.Controls;

/// <summary>
/// Карточки в колонки «кирпичами»: каждая следующая - в самую короткую колонку. Число
/// колонок - от ширины (<see cref="ColumnWidth"/> - наименьшая ширина колонки), поэтому
/// в узком окне карточки встают в одну колонку и не обрезаются.
/// </summary>
public sealed class MasonryPanel : Panel
{
    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.Register(
        nameof(ColumnWidth), typeof(double), typeof(MasonryPanel),
        new FrameworkPropertyMetadata(440.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(MasonryPanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(MasonryPanel),
        new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ColumnWidth { get => (double)GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    /// <summary>Число колонок для ширины: сколько влезает колонок не уже ColumnWidth, от 1 до MaxColumns.</summary>
    public static int ColumnsFor(double width, double columnWidth, double gap, int max)
    {
        if (!double.IsFinite(width) || width <= 0 || columnWidth <= 0) return 1;
        var n = (int)Math.Floor((width + gap) / (columnWidth + gap));
        return Math.Clamp(n, 1, Math.Max(1, max));
    }

    private int _columns = 1;
    private double _colWidth;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? ColumnWidth : available.Width;
        _columns = ColumnsFor(width, ColumnWidth, Gap, MaxColumns);
        _colWidth = Math.Max(0, (width - Gap * (_columns - 1)) / _columns);
        var heights = new double[_columns];
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(_colWidth, double.PositiveInfinity));
            var c = Array.IndexOf(heights, heights.Min());
            heights[c] += child.DesiredSize.Height + Gap;
        }
        var h = heights.Length == 0 ? 0 : Math.Max(0, heights.Max() - Gap);
        return new Size(width, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var heights = new double[_columns];
        foreach (UIElement child in InternalChildren)
        {
            var c = Array.IndexOf(heights, heights.Min());
            child.Arrange(new Rect(c * (_colWidth + Gap), heights[c], _colWidth, child.DesiredSize.Height));
            heights[c] += child.DesiredSize.Height + Gap;
        }
        return finalSize;
    }
}
