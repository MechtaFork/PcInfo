using System.Globalization;
using System.Windows;
using System.Windows.Input;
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
    public static readonly DependencyProperty KindProperty = Reg(nameof(Kind), typeof(SensorKind), SensorKind.Other);
    public static readonly DependencyProperty PickableProperty = Reg(nameof(Pickable), typeof(bool), false);
    public static readonly DependencyProperty PickTProperty = Reg(nameof(PickT), typeof(double), double.NaN);
    public static readonly DependencyProperty WallNowProperty = Reg(nameof(WallNow), typeof(DateTime), DateTime.MinValue);
    public static readonly DependencyProperty PickBackgroundProperty = Reg(nameof(PickBackground), typeof(Brush), null);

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
    /// <summary>Что за величина (для подписи значения выбранной точки).</summary>
    public SensorKind Kind { get => (SensorKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Щелчок по графику выбирает точку: время ЧЧ:ММ:СС и значение (Алексей 25.10).</summary>
    public bool Pickable { get => (bool)GetValue(PickableProperty); set => SetValue(PickableProperty, value); }
    /// <summary>Время выбранной точки на оси графика (NaN - не выбрана).</summary>
    public double PickT { get => (double)GetValue(PickTProperty); set => SetValue(PickTProperty, value); }
    /// <summary>Часы в момент <see cref="Now"/> (по ним - время точки).</summary>
    public DateTime WallNow { get => (DateTime)GetValue(WallNowProperty); set => SetValue(WallNowProperty, value); }
    public Brush? PickBackground { get => (Brush?)GetValue(PickBackgroundProperty); set => SetValue(PickBackgroundProperty, value); }

    /// <summary>Подпись выбранной точки, как она нарисована («14:03:27 · 52 °C»); не выбрана - null.</summary>
    public string? PickedLabel { get; private set; }

    private static readonly List<WeakReference<LiveChart>> All = new();

    /// <summary>
    /// Графики в деревьях элементов сейчас: над ними нет развёртки терминала (FxLayer) - цвет линии здесь данные.
    /// Слабые ссылки: закрытое окно не держит свои графики (закон «20 окон без роста памяти»).
    /// </summary>
    public static IEnumerable<LiveChart> Live
    {
        get
        {
            lock (All)
            {
                All.RemoveAll(w => !w.TryGetTarget(out var c) || VisualTreeHelper.GetParent(c) is null);
                return All.Select(w => w.TryGetTarget(out var c) ? c : null).OfType<LiveChart>().ToList();
            }
        }
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        lock (All)
            if (VisualTreeHelper.GetParent(this) is not null && !All.Any(w => w.TryGetTarget(out var c) && c == this))
                All.Add(new WeakReference<LiveChart>(this));
    }

    public LiveChart()
    {
        MouseLeftButtonDown += (_, e) =>
        {
            if (!Pickable) return;
            PickAt(e.GetPosition(this).X);
            e.Handled = true;
        };
        MouseRightButtonDown += (_, _) => PickT = double.NaN;
    }

    /// <summary>Выбрать точку под координатой x (щелчок; законы зовут напрямую).</summary>
    public void PickAt(double x)
    {
        var w = ActualWidth;
        var win = Window > 0 ? Window : 300;
        if (w < 4 || !double.IsFinite(x)) return;
        var t = Now - win + Math.Clamp(x, 0, w) / w * win;
        var i = ChartPick.Nearest(Points, t);
        PickT = i < 0 ? double.NaN : Points![i].T;
        Cursor = Cursors.Hand;
    }

    /// <summary>Подпись левого края оси: «-5 мин», «-60 с».</summary>
    public static string WindowLabel(double window, PcInfo.Core.Lang lang)
    {
        var ru = lang == PcInfo.Core.Lang.Ru;
        return window >= 120
            ? "-" + Math.Round(window / 60).ToString(CultureInfo.InvariantCulture) + (ru ? " мин" : " min")
            : "-" + Math.Round(window).ToString(CultureInfo.InvariantCulture) + (ru ? " с" : " s");
    }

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
        PickedLabel = null;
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
                new Typeface((FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, lb, dpi);
            var u = string.IsNullOrEmpty(Unit) ? "" : " " + Unit;
            dc.DrawText(T(Math.Round(hi).ToString(CultureInfo.InvariantCulture) + u), new Point(4, 2));
            dc.DrawText(T(Math.Round(lo).ToString(CultureInfo.InvariantCulture) + u), new Point(4, plotH - 19));
            var left = T(WindowLabel(win, PcInfo.App.Services.Loc.Instance.Lang));
            dc.DrawText(left, new Point(0, plotH + 2));
            var right = T(PcInfo.App.Services.Loc.Instance.Lang == PcInfo.Core.Lang.Ru ? "сейчас" : "now");
            dc.DrawText(right, new Point(w - right.Width, plotH + 2));

            // Выбранная точка: вертикальная линия, кружок и подпись «время · значение» (Алексей 25.10).
            var pi = double.IsFinite(PickT) ? ChartPick.Nearest(pts, PickT) : -1;
            if (pi >= 0 && Math.Abs(pts[pi].T - PickT) < 1e-6 && pts[pi].T >= start)
            {
                var p = pts[pi];
                var px = Math.Clamp(X(p.T), 0, w);
                var py = Math.Clamp(Y(p.Value), 0, plotH);
                var guide = new Pen(lb, 1) { DashStyle = DashStyles.Dash };
                guide.Freeze();
                dc.DrawLine(guide, new Point(px, 0), new Point(px, plotH));
                dc.DrawEllipse(Stroke, new Pen(lb, 1.5), new Point(px, py), 4.5, 4.5);
                var wall = WallNow == DateTime.MinValue ? DateTime.Now : WallNow;
                PickedLabel = ChartPick.Label(p, Now, wall, PcInfo.App.ViewModels.SensorsViewModel.Format(p.Value, Kind));
                var text = new FormattedText(PickedLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface((FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 13,
                    (Brush)GetValue(System.Windows.Documents.TextElement.ForegroundProperty) ?? lb, dpi);
                var bx = Math.Clamp(px + 8, 0, Math.Max(0, w - text.Width - 12));
                if (px + 8 + text.Width + 12 > w) bx = Math.Max(0, px - 8 - text.Width - 12);
                var box = new Rect(bx, 22, text.Width + 12, text.Height + 6);
                dc.DrawRoundedRectangle(PickBackground ?? Brushes.White, new Pen(lb, 1), box, 6, 6);
                dc.DrawText(text, new Point(box.X + 6, box.Y + 3));
            }
        }
    }
}
