using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Xml.Linq;
using PcInfo.App;
using PcInfo.App.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Demo;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-617 (задание 79, чек-лист): все страницы во всех 10 темах и в узком окне без наложений и обрезки, пункты навигации не
/// обрезаны ни в одной теме (в «Макинтоше 84» резался «Порты и устройства»), видимый фокус клавиатуры у всех кнопок,
/// подсказки у кнопок без подписи, плавная смена страницы 150-250 мс и без неё при выключенной анимации Windows.
/// </summary>
[Collection("wpf")]
public class UiUx617Laws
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

    private static void Prepare(UiHarness ui)
    {
        ui.Vm.Folders.Now = () => DemoShellBags.T0.ToLocalTime().AddHours(1);
        ui.Vm.Folders.Load();
        ui.Vm.Tasks.Refresh();
    }

    [Fact]
    public void Все_страницы_во_всех_темах_и_узком_окне_без_наложений_и_обрезки()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness(demoResults: true);
            var problems = new List<string>();
            try
            {
                Prepare(ui);
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var page in Enum.GetValues<AppPage>())
                        foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                        {
                            var bmp = ui.Render(page, w, h);
                            problems.AddRange(ViewChecks.Problems(ui.Root, bmp, $"{page}-{theme}-{w}x{h}"));
                            ViewChecks.Save(bmp, $"{page}-{theme}-{w}x{h}");
                        }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(40)));
        });
    }

    [Fact]
    public void Пункты_навигации_не_обрезаны_ни_в_одной_теме()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var cut = new List<string>();
            try
            {
                foreach (var theme in ThemeCatalog.All.Select(t => t.Id))
                {
                    ui.Vm.SetTheme(theme);
                    ui.RefreshResources();
                    foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                    {
                        ui.Render(AppPage.Overview, w, h);
                        foreach (var r in All<RadioButton>(ui.Root).Where(r => r.GroupName == "nav"))
                        {
                            // текст пункта целиком внутри кнопки и кнопка целиком внутри колонки навигации
                            var text = All<TextBlock>(r).FirstOrDefault(t => t.Text == (string)r.Content);
                            Assert.NotNull(text);
                            var tb = text!.TransformToAncestor(r).TransformBounds(new Rect(0, 0, text.ActualWidth, text.ActualHeight));
                            var need = ViewChecks.TextWidth(text); // DesiredSize обрезан доступным местом - не годится
                            var nav = (FrameworkElement)ui.Window.FindName("Nav");
                            var rb = r.TransformToAncestor(nav).TransformBounds(new Rect(0, 0, r.ActualWidth, r.ActualHeight));
                            var clipped = ViewChecks.ClippedBy(text, r);
                            if (need > text.ActualWidth + 1 || tb.Right > r.ActualWidth + 0.5 || rb.Right > nav.ActualWidth + 0.5 || clipped is not null)
                                cut.Add($"{theme} {w}: «{r.Content}» нужно {need:0}, есть {text.ActualWidth:0} (кнопка {r.ActualWidth:0}, колонка {nav.ActualWidth:0}, режет {clipped})");
                        }
                    }
                }
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
            }
            Assert.True(cut.Count == 0, string.Join("\n", cut.Take(20)));
        });
    }

    /// <summary>
    /// Видимый фокус: у каждого стиля кнопки, флажка, переключателя и пункта, который убирает рамку фокуса Windows
    /// (FocusVisualStyle = null), есть свой признак фокуса - триггер IsKeyboardFocused или IsFocused в шаблоне.
    /// </summary>
    [Fact]
    public void У_каждого_стиля_без_рамки_Windows_свой_видимый_фокус()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "PcInfo.App");
        var files = Directory.GetFiles(Path.GetFullPath(dir), "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        var missing = new List<string>();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var f in files)
        {
            var doc = XDocument.Load(f);
            foreach (var style in doc.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                var target = (string?)style.Attribute("TargetType") ?? "";
                if (!new[] { "Button", "ToggleButton", "RadioButton", "CheckBox", "ListBoxItem", "MenuItem", "ComboBoxItem" }.Any(t => target.EndsWith(t, StringComparison.Ordinal))) continue;
                var noFocus = style.Descendants().Any(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "FocusVisualStyle" && ((string?)e.Attribute("Value"))?.Contains("x:Null") == true);
                if (!noFocus) continue;
                var hasTrigger = style.Descendants().Any(e => e.Name.LocalName == "Trigger" && (string?)e.Attribute("Property") is "IsKeyboardFocused" or "IsFocused" or "IsKeyboardFocusWithin");
                if (!hasTrigger) missing.Add($"{Path.GetFileName(f)}: {(string?)style.Attribute(x + "Key") ?? target}");
            }
        }
        Assert.True(missing.Count == 0, "без видимого фокуса: " + string.Join(", ", missing));
    }

    /// <summary>
    /// Флажок без стиля - системный CheckBox с чёрным текстом: на тёмных темах не читается (q4 12.12: «Значок в трее» на
    /// «Датчиках»). Каждый CheckBox в разметке окон берёт стиль темы (Tick или свой).
    /// </summary>
    [Fact]
    public void У_каждого_флажка_в_разметке_стиль_темы()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "PcInfo.App");
        var files = Directory.GetFiles(Path.GetFullPath(dir), "*.xaml", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        var bare = new List<string>();
        foreach (var f in files)
        {
            var doc = XDocument.Load(f, LoadOptions.SetLineInfo);
            foreach (var cb in doc.Descendants().Where(e => e.Name.LocalName == "CheckBox"))
            {
                if (cb.Attribute("Style") != null) continue;
                // стиль может прийти от неявного стиля CheckBox в ресурсах предков
                var implicitStyle = cb.Ancestors().Any(a => a.Elements().Where(r => r.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
                    .SelectMany(r => r.Descendants()).Any(st => st.Name.LocalName == "Style" && st.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == null
                        && ((string?)st.Attribute("TargetType") ?? "").EndsWith("CheckBox", StringComparison.Ordinal)));
                if (!implicitStyle) bare.Add($"{Path.GetFileName(f)}:{((System.Xml.IXmlLineInfo)cb).LineNumber}");
            }
        }
        Assert.True(bare.Count == 0, "флажок без стиля темы: " + string.Join(", ", bare));
    }

    [Fact]
    public void У_кнопок_без_подписи_и_у_навигации_есть_подсказки()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            var bare = new List<string>();
            try
            {
                Prepare(ui);
                foreach (var page in Enum.GetValues<AppPage>())
                {
                    ui.Render(page, 1280, 800);
                    foreach (var b in All<ButtonBase>(ui.Root).Where(b => Shown(b) && b.ActualWidth > 0))
                    {
                        var text = b.Content as string ?? All<TextBlock>(b).Select(t => t.Text).FirstOrDefault(t => t.Any(char.IsLetter));
                        var iconOnly = string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetter);
                        var tip = b.ToolTip as string ?? (b.ToolTip as ToolTip)?.Content as string;
                        if ((iconOnly || b is RadioButton { GroupName: "nav" }) && string.IsNullOrWhiteSpace(tip))
                            bare.Add($"{page}: {b.GetType().Name} {(b.Name.Length > 0 ? b.Name : text)}");
                    }
                }
            }
            finally { ui.Close(); }
            Assert.True(bare.Count == 0, "без подсказки: " + string.Join("; ", bare.Distinct().Take(30)));
        });
    }

    [Fact]
    public void Смена_страницы_плавная_150_250_мс_и_без_неё_при_выключенной_анимации()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Overview, 1280, 800);
                PageTransition.ReducedMotion = () => false;
                ui.Window.HandleKey(Key.D2, ModifierKeys.Control);
                var host = (FrameworkElement)ui.Window.FindName("HardwarePage");
                Assert.True(PageTransition.LastDuration is { } d && d.TotalMilliseconds is >= 150 and <= 250, $"переход {PageTransition.LastDuration}");
                Assert.Same(host, PageTransition.LastTarget);
                PageTransition.ReducedMotion = () => true;
                ui.Window.HandleKey(Key.D1, ModifierKeys.Control);
                Assert.Null(PageTransition.LastDuration);
                Assert.Equal(1.0, ((FrameworkElement)ui.Window.FindName("OverviewPage")).Opacity);
            }
            finally
            {
                PageTransition.ReducedMotion = PageTransition.SystemReducedMotion;
                ui.Close();
            }
        });
    }
}
