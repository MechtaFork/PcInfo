using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core.Demo;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-701 (Алексей 12.12: «обводка чипа "Все" обрезана»): кольцо фокуса чипа вынесено на 3 px наружу, а полоса вкладок
/// «Тестов» стояла вплотную к краю прокручиваемой области - левая и верхняя части кольца срезались окном прокрутки.
/// Закон на всё окно: у каждого элемента с кольцом фокуса (часть шаблона «F»), который сам виден целиком, кольцо тоже
/// целиком внутри видимой области каждого обрезающего предка (окно прокрутки, ClipToBounds, обрезка по месту раскладки,
/// край окна). Все страницы, все 10 тем, широкое и узкое окно.
/// </summary>
[Collection("wpf")]
public class FocusRingLaws
{
    private const double Tol = 0.5;

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            yield return d;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    private static Rect Bounds(FrameworkElement e, FrameworkElement root) =>
        e.TransformToAncestor(root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    /// <summary>Рамка кольца в координатах корня: место его родителя в шаблоне, раздвинутое на отрицательные поля.</summary>
    internal static Rect? RingRect(Control c, FrameworkElement root)
    {
        if (c.Template?.FindName("F", c) is not FrameworkElement f) return null;
        if (VisualTreeHelper.GetParent(f) is not FrameworkElement host) return null;
        var m = f.Margin;
        var r = Bounds(host, root);
        return new Rect(r.X + m.Left, r.Y + m.Top, Math.Max(0, r.Width - m.Left - m.Right), Math.Max(0, r.Height - m.Top - m.Bottom));
    }

    /// <summary>Видимые области всех обрезающих предков (в координатах корня), от ближнего к корню.</summary>
    internal static IEnumerable<(string Who, Rect Clip)> Clips(FrameworkElement e, FrameworkElement root)
    {
        for (var d = VisualTreeHelper.GetParent(e); d is not null && d != root; d = VisualTreeHelper.GetParent(d))
        {
            if (d is not FrameworkElement p) continue;
            var who = p.Name is { Length: > 0 } n ? $"{p.GetType().Name} {n}" : p.GetType().Name;
            if (p is ScrollContentPresenter || p.ClipToBounds)
                yield return (who, Bounds(p, root));
            if (p.Clip is { } g)
                yield return (who + " (Clip)", p.TransformToAncestor(root).TransformBounds(g.Bounds));
            if (LayoutInformation.GetLayoutClip(p) is { } lc && !lc.Bounds.IsEmpty)
                yield return (who + " (место)", p.TransformToAncestor(root).TransformBounds(lc.Bounds));
        }
        yield return ("окно", new Rect(0, 0, root.ActualWidth, root.ActualHeight));
    }

    private static bool Inside(Rect inner, Rect outer) =>
        inner.Left >= outer.Left - Tol && inner.Top >= outer.Top - Tol && inner.Right <= outer.Right + Tol && inner.Bottom <= outer.Bottom + Tol;

    /// <summary>Все нарушения в разложенном дереве: элемент виден целиком, а его кольцо - нет.</summary>
    internal static List<string> Problems(FrameworkElement root, string where)
    {
        var problems = new List<string>();
        foreach (var c in Tree(root).OfType<Control>())
        {
            if (c.ActualWidth <= 0 || !ViewChecks.Shown(c, root)) continue;
            if (RingRect(c, root) is not { } ring) continue;
            var own = Bounds(c, root);
            foreach (var (who, clip) in Clips(c, root))
            {
                if (!Inside(own, clip)) break; // сам элемент прокручен за край - его кольцо и не должно быть видно
                if (Inside(ring, clip)) continue;
                var text = c is ContentControl { Content: var o } ? o?.ToString() : c.Name;
                problems.Add($"{where}: кольцо фокуса «{text}» ({c.GetType().Name}) срезано краем {who}: кольцо {Fmt(ring)}, видно {Fmt(clip)}");
                break;
            }
        }
        return problems;
    }

    private static string Fmt(Rect r) => $"{r.Left:0.#},{r.Top:0.#}..{r.Right:0.#},{r.Bottom:0.#}";

    [Fact]
    public void Кольцо_фокуса_не_срезано_нигде_в_окне_во_всех_темах()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness(demoResults: true);
            var problems = new List<string>();
            var rings = 0;
            try
            {
                ui.Vm.Folders.Now = () => DemoShellBags.T0.ToLocalTime().AddHours(1);
                ui.Vm.Folders.Load();
                ui.Vm.Tasks.Refresh();
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var page in Enum.GetValues<AppPage>())
                        foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                        {
                            ui.Render(page, w, h);
                            rings += Tree(ui.Root).OfType<Control>().Count(c => c.ActualWidth > 0 && ViewChecks.Shown(c, ui.Root) && RingRect(c, ui.Root) is not null);
                            problems.AddRange(Problems(ui.Root, $"{page}-{theme}-{w}x{h}"));
                        }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(rings > 100, $"закон не нашёл колец фокуса ({rings}) - шаблоны переименовали часть «F»?");
            Assert.True(problems.Count == 0, $"{problems.Count} срезанных колец:\n" + string.Join("\n", problems.Distinct().Take(40)));
        });
    }

    /// <summary>Сам закон ловит срез: чип вплотную к краю окна прокрутки с кольцом на 3 px наружу.</summary>
    [Fact]
    public void Закон_ловит_кольцо_у_края_окна_прокрутки()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var chipStyle = (Style)Application.Current.FindResource("Chip");
                var chip = new RadioButton { Style = chipStyle, Content = "Все", Margin = new Thickness(0) };
                var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { chip } } };
                var root = new Grid { Width = 300, Height = 200, Children = { new Border { Margin = new Thickness(20), Child = scroll } } };
                root.Measure(new Size(300, 200));
                root.Arrange(new Rect(0, 0, 300, 200));
                root.UpdateLayout();
                var bad = Problems(root, "проба");
                Assert.Single(bad);
                Assert.Contains("ScrollContentPresenter", bad[0]);
                // тот же чип с местом под кольцо - чисто
                chip.Margin = new Thickness(3);
                root.UpdateLayout();
                Assert.Empty(Problems(root, "проба"));
            }
            finally { ui.Close(); }
        });
    }
}
