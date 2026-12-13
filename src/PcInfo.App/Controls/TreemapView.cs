using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PcInfo.Core.DiskUsage;

namespace PcInfo.App.Controls;

/// <summary>
/// Карта-плитки (этап 11): площадь - размер, цвет - тип файла (видео, картинки, звук, ...), у папок - рамка. Рисуется
/// одним DrawingVisual и перерисовывается только при смене корня или размера; наведение - подпись, щелчок - выбор,
/// двойной щелчок по папке - открыть её на карте.
/// </summary>
public sealed class TreemapView : FrameworkElement
{
    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(nameof(Root), typeof(DirNode), typeof(TreemapView),
        new FrameworkPropertyMetadata(null, (d, _) => ((TreemapView)d).Relayout()));

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(DirNode), typeof(TreemapView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((TreemapView)d).InvalidateVisual()));

    /// <summary>Цвета категорий: одни во всех темах (на карте нет текста, различимы на тёмном и светлом).</summary>
    public static readonly IReadOnlyDictionary<string, Color> CategoryColors = new Dictionary<string, Color>
    {
        ["video"] = Color.FromRgb(0xE1, 0x57, 0x59), ["image"] = Color.FromRgb(0x59, 0xA1, 0x4F), ["audio"] = Color.FromRgb(0xB0, 0x7A, 0xA1),
        ["doc"] = Color.FromRgb(0x4E, 0x79, 0xA7), ["archive"] = Color.FromRgb(0xF2, 0x8E, 0x2B), ["program"] = Color.FromRgb(0xED, 0xC9, 0x48),
        ["code"] = Color.FromRgb(0x76, 0xB7, 0xB2), ["data"] = Color.FromRgb(0x9C, 0x75, 0x5F), ["other"] = Color.FromRgb(0x8C, 0x8C, 0x8C),
    };

    private static readonly Dictionary<string, Brush> Fills = CategoryColors.ToDictionary(kv => kv.Key, kv => Cushion(kv.Value));
    private static readonly Pen DirPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x12, 0x14)), 1));
    private static readonly Pen FilePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)), 0.5));
    private static readonly Pen SelPen = Freeze(new Pen(Brushes.White, 2.5));
    private static readonly Pen SelPenDark = Freeze(new Pen(Brushes.Black, 4.5));

    private List<Tile> _tiles = new();
    private Size _laidOut;
    private DrawingVisual? _cache;

    public DirNode? Root { get => (DirNode?)GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public DirNode? Selected { get => (DirNode?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>Наведение на плитку (null - ушли с карты).</summary>
    public event Action<DirNode?>? Hovered;

    /// <summary>Двойной щелчок по плитке.</summary>
    public event Action<DirNode>? Opened;

    public IReadOnlyList<Tile> Tiles => _tiles;

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    // объём «подушкой» как в WinDirStat: светлее к верхнему левому углу
    private static Brush Cushion(Color c)
    {
        var light = Color.FromRgb((byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40));
        var dark = Color.FromRgb((byte)(c.R * 0.72), (byte)(c.G * 0.72), (byte)(c.B * 0.72));
        return Freeze(new LinearGradientBrush(light, dark, new Point(0, 0), new Point(1, 1)));
    }

    public static Brush FillOf(string category) => Fills.TryGetValue(category, out var b) ? b : Fills["other"];

    private void Relayout()
    {
        _laidOut = default;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height);

    private void EnsureLayout()
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (size == _laidOut && _cache is not null) return;
        _laidOut = size;
        _tiles = Root is { } r && size.Width > 2 && size.Height > 2 ? Treemap.Layout(r, new TRect(0, 0, size.Width, size.Height), 14, 16) : new List<Tile>();
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
            foreach (var t in _tiles)
            {
                var rect = new Rect(t.Rect.X, t.Rect.Y, t.Rect.W, t.Rect.H);
                if (!t.Node.IsDir) dc.DrawRectangle(FillOf(ExtStats.Category(t.Node.Ext)), t.Rect.Area > 30 ? FilePen : null, rect);
                else if (t.Node.Children.Count == 0 || t.Node.Denied) dc.DrawRectangle(FillOf("other"), FilePen, rect);
                else if (t.Depth > 0 && t.Rect.Area > 30) dc.DrawRectangle(null, DirPen, rect);
            }
        _cache = v;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // попадание мыши везде
        EnsureLayout();
        if (_cache?.Drawing is { } d) dc.DrawDrawing(d);
        if (Selected is { } s && _tiles.FirstOrDefault(t => t.Node == s) is { Node: not null } sel)
        {
            var r = new Rect(sel.Rect.X + 1, sel.Rect.Y + 1, Math.Max(1, sel.Rect.W - 2), Math.Max(1, sel.Rect.H - 2));
            dc.DrawRectangle(null, SelPenDark, r);
            dc.DrawRectangle(null, SelPen, r);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Relayout();
    }

    public DirNode? NodeAt(Point p) => Treemap.Hit(_tiles, p.X, p.Y)?.Node;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Hovered?.Invoke(NodeAt(e.GetPosition(this)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hovered?.Invoke(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (NodeAt(e.GetPosition(this)) is not { } n) return;
        if (e.ClickCount >= 2) Opened?.Invoke(n.IsDir ? n : n.Parent ?? n);
        else Selected = n;
        e.Handled = true;
    }
}
