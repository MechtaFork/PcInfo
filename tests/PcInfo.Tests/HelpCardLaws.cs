using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-702 (Алексей 12.12: «как пользоваться сообщение пусть в рамочке будет»): справка - карточка с заметной рамкой
/// (раньше фон и рамка совпадали с карточками страницы под ней - справка сливалась со страницей), текст страницы - в своей
/// рамке, клавиши - таблицей «клавиши | что делают». Во всех 10 темах, широкое и узкое окно.
/// </summary>
[Collection("wpf")]
public class HelpCardLaws
{
    private static Color Px(BitmapSource bmp, double x, double y)
    {
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect((int)Math.Clamp(x, 0, bmp.PixelWidth - 1), (int)Math.Clamp(y, 0, bmp.PixelHeight - 1), 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    /// <summary>Сильнейший контраст линии рамки (1-2 px от края внутрь) к фону на <paramref name="inside"/> px глубже.</summary>
    private static double Edge(BitmapSource bmp, Rect r, double inside)
    {
        var y = r.Top + r.Height / 2;
        var bg = Px(bmp, r.Left + inside, y);
        return new[] { 0.0, 1.0 }.Max(dx => ViewChecks.Contrast(Px(bmp, r.Left + dx, y), bg));
    }

    [Fact]
    public void Справка_карточкой_в_рамке_текст_в_своей_рамке_во_всех_темах()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var problems = new List<string>();
            try
            {
                ui.Vm.HelpOpen = true;
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                    {
                        var bmp = ui.Render(AppPage.Disk, w, h);
                        var panel = (Border)ui.Window.FindName("HelpPanel");
                        var message = (Border)ui.Window.FindName("HelpMessage");
                        var frame = (Border)ui.Window.FindName("HelpMessageFrame");
                        var pr = panel.TransformToAncestor(ui.Root).TransformBounds(new Rect(panel.RenderSize));
                        var mr = message.TransformToAncestor(ui.Root).TransformBounds(new Rect(message.RenderSize));
                        var where = $"{theme} {w}x{h}";
                        // рамка карточки заметна на её фоне (как у элемента управления, >= 3:1)
                        var outer = Edge(bmp, pr, 8);
                        if (outer < 3) problems.Add($"{where}: рамка справки бледная {outer:0.00}:1");
                        // сообщение в рамке, рамка видна на фоне карточки (>= 1,8:1)
                        if (frame.BorderThickness.Left < 1 || frame.Visibility != Visibility.Visible) problems.Add($"{where}: у сообщения нет рамки");
                        var inner = Edge(bmp, mr, 6);
                        if (inner < 1.8) problems.Add($"{where}: рамка сообщения бледная {inner:0.00}:1");
                        // текст справки внутри рамки сообщения, с полями
                        var text = (TextBlock)message.Child;
                        Assert.Equal(ui.Vm.HelpText, text.Text);
                        var tr = text.TransformToAncestor(ui.Root).TransformBounds(new Rect(text.RenderSize));
                        if (tr.Left - mr.Left < 8 || tr.Top - mr.Top < 6) problems.Add($"{where}: текст впритык к рамке");
                        // рамка сообщения внутри карточки
                        if (mr.Left < pr.Left + 8 || mr.Right > pr.Right - 8) problems.Add($"{where}: сообщение у края карточки");
                    }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(30)));
        });
    }

    [Fact]
    public void Клавиши_справки_таблицей_по_строке_на_клавишу()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Vm.HelpOpen = true;
                ui.Render(AppPage.Overview, 1280, 800);
                var list = (ItemsControl)ui.Window.FindName("HelpKeyList");
                var rows = Strings.KeyRows(Strings.T("Help.Keys", Loc.Instance.Lang));
                Assert.Equal(rows.Count, list.Items.Count);
                Assert.True(rows.Count >= 9, $"клавиш {rows.Count}");
                // колонка клавиш одной ширины: левые края описаний совпадают
                var lefts = Enumerable.Range(0, list.Items.Count)
                    .Select(i => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(i))
                    .Select(c => FindWhat(c)).Select(t => Math.Round(t.TransformToAncestor(ui.Root).Transform(new Point()).X)).Distinct().ToList();
                Assert.Single(lefts);
            }
            finally { ui.Close(); }
        });
    }

    private static TextBlock FindWhat(DependencyObject d)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(d);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is TextBlock { Name: "" } t && Grid.GetColumn(t) == 1) return t;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(x); i++) stack.Push(VisualTreeHelper.GetChild(x, i));
        }
        throw new InvalidOperationException("нет описания клавиши");
    }

    [Fact]
    public void Открытая_справка_сразу_переходит_на_другой_язык()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var was = Loc.Instance.Lang;
            try
            {
                ui.Vm.HelpOpen = true;
                var seen = new List<string>();
                ui.Vm.PropertyChanged += (_, e) => seen.Add(e.PropertyName ?? "");
                ui.Vm.ToggleLang();
                var now = Loc.Instance.Lang;
                Assert.NotEqual(was, now);
                Assert.Contains(nameof(MainViewModel.HelpText), seen);
                Assert.Contains(nameof(MainViewModel.HelpTitle), seen);
                Assert.Contains(nameof(MainViewModel.HelpKeys), seen);
                Assert.Equal(Strings.T("Help." + ui.Vm.Page, now), ui.Vm.HelpText);
            }
            finally
            {
                if (Loc.Instance.Lang != was) ui.Vm.ToggleLang();
                ui.Close();
            }
        });
    }

    /// <summary>П-611: справка «Тестов» рассказывает о каждой вкладке (раньше - только «Все», остальное «отдельные тесты»).</summary>
    [Fact]
    public void Справка_тестов_называет_каждую_вкладку_и_окно_сцены()
    {
        foreach (var lang in new[] { Lang.Ru, Lang.En })
        {
            var help = Strings.T("Help.Tests", lang);
            foreach (var tab in new[] { "all", "cpu", "gpu", "mem", "disk", "lat" })
                Assert.Contains(Strings.T("Tests.Tab." + tab, lang), help);
            Assert.Contains(Strings.T("Gpu.ShowScene", lang), help);
            Assert.Contains(Strings.T("Gpu.FullScreen", lang), help);
        }
    }

    /// <summary>Закон разбора: ни один пункт не теряется и не склеивается; на любых случайных списках с зерном.</summary>
    [Fact]
    public void Разбор_клавиш_ничего_не_теряет()
    {
        var rnd = new Random(702);
        string Word() => new string(Enumerable.Range(0, rnd.Next(1, 8)).Select(_ => "abcF1+.,()«»ё "[rnd.Next(14)]).ToArray()).Trim() is { Length: > 0 } s ? s : "x";
        for (var n = 0; n < 400; n++)
        {
            var pairs = Enumerable.Range(0, rnd.Next(1, 12)).Select(_ => (K: Word(), W: Word() + (rnd.Next(3) == 0 ? " - " + Word() : ""))).ToList();
            var text = string.Join(" · ", pairs.Select(p => $"{p.K} - {p.W}"));
            var rows = Strings.KeyRows(text);
            Assert.Equal(pairs.Count, rows.Count);
            for (var i = 0; i < pairs.Count; i++)
            {
                Assert.Equal(pairs[i].K, rows[i].Keys);
                Assert.Equal(pairs[i].W, rows[i].What); // «-» в описании остаётся в описании
            }
        }
        // пункт без « - » целиком справа, пустые пропущены
        var odd = Strings.KeyRows("просто текст ·  · F1 - справка");
        Assert.Equal(new[] { new HelpKey("", "просто текст"), new HelpKey("F1", "справка") }, odd);
        // настоящие строки: на обоих языках одни и те же клавиши, у каждой есть описание
        var ru = Strings.KeyRows(Strings.T("Help.Keys", Lang.Ru));
        var en = Strings.KeyRows(Strings.T("Help.Keys", Lang.En));
        Assert.Equal(ru.Select(r => r.Keys), en.Select(r => r.Keys));
        Assert.All(ru.Concat(en), r => { Assert.NotEmpty(r.Keys); Assert.NotEmpty(r.What); Assert.DoesNotContain(" - ", r.What); });
    }
}
