using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcInfo.App;
using PcInfo.App.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-592 (задание 77): 10 тем Paint Pro - эффекты (снег, иней, развёртка), их выключатель и раскладка, перенос старого
/// выбора с пересохранением, меню тем, шрифт фирменной темы без сети. Окно не показывается.
/// </summary>
[Collection("wpf")]
public class ThemeLaws
{
    private static IEnumerable<FrameworkElement> Elements(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is FrameworkElement f) yield return f;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    private static FxLayer Back(UiHarness ui) => (FxLayer)ui.Window.FindName("FxBack");
    private static FxLayer Front(UiHarness ui) => (FxLayer)ui.Window.FindName("FxFront");

    [Fact]
    public void Эффекты_есть_только_у_зимы_и_терминала_и_выключаются_одним_выключателем()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                foreach (var t in ThemeCatalog.All)
                {
                    ui.Vm.SetTheme(t.Id);
                    ui.RefreshResources();
                    ui.Render(AppPage.Overview, 1280, 800);
                    Assert.Equal(t.Id == "WinterNight", Back(ui).Active);
                    Assert.Equal(t.Id == "WinterNight", Back(ui).Has("snow") && Back(ui).Has("frost"));
                    Assert.Equal(t.Id == "TermAmber", Front(ui).Active && Front(ui).Has("scan"));
                    Assert.False(Back(ui).Has("scan") || Front(ui).Has("snow"), t.Id + ": развёртка спереди, снег сзади");
                    Assert.Equal(Back(ui).Active ? Visibility.Visible : Visibility.Collapsed, Back(ui).Visibility);
                    Assert.Equal(Front(ui).Active ? Visibility.Visible : Visibility.Collapsed, Front(ui).Visibility);
                }
                ui.Vm.SetTheme("WinterNight");
                ui.Vm.ToggleFx();
                Assert.False(ui.Vm.FxEnabled);
                Assert.False(ui.Vm.Settings.Fx);
                Assert.False(Back(ui).Active || Front(ui).Active);
                ui.Vm.SetTheme("TermAmber");
                Assert.False(Front(ui).Active, "выключатель общий на все темы");
                ui.Vm.ToggleFx();
                Assert.True(Front(ui).Active && ui.Vm.Settings.Fx);
            }
            finally
            {
                ui.Close();
                ThemeService.SetFx(true);
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    [Fact]
    public void Выключение_эффектов_не_сдвигает_ни_одного_элемента()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                foreach (var theme in new[] { "WinterNight", "TermAmber" })
                    foreach (var page in new[] { AppPage.Overview, AppPage.Sensors })
                    {
                        ui.Vm.SetTheme(theme);
                        ui.RefreshResources();
                        ui.Render(page, 1280, 800);
                        string Boxes() => string.Join("\n", Elements(ui.Root).Where(e => e is not FxLayer && e.ActualWidth > 0)
                            .Select(e => e.GetType().Name + " " + e.TransformToAncestor(ui.Root).TransformBounds(new Rect(e.RenderSize))));
                        var on = Boxes();
                        ThemeService.SetFx(false);
                        ui.Render(page, 1280, 800);
                        var off = Boxes();
                        ThemeService.SetFx(true);
                        Assert.Equal(on, off);
                    }
            }
            finally
            {
                ui.Close();
                ThemeService.SetFx(true);
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    // Алексей 11.12: «в режиме терминала волна идет сверху постоянно - все такие элементы вырезай». Движется только снег,
    // и только если в Windows включена анимация (аналог prefers-reduced-motion).
    [Fact]
    public void Бесконечного_движения_нет_кроме_снега_и_его_нет_при_выключенной_анимации_Windows()
    {
        WpfRunner.Run(() =>
        {
            var was = FxLayer.MotionAllowed;
            var ui = new UiHarness();
            try
            {
                foreach (var motion in new[] { true, false })
                {
                    FxLayer.MotionAllowed = () => motion;
                    foreach (var t in ThemeCatalog.All)
                    {
                        ui.Vm.SetTheme(t.Id);
                        Assert.False(Front(ui).IsAnimating, t.Id + ": передний слой (развёртка) неподвижен");
                        Assert.Equal(motion && t.Id == "WinterNight", Back(ui).IsAnimating);
                    }
                }
                FxLayer.MotionAllowed = () => true;
                ui.Vm.SetTheme("WinterNight");
                Assert.True(Back(ui).IsAnimating);
                ThemeService.SetFx(false);
                Assert.False(Back(ui).IsAnimating, "выключенный снег не крутит кадры");
            }
            finally
            {
                FxLayer.MotionAllowed = was;
                ui.Close();
                ThemeService.SetFx(true);
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    // Снег за карточками, но не под текстом прямо на фоне окна; развёртка поверх всего, кроме живых графиков (там цвет - данные).
    [Fact]
    public void Дыры_эффектов_над_графиками_заголовком_навигацией_и_шапкой()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Vm.SetTheme("TermAmber");
                ui.RefreshResources();
                ui.Render(AppPage.Sensors, 1280, 800);
                Front(ui).UpdateClip();
                var holes = Front(ui).HoleRects().ToList();
                var charts = Elements(ui.Root).OfType<LiveChart>().Where(c => c.ActualWidth > 0 && ViewChecks.Shown(c, ui.Root)).ToList();
                Assert.NotEmpty(charts);
                foreach (var c in charts)
                {
                    var r = c.TransformToVisual(Front(ui)).TransformBounds(new Rect(c.RenderSize));
                    Assert.Contains(holes, h => h.Contains(r));
                    // и Clip слоя действительно не покрывает середину графика
                    Assert.False(Front(ui).Clip.FillContains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)), "развёртка над графиком");
                }
                ui.Vm.SetTheme("WinterNight");
                ui.RefreshResources();
                ui.Render(AppPage.Overview, 1280, 800);
                Back(ui).UpdateClip();
                var clip = Back(ui).Clip;
                foreach (var name in new[] { "TitleText", "PageTitle", "NavOverview", "NavReport" })
                {
                    var e = (FrameworkElement)ui.Window.FindName(name);
                    var r = e.TransformToVisual(Back(ui)).TransformBounds(new Rect(e.RenderSize));
                    Assert.False(clip.FillContains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)), "снег под " + name);
                }
                Assert.True(clip.FillContains(new Point(1270, 790)), "в просвете окна снег есть");
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    [Fact]
    public void Старая_тема_в_файле_настроек_переносится_и_пересохраняется_один_раз()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcinfo-theme-" + Guid.NewGuid().ToString("N"));
        var was = SettingsStore.Folder;
        try
        {
            Directory.CreateDirectory(dir);
            SettingsStore.Folder = dir;
            var file = Path.Combine(dir, "settings.txt");
            foreach (var (old, to) in new[] { ("Glass", "EmeraldGlass"), ("Formal", "BrandDark"), ("Light", "Cotton"), ("Night", "Oled"), ("Warm", "Sunset"), ("Dark", "BrandDark"), ("мусор", "BrandDark") })
            {
                File.WriteAllText(file, $"theme={old}\r\nlang=en\r\nfx=0\r\n");
                var s = SettingsStore.LoadAndMigrate();
                Assert.Equal(to, s.Theme);
                Assert.Equal(Lang.En, s.Language);
                Assert.False(s.Fx);
                Assert.Contains("theme=" + to + "\n", File.ReadAllText(file));
                var stamp = File.GetLastWriteTimeUtc(file);
                File.SetLastWriteTimeUtc(file, stamp.AddMinutes(-5));
                stamp = File.GetLastWriteTimeUtc(file);
                Assert.Equal(s, SettingsStore.LoadAndMigrate());
                Assert.Equal(stamp, File.GetLastWriteTimeUtc(file)); // второй запуск ничего не переписывает
            }
            File.Delete(file);
            Assert.Equal(AppSettings.Default, SettingsStore.LoadAndMigrate());
            Assert.Equal("BrandDark", SettingsStore.LoadAndMigrate().Theme); // первый запуск - MechtaFork тёмная (П-698)
            Assert.False(File.Exists(file), "нет файла - не создаём");
        }
        finally
        {
            SettingsStore.Folder = was;
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Меню_тем_десять_пунктов_с_пояснением_галочка_у_текущей_и_выключатель_эффектов_читаются()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var problems = new List<string>();
                foreach (var t in ThemeCatalog.All)
                {
                    ui.Vm.SetTheme(t.Id);
                    ui.RefreshResources();
                    var popup = (System.Windows.Controls.Primitives.Popup)ui.Window.FindName("ThemePopup");
                    var flyout = (FrameworkElement)popup.Child;
                    var bmp = Snapshot.Render(flyout, flyout.MaxWidth); // на экране меню не шире MaxWidth, пояснение переносится
                    var texts = ViewChecks.Texts(flyout).Select(x => x.Text).ToList();
                    foreach (var other in ThemeCatalog.All)
                    {
                        Assert.Contains((other.Id == t.Id ? "✓ " : "") + other.Ru, texts);
                        Assert.Contains(other.NoteRu, texts);
                    }
                    Assert.Single(texts, x => x.StartsWith("✓ ") && x != Strings.T("Top.Fx.On", Lang.Ru));
                    Assert.Contains(Strings.T("Top.Fx.On", Lang.Ru), texts);
                    problems.AddRange(ViewChecks.Problems(flyout, bmp, "меню тем " + t.Id));
                    ViewChecks.Save(bmp, "flyout-" + t.Id);
                }
                Assert.True(problems.Count == 0, string.Join("\n", problems.Take(30)));
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    // Мини-значок у каждой темы в меню (Алексей 12.12: «у всех не хватает мини иконки каждой темы»): квадрат 12-20 px
    // с диагональю AppBase/Accent и рамкой TextPrimary из словаря САМОЙ темы пункта, в порядке меню.
    [Fact]
    public void Мини_значок_у_каждой_темы_в_меню_в_её_цветах()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Vm.SetTheme("Retro95");
                ui.RefreshResources();
                var popup = (System.Windows.Controls.Primitives.Popup)ui.Window.FindName("ThemePopup");
                var flyout = (FrameworkElement)popup.Child;
                Snapshot.Render(flyout, flyout.MaxWidth);
                static IEnumerable<DependencyObject> All(DependencyObject o)
                {
                    for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
                    {
                        var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
                        yield return c;
                        foreach (var x in All(c)) yield return x;
                    }
                }
                var sws = All(flyout).OfType<System.Windows.Controls.Border>().Where(b => b.Name == "Swatch").ToList();
                var themes = ThemeCatalog.All.ToList();
                Assert.Equal(themes.Count, sws.Count);
                var bad = new List<string>();
                for (var i = 0; i < themes.Count; i++)
                {
                    var d = new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/Themes/{themes[i].Id}.xaml") };
                    System.Windows.Media.Color C(string k) => ((System.Windows.Media.SolidColorBrush)d[k]).Color;
                    var b = sws[i];
                    if (b.Visibility != Visibility.Visible || b.ActualWidth < 12 || b.ActualWidth > 20 || Math.Abs(b.ActualWidth - b.ActualHeight) > 0.5)
                        bad.Add($"{themes[i].Id}: значок {b.ActualWidth}x{b.ActualHeight}");
                    else if (b.Background is not System.Windows.Media.LinearGradientBrush g || g.GradientStops.Count != 2
                             || g.GradientStops[0].Color != C("AppBase") || g.GradientStops[1].Color != C("Accent")
                             || (b.BorderBrush as System.Windows.Media.SolidColorBrush)?.Color != C("TextPrimary"))
                        bad.Add($"{themes[i].Id}: значок не в цветах своей темы");
                }
                Assert.True(bad.Count == 0, string.Join("\n", bad));
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    // Подача видна на настоящей кнопке окна, а не только в словаре: 95-й - объём (светлый верх-лево, чёрный низ-право),
    // Макинтош - тень 2 px вправо-вниз, терминал - «[ текст ]»; у обычной темы ничего этого нет.
    [Fact]
    public void Подача_видна_на_кнопке_окна()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                foreach (var t in ThemeCatalog.All)
                {
                    ui.Vm.SetTheme(t.Id);
                    ui.RefreshResources();
                    var bmp = ui.Render(AppPage.Hardware, 1280, 800);
                    var btn = (FrameworkElement)ui.Window.FindName("RefreshButton");
                    var r = btn.TransformToAncestor(ui.Root).TransformBounds(new Rect(btn.RenderSize));
                    Color Px(double x, double y)
                    {
                        var px = new byte[4];
                        bmp.CopyPixels(new Int32Rect((int)x, (int)y, 1, 1), px, 4, 0);
                        return Color.FromRgb(px[2], px[1], px[0]);
                    }
                    bool Is(Color c, byte v) => Math.Abs(c.R - v) < 8 && Math.Abs(c.G - v) < 8 && Math.Abs(c.B - v) < 8;
                    var topLeft = Px(r.Left + 0.5, r.Top + r.Height / 2);
                    var bottomRight = Px(r.Right - 0.5, r.Top + r.Height / 2);
                    Assert.Equal(t.Style == "win95", Is(topLeft, 255) && Is(bottomRight, 0));
                    // тень Макинтоша: справа от кнопки чёрная полоса 2 px, справа вверху (выше начала тени) - нет
                    var shadow = Px(r.Right + 1, r.Top + r.Height / 2); // у тени скруглённые углы - мерить середину правого края
                    var aboveShadow = Px(r.Right + 1, r.Top + 1);
                    Assert.Equal(t.Style == "mac84", Is(shadow, 0) && !Is(aboveShadow, 0));
                    var texts = ViewChecks.Texts(btn).Select(x => x.Text).ToList();
                    Assert.Equal(t.Style == "crt", texts.Contains("[ ") && texts.Contains(" ]"));
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
        });
    }

    // Шрифт «MechtaFork тёмной» - Onest из самой программы (Resources/Fonts, OFL), без сети и без установки в Windows.
    [Fact]
    public void Шрифт_фирменной_темы_внутри_программы()
    {
        WpfRunner.Run(() =>
        {
            var fonts = Fonts.GetFontFamilies(new Uri("pack://application:,,,/PcInfo;component/Resources/Fonts/"));
            Assert.Contains(fonts, f => f.Source.EndsWith("#Onest", StringComparison.Ordinal));
            var d = new ResourceDictionary { Source = new Uri("pack://application:,,,/PcInfo;component/Resources/Themes/BrandDark.xaml") };
            var ui = ((FontFamily)d["UiFont"]).Source;
            Assert.StartsWith("/PcInfo;component/Resources/Fonts/#Onest", ui);
            Assert.True(File.Exists(Path.Combine(Fixtures.RepoRoot, "src", "PcInfo.App", "Resources", "Fonts", "LICENSE.md")), "лицензия OFL рядом со шрифтом");
            foreach (var t in ThemeCatalog.All)
            {
                var f = ((FontFamily)new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/Themes/{t.Id}.xaml") }["UiFont"]).Source;
                Assert.DoesNotContain("http", f);
                Assert.Equal(t.Style == "brand", f.Contains("Onest"));
            }
        });
    }
}
