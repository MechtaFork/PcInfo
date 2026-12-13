using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcInfo.App.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Задание 79 (UI/UX всех программ): справка «Как пользоваться» на каждой странице, клавиши, значки навигации одного
/// набора, главная кнопка на первом экране, первое открытие со справкой.
/// </summary>
[Collection("wpf")]
public class UiUxLaws
{
    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is T t) yield return t;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    private static bool Shown(DependencyObject d)
    {
        for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    [Fact]
    public void Справка_на_каждой_странице_на_двух_языках()
    {
        foreach (var page in Enum.GetValues<AppPage>())
            foreach (var lang in new[] { Lang.Ru, Lang.En })
            {
                var t = Strings.T("Help." + page, lang);
                Assert.NotEqual("Help." + page, t);
                Assert.True(t.Length > 80, $"{page}/{lang}: справка короче двух фраз");
                Assert.NotEqual("Nav." + page, Strings.T("Nav." + page, lang));
            }
        var n = Enum.GetValues<AppPage>().Length; // десятая страница - Ctrl+0
        Assert.Contains(n == 10 ? "Ctrl+0" : "Ctrl+" + n, Strings.T("Help.Keys", Lang.Ru));
    }

    [Fact]
    public void Клавиши_страницы_справка_и_Esc()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Overview, 1280, 800);
                foreach (var page in Enum.GetValues<AppPage>())
                {
                    Assert.True(ui.Window.HandleKey((int)page == 9 ? Key.D0 : Key.D1 + (int)page, ModifierKeys.Control));
                    Assert.Equal(page, ui.Vm.Page);
                    var nav = All<RadioButton>(ui.Root).Single(r => r.GroupName == "nav" && (string)r.Tag == page.ToString());
                    Assert.True(nav.IsChecked);
                }
                Assert.True(ui.Window.HandleKey(Key.NumPad2, ModifierKeys.Control));
                Assert.Equal(AppPage.Hardware, ui.Vm.Page);
                Assert.False(ui.Window.HandleKey(Key.D1, ModifierKeys.Control | ModifierKeys.Shift)); // не страница
                Assert.False(ui.Window.HandleKey(Key.Escape, ModifierKeys.None)); // справка закрыта - Esc не наш
                Assert.True(ui.Window.HandleKey(Key.F1, ModifierKeys.None));
                Assert.True(ui.Vm.HelpOpen);
                Assert.Contains(Strings.T("Nav.Hardware", Loc.Instance.Lang), ui.Vm.HelpTitle);
                Assert.Equal(Strings.T("Help.Hardware", Loc.Instance.Lang), ui.Vm.HelpText);
                ui.Window.HandleKey(Key.D5, ModifierKeys.Control);
                Assert.Equal(Strings.T("Help.Disk", Loc.Instance.Lang), ui.Vm.HelpText); // справка идёт за страницей
                Assert.True(ui.Window.HandleKey(Key.Escape, ModifierKeys.None));
                Assert.False(ui.Vm.HelpOpen);
                Assert.True(ui.Vm.HelpSeen); // закрыли - при следующем запуске не откроется сама
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Справка_читаема_во_всех_темах_и_не_выходит_за_окно()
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
                        var panel = (FrameworkElement)ui.Window.FindName("HelpPanel");
                        Assert.Equal(Visibility.Visible, panel.Visibility);
                        var at = panel.TransformToAncestor(ui.Root).TransformBounds(new Rect(panel.RenderSize));
                        Assert.True(at.Left >= 0 && at.Right <= w + 0.5 && at.Top >= 0, $"{theme} {w}: справка за краем {at}");
                        problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"help-{theme}-{w}x{h}", panel));
                        ViewChecks.Save(bmp, $"help-{theme}-{w}x{h}");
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
    public void Значки_навигации_одного_набора_в_узком_окне_скрыты()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Overview, 1280, 800);
                var navs = All<RadioButton>(ui.Root).Where(r => r.GroupName == "nav").ToList();
                Assert.Equal(Enum.GetValues<AppPage>().Length, navs.Count);
                Assert.All(navs, n => Assert.False(string.IsNullOrEmpty(NavIcon.GetGlyph(n)), (string)n.Tag));
                Assert.Equal(navs.Count, navs.Select(NavIcon.GetGlyph).Distinct().Count());
                var icons = navs.Select(n => (TextBlock)n.Template.FindName("Icon", n)).ToList();
                Assert.All(icons, i => { Assert.Equal(Visibility.Visible, i.Visibility); Assert.Equal(16, i.FontSize); Assert.True(i.ActualWidth > 0); });
                ui.Render(AppPage.Overview, 640, 520);
                Assert.All(navs.Select(n => (TextBlock)n.Template.FindName("Icon", n)), i => Assert.Equal(Visibility.Collapsed, i.Visibility));
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Главная_кнопка_видна_на_первом_экране()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                foreach (var (page, key) in new[] { (AppPage.Disk, "Disk.Scan"), (AppPage.Tests, "Full.Quick") })
                    foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                    {
                        ui.Render(page, w, h);
                        var text = Strings.T(key, Loc.Instance.Lang);
                        var b = All<Button>(ui.Root).FirstOrDefault(x => Shown(x) && (x.Content as string)?.StartsWith(text[..Math.Min(8, text.Length)]) == true);
                        Assert.True(b is not null, $"{page} {w}: нет кнопки «{text}»");
                        var r = b!.TransformToAncestor(ui.Root).TransformBounds(new Rect(b.RenderSize));
                        Assert.True(r.Bottom <= h && r.Right <= w, $"{page} {w}x{h}: главная кнопка ниже первого экрана ({r})");
                    }
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Настройка_справка_просмотрена_переживает_перезапуск()
    {
        var s = AppSettings.Default;
        Assert.False(s.HelpSeen);
        Assert.True(AppSettings.Parse((s with { HelpSeen = true }).Format()).HelpSeen);
        Assert.False(AppSettings.Parse(s.Format()).HelpSeen);
        Assert.False(AppSettings.Parse("help.seen=yes\n").HelpSeen);
    }
}
