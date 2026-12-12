using System.Windows;
using System.Windows.Media;

namespace PcInfo.App.Controls;

/// <summary>
/// Слой эффектов темы (П-592, по образцу Paint Pro): снег и иней у «Зимней ночи», развёртка у «Терминала». Мышь проходит
/// насквозь (IsHitTestVisible = false), раскладку не трогает: своего размера у слоя нет, он рисует в OnRender.
/// Задний слой (снег, иней) лежит за карточками - в зимней теме они непрозрачные, снег виден только в просветах окна;
/// над заголовком, навигацией и шапкой страницы его нет (дыры), там текст стоит прямо на фоне окна.
/// Передний слой (развёртка - неподвижные строки) лежит поверх всего, кроме живых графиков: в них цвет линии - данные.
/// Бегущей полосы нет (Алексей 11.12: «волна идет сверху постоянно - все такие элементы вырезай»): движется только снег,
/// и только если в Windows включена анимация (SystemParameters.ClientAreaAnimation - аналог prefers-reduced-motion).
/// </summary>
public sealed class FxLayer : FrameworkElement
{
    private readonly List<FrameworkElement> _holes = new();
    private readonly Random _rng = new(7);
    private (double X, double Y, double R, double V, double Drift)[] _flakes = Array.Empty<(double, double, double, double, double)>();
    private string[] _fx = Array.Empty<string>();
    private bool _animating;
    private TimeSpan _last;
    private string _clipKey = "";

    /// <summary>Сколько хлопьев: столько же на любой площади окна, кадр остаётся дешёвым.</summary>
    public const int FlakeCount = 110;

    /// <summary>Сила инея и развёртки - те же числа, что в Paint Pro и tools/themes/export.mjs (FX): по ним выгрузка
    /// подтягивает цвет текста темы, их же учитывает закон читаемости.</summary>
    public static readonly Color FrostColor = Color.FromArgb(26, 220, 240, 255);
    public static readonly Color ScanLineColor = Color.FromArgb(36, 0, 0, 0);
    public static readonly Color FlakeColor = Color.FromArgb(205, 255, 255, 255);

    private static readonly string[] FrontFx = { "scan" };

    public FxLayer()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Collapsed;
        LayoutUpdated += (_, _) => UpdateClip();
        Unloaded += (_, _) => StopAnimation();
    }

    /// <summary>Передний слой (поверх всего) рисует только развёртку; задний (за карточками) - снег и иней.</summary>
    public bool Front { get; set; }

    /// <summary>Эффекты темы (snow, frost, scan), уже с учётом выключателя: пустой список - слоя нет.</summary>
    public void Set(IEnumerable<string> fx)
    {
        _fx = fx.Where(f => Front == FrontFx.Contains(f)).ToArray();
        Visibility = Active ? Visibility.Visible : Visibility.Collapsed;
        if (Has("snow") && _flakes.Length == 0) Seed();
        UpdateAnimation();
        _clipKey = "";
        UpdateClip();
        InvalidateVisual();
    }

    /// <summary>Над этим элементом эффектов нет.</summary>
    public void AddHole(FrameworkElement e) => _holes.Add(e);

    public bool Active => _fx.Length > 0;
    public bool Has(string fx) => _fx.Contains(fx);

    /// <summary>Идёт ли движение сейчас (для проверок): снег включён и в Windows разрешена анимация.</summary>
    public bool IsAnimating => _animating;

    /// <summary>Разрешена ли анимация в Windows (подменяется проверками).</summary>
    public static Func<bool> MotionAllowed { get; set; } = () => SystemParameters.ClientAreaAnimation;

    private void Seed() =>
        _flakes = Enumerable.Range(0, FlakeCount)
            .Select(_ => (_rng.NextDouble(), _rng.NextDouble(), 1 + _rng.NextDouble() * 1.6, 0.02 + _rng.NextDouble() * 0.04, (_rng.NextDouble() - 0.5) * 0.01))
            .ToArray();

    private void UpdateAnimation()
    {
        var want = Has("snow") && MotionAllowed();
        if (want == _animating) return;
        if (want) { _animating = true; CompositionTarget.Rendering += OnFrame; }
        else StopAnimation();
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>Сдвинуть снег на dt секунд (кадр анимации; проверки зовут напрямую).</summary>
    public void Step(double dt)
    {
        if (dt <= 0) return;
        for (var i = 0; i < _flakes.Length; i++)
        {
            var f = _flakes[i];
            f.Y += f.V * dt;
            f.X += f.Drift * dt;
            if (f.Y > 1) { f.Y -= 1; f.X = _rng.NextDouble(); }
            if (f.X < 0) f.X += 1; else if (f.X > 1) f.X -= 1;
            _flakes[i] = f;
        }
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        var dt = _last == TimeSpan.Zero ? 0 : Math.Min(0.05, (t - _last).TotalSeconds);
        _last = t;
        Step(dt);
    }

    /// <summary>Clip = весь слой минус прямоугольники дыр (чётно-нечётное правило).</summary>
    public void UpdateClip()
    {
        if (!Active || ActualWidth <= 0) return;
        var rects = HoleRects().ToList();
        var key = string.Join(";", rects.Select(r => r.ToString())) + "|" + ActualWidth + "x" + ActualHeight;
        if (key == _clipKey) return;
        _clipKey = key;
        var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
        g.Children.Add(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        foreach (var r in rects) g.Children.Add(new RectangleGeometry(r));
        g.Freeze();
        Clip = g;
    }

    /// <summary>Прямоугольники дыр в координатах слоя: свои дыры (задний слой) и живые графики (передний).</summary>
    public IEnumerable<Rect> HoleRects()
    {
        var all = Front ? LiveChart.Live.Concat(_holes) : _holes;
        foreach (var e in all)
        {
            if (e.ActualWidth <= 0 || !Shown(e) || !IsAncestorOf(e) && !SharesParent(e)) continue;
            Rect r;
            try { r = e.TransformToVisual(this).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); }
            catch (InvalidOperationException) { continue; }
            yield return r;
        }
    }

    // слой - соседний ребёнок корня окна, дыры - внутри того же корня
    private bool SharesParent(FrameworkElement e) => VisualTreeHelper.GetParent(this) is Visual p && e.IsDescendantOf(p);

    /// <summary>Виден ли элемент: окно в проверках не показывается, поэтому IsVisible не годится - смотрим Visibility предков.</summary>
    private static bool Shown(DependencyObject e)
    {
        for (var d = e; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is UIElement u && u.Visibility != Visibility.Visible) return false;
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Active) return;
        var w = ActualWidth;
        var h = ActualHeight;
        if (Has("frost"))
        {
            dc.DrawRectangle(new RadialGradientBrush(FrostColor, Colors.Transparent) { Center = new Point(0, 1), GradientOrigin = new Point(0, 1), RadiusX = 0.45, RadiusY = 0.5 }, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new RadialGradientBrush(FrostColor, Colors.Transparent) { Center = new Point(1, 1), GradientOrigin = new Point(1, 1), RadiusX = 0.4, RadiusY = 0.45 }, null, new Rect(0, 0, w, h));
        }
        if (Has("snow"))
        {
            var b = new SolidColorBrush(FlakeColor);
            b.Freeze();
            foreach (var f in _flakes) dc.DrawEllipse(b, null, new Point(f.X * w, f.Y * h), f.R, f.R);
        }
        if (Has("scan"))
        {
            var line = new SolidColorBrush(ScanLineColor);
            line.Freeze();
            for (double y = 0; y < h; y += 3) dc.DrawRectangle(line, null, new Rect(0, y, w, 1));
        }
    }
}
