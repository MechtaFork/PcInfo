using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PcInfo.Core.Sensors;

namespace PcInfo.App.Controls;

/// <summary>
/// Живой график последних минут: ломаная с заливкой. Рисуется в OnRender одной
/// замороженной геометрией - сотня строк с такими графиками не тормозит окно, а
/// новые точки только перерисовывают элемент, не создавая новых.
/// </summary>
public sealed class LiveChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = Reg(nameof(Points), typeof(IReadOnlyList<SensorPoint>), null);
    public static readonly DependencyProperty NowProperty = Reg(nameof(Now), typeof(double), 0.0);
    public static readonly DependencyProperty WindowProperty = Reg(nameof(Window), typeof(double), 300.0);
    public static readonly DependencyProperty StrokeProperty = Reg(nameof(Stroke), typeof(Brush), Brushes.SteelBlue);
    public static readonly DependencyProperty GridBrushProperty = Reg(nameof(GridBrush), typeof(Brush), null);
    public static readonly DependencyProperty LabelBrushProperty = Reg(nameof(LabelBrush), typeof(Brush), null);
    public static readonly DependencyProperty ShowLabelsProperty = Reg(nameof(ShowLabels), typeof(bool), false);
    public static readonly DependencyProperty UnitProperty = Reg(nameof(Unit), typeof(string), "");

    private static DependencyProperty Reg(string name, Type type, object? def) =>
        DependencyProperty.Register(name, type, typeof(LiveChart), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<SensorPoint>? Points { get => (IReadOnlyList<SensorPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public double Now { get => (double)GetValue(NowProperty); set => SetValue(NowProperty, value); }
    public double Window { get => (double)GetValue(WindowProperty); set => SetValue(WindowProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush? LabelBrush { get => (Brush?)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public bool ShowLabels { get => (bool)GetValue(ShowLabelsProperty); set => SetValue(ShowLabelsProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    /// <summary>Пределы оси: по точкам, с запасом, не уже <paramref name="minSpan"/>. Пусто - (0, 1).</summary>
    public static (double Lo, double Hi) Bounds(IReadOnlyList<SensorPoint>? pts, double minSpan = 5)
    {
        if (pts is null || pts.Count == 0) return (0, 1);
        var lo = double.PositiveInfinity;
        var hi = double.NegativeInfinity;
        foreach (var p in pts)
        {
            if (!double.IsFinite(p.Value)) continue;
            lo = Math.Min(lo, p.Value);
            hi = Math.Max(hi, p.Value);
        }
        if (!double.IsFinite(lo)) return (0, 1);
        var nonNegative = lo >= 0;
        var span = Math.Max(hi - lo, minSpan);
        var mid = (hi + lo) / 2;
        lo = mid - span * 0.6;
        hi = mid + span * 0.6;
        // Температура и нагрузка не бывают меньше нуля - ось не уходит в минус.
        if (nonNegative && lo < 0)
        {
            hi -= lo;
            lo = 0;
        }
        return (lo, hi);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 4 || h < 4) return;
        var labelsLeft = ShowLabels ? 0.0 : 0.0;
        var bottom = ShowLabels ? 20.0 : 0.0;
        var plotH = Math.Max(1, h - bottom);

        if (GridBrush is { } g)
        {
            var pen = new Pen(g, 1);
            pen.Freeze();
            dc.DrawLine(pen, new Point(0, plotH - 0.5), new Point(w, plotH - 0.5));
            if (ShowLabels)
            {
                dc.DrawLine(pen, new Point(0, 0.5), new Point(w, 0.5));
                dc.DrawLine(pen, new Point(0, plotH / 2), new Point(w, plotH / 2));
            }
        }

        var pts = Points;
        if (pts is null || pts.Count == 0) return;
        var (lo, hi) = Bounds(pts);
        var win = Window > 0 ? Window : 300;
        var start = Now - win;
        double X(double t) => labelsLeft + (t - start) / win * (w - labelsLeft);
        double Y(double v) => plotH - (v - lo) / (hi - lo) * plotH;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var c = line.Open())
        using (var a = area.Open())
        {
            var first = true;
            Point last = default;
            foreach (var p in pts)
            {
                if (!double.IsFinite(p.Value)) continue;
                var pt = new Point(Math.Clamp(X(p.T), 0, w), Math.Clamp(Y(p.Value), 0, plotH));
                if (first)
                {
                    c.BeginFigure(pt, false, false);
                    a.BeginFigure(new Point(pt.X, plotH), true, true);
                    a.LineTo(pt, false, false);
                    first = false;
                }
                else
                {
                    c.LineTo(pt, true, true);
                    a.LineTo(pt, false, false);
                }
                last = pt;
            }
            if (!first) a.LineTo(new Point(last.X, plotH), false, false);
        }
        line.Freeze();
        area.Freeze();

        var fill = Stroke.CloneCurrentValue();
        fill.Opacity = 0.18;
        fill.Freeze();
        dc.DrawGeometry(fill, null, area);
        var stroke = new Pen(Stroke, ShowLabels ? 2 : 1.5) { LineJoin = PenLineJoin.Round };
        stroke.Freeze();
        dc.DrawGeometry(null, stroke, line);

        if (ShowLabels && LabelBrush is { } lb)
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            FormattedText T(string s) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 13, lb, dpi);
            var u = string.IsNullOrEmpty(Unit) ? "" : " " + Unit;
            dc.DrawText(T(Math.Round(hi).ToString(CultureInfo.InvariantCulture) + u), new Point(4, 2));
            dc.DrawText(T(Math.Round(lo).ToString(CultureInfo.InvariantCulture) + u), new Point(4, plotH - 19));
            var left = T(PcInfo.App.Services.Loc.Instance.Lang == PcInfo.Core.Lang.Ru ? "-5 мин" : "-5 min");
            dc.DrawText(left, new Point(0, plotH + 2));
            var right = T(PcInfo.App.Services.Loc.Instance.Lang == PcInfo.Core.Lang.Ru ? "сейчас" : "now");
            dc.DrawText(right, new Point(w - right.Width, plotH + 2));
        }
    }
}
