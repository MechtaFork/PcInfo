using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcInfo.App.Controls;
using PcInfo.App.ViewModels;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Вид по ревью 30.10: В5 (указатель навигации в узком окне), В6 (колесо в списке портов), Б1 (пустой график подписан).</summary>
[Collection("wpf")]
public class ViewReviewLaws
{
    internal static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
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

    [Fact]
    public void Указатель_выбранной_страницы_в_узком_окне_снизу_в_широком_слева()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Sensors, 640, 600);
                var nav = (RadioButton)ui.Window.FindName("NavSensors");
                var bar = (FrameworkElement)nav.Template.FindName("Bar", nav);
                Assert.True(bar.ActualWidth > bar.ActualHeight * 4, $"узкое: полоска {bar.ActualWidth}×{bar.ActualHeight}");
                ui.Render(AppPage.Sensors, 1280, 800);
                Assert.True(bar.ActualHeight > bar.ActualWidth * 4, $"широкое: полоска {bar.ActualWidth}×{bar.ActualHeight}");
            }
            finally { ui.Close(); }
        });
    }

    /// <summary>
    /// Длинные страницы целиком (окно высотой во всю страницу): законы вида проверяют и нижние карточки - тесты
    /// производительности, «Обзор», датчики. Пять тем, широкое и узкое окно.
    /// </summary>
    [Fact]
    public void Длинные_страницы_целиком_читаемы_в_пяти_темах()
    {
        var problems = WpfRunner.Invoke(() =>
        {
            var all = new List<string>();
            var ui = new UiHarness();
            try
            {
                foreach (var theme in PcInfo.Core.Settings.ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    foreach (var page in new[] { AppPage.Tests, AppPage.Overview, AppPage.Sensors })
                        foreach (var (w, h) in new[] { (1280.0, 3600.0), (640.0, 5600.0) })
                        {
                            var bmp = ui.Render(page, w, h);
                            all.AddRange(ViewChecks.Problems(ui.Root, bmp, $"{theme}-{page}-{w}-full"));
                            ViewChecks.Save(bmp, $"Full-{theme}-{page}-{w}");
                        }
                }
            }
            finally
            {
                ui.Close();
                PcInfo.App.Services.ThemeService.Apply("EmeraldGlass");
            }
            return all;
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(40)));
    }

    [Fact]
    public void Колесо_у_края_списка_уходит_странице()
    {
        Assert.True(ScrollChain.PassToParent(120, 0, 500));     // вверх у верха
        Assert.True(ScrollChain.PassToParent(-120, 500, 500));  // вниз у низа
        Assert.True(ScrollChain.PassToParent(-120, 0, 0));      // крутить нечего
        Assert.False(ScrollChain.PassToParent(-120, 0, 500));
        Assert.False(ScrollChain.PassToParent(120, 250, 500));
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Ports, 1280, 800);
                var lists = All<ListBox>(ui.Root).ToList();
                Assert.NotEmpty(lists);
                Assert.All(lists, l => Assert.True(ScrollChain.GetIsEnabled(l)));
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Пустой_выбранный_датчик_подписан_над_графиком()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var silent = new SensorReading("/cpu/0/power/9", "AMD Ryzen 7 5700X", DeviceKind.Cpu, "Package", SensorKind.Power, null);
                for (var t = 200; t < 205; t++) ui.Vm.Sensors.Apply(t, new[] { silent });
                ui.Vm.Sensors.Select(ui.Vm.Sensors.Groups.SelectMany(g => g.Rows).Single(r => r.Id == silent.Id));
                ui.Render(AppPage.Sensors, 1280, 800);
                var texts = ViewChecks.Texts(ui.Root).Select(x => x.Text).ToList();
                Assert.Contains(PcInfo.Core.Strings.T("Sensors.NoPoints", PcInfo.App.Services.Loc.Instance.Lang), texts);
            }
            finally { ui.Close(); }
        });
    }
}
