using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Report;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Окно по нарисованному: все страницы в 10 темах, широкое (1280×800) и самое узкое
/// (640×520) окно, два языка. Окно не показывается - раскладывается и рисуется его содержимое.
/// </summary>
[Collection("wpf")]
public class ViewLaws
{
    private static readonly string[] Themes = ThemeCatalog.All.Select(t => t.Id).ToArray();

    [Fact]
    public void Все_страницы_читаемы_в_десяти_темах_широкое_и_узкое_окно()
    {
        var problems = WpfRunner.Invoke(() =>
        {
            var all = new List<string>();
            foreach (var lang in new[] { Lang.Ru, Lang.En })
            {
                Loc.Instance.Lang = lang;
                var ui = new UiHarness();
                try
                {
                    foreach (var theme in Themes)
                    {
                        ui.Vm.SetTheme(theme);
                        foreach (var page in Enum.GetValues<AppPage>())
                            foreach (var (w, h) in new[] { (1280.0, 800.0), (640.0, 520.0) })
                            {
                                var bmp = ui.Render(page, w, h);
                                var name = $"{lang}-{theme}-{page}-{w}x{h}";
                                all.AddRange(ViewChecks.Problems(ui.Root, bmp, name));
                                if (lang == Lang.Ru) ViewChecks.Save(bmp, name);
                            }
                    }
                }
                finally
                {
                    ui.Close();
                    ThemeService.Apply("EmeraldGlass");
                    Loc.Instance.Lang = Lang.Ru;
                }
            }
            return all;
        });
        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(60)));
    }

    [Fact]
    public void Узкое_окно_переносит_навигацию_наверх()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Hardware, 640, 520);
                var nav = (FrameworkElement)ui.Window.FindName("Nav");
                var page = (FrameworkElement)ui.Window.FindName("PageHost");
                var navBox = nav.TransformToAncestor(ui.Root).TransformBounds(new Rect(nav.RenderSize));
                var pageBox = page.TransformToAncestor(ui.Root).TransformBounds(new Rect(nav.RenderSize.Width > 0 ? page.RenderSize : page.RenderSize));
                Assert.True(navBox.Bottom <= pageBox.Top + 1, $"навигация {navBox} не над страницей {pageBox}");
                Assert.True(pageBox.Width > 560);
                ui.Render(AppPage.Hardware, 1280, 800);
                navBox = nav.TransformToAncestor(ui.Root).TransformBounds(new Rect(nav.RenderSize));
                pageBox = page.TransformToAncestor(ui.Root).TransformBounds(new Rect(page.RenderSize));
                Assert.True(navBox.Right <= pageBox.Left + 1, "в широком окне навигация слева");
                Assert.True(MainWindow.IsCompact(899) && !MainWindow.IsCompact(900));
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Смена_языка_и_темы_перекрашивает_и_переписывает_сразу()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Hardware, 1280, 800);
                var ru = ViewChecks.Texts(ui.Root).Select(t => t.Text).ToList();
                Assert.Contains("Процессор", ru);
                ui.Vm.ToggleLang();
                ui.Render(AppPage.Hardware, 1280, 800);
                var en = ViewChecks.Texts(ui.Root).Select(t => t.Text).ToList();
                Assert.Contains("Processor", en);
                Assert.DoesNotContain("Процессор", en);
                Assert.Equal("EN", ui.Vm.LangCode);
                ui.Vm.ToggleLang();
                ui.Vm.SetTheme("Cotton");
                ui.RefreshResources();
                var bmp = ui.Render(AppPage.Hardware, 1280, 800);
                var px = new byte[4];
                bmp.CopyPixels(new Int32Rect(640, 790, 1, 1), px, 4, 0);
                Assert.True(px[2] > 180 && px[1] > 180 && px[0] > 180, "в светлой теме фон светлый");
                Assert.Equal("Cotton", ui.Vm.Settings.Theme);
            }
            finally
            {
                ui.Close();
                ThemeService.Apply("EmeraldGlass");
                Loc.Instance.Lang = Lang.Ru;
            }
        });
    }

    [Fact]
    public void Ключи_тем_одинаковы_и_текст_виден_на_фоне_каждой_темы()
    {
        WpfRunner.Run(() =>
        {
            ResourceDictionary Load(string id) => new() { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/Themes/{id}.xaml") };
            ResourceDictionary Extra(string id) => new() { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/ThemeExtras/{id}.xaml") };
            var extraKeys = Extra("EmeraldGlass").Keys.Cast<object>().Select(k => k.ToString()).OrderBy(x => x).ToList();
            foreach (var id in Themes) Assert.Equal(extraKeys, Extra(id).Keys.Cast<object>().Select(k => k.ToString()).OrderBy(x => x).ToList());
            var keys = Load("EmeraldGlass").Keys.Cast<object>().Select(k => k.ToString()).OrderBy(x => x).ToList();
            foreach (var id in Themes)
            {
                var d = Load(id);
                Assert.Equal(keys, d.Keys.Cast<object>().Select(k => k.ToString()).OrderBy(x => x).ToList());
                var bg = ((SolidColorBrush)d["AppBase"]).Color;
                Assert.True(ViewChecks.Contrast(((SolidColorBrush)d["TextPrimary"]).Color, bg) >= 7, id);
                Assert.True(ViewChecks.Contrast(((SolidColorBrush)d["TextDim"]).Color, bg) >= 4.5, id);
                Assert.True(ViewChecks.Contrast(((SolidColorBrush)d["OverlayText"]).Color, ((SolidColorBrush)d["MenuBg"]).Color) >= 4.5, id);
            }
            // Темы - выгрузка tools/themes/export.mjs репо Paint (цель pcinfo): цвета = выбор Алексея (themes-10.json) + поправка
            // читаемости (themes-10.applied.json). Руками поправленный цвет - расхождение.
            var dir = Path.Combine(Fixtures.RepoRoot, "tools", "themes");
            using var chosen = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "themes-10.json")));
            using var applied = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "themes-10.applied.json")));
            var src = chosen.RootElement.GetProperty("themes").EnumerateArray().ToArray();
            var fin = applied.RootElement.GetProperty("themes").EnumerateArray().ToArray();
            Assert.Equal(Themes, fin.Select(t => t.GetProperty("wpf").GetString()).ToArray());
            Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
            for (var i = 0; i < Themes.Length; i++)
            {
                var d = Load(Themes[i]);
                Color Of(string key) => ((SolidColorBrush)d[key]).Color;
                var tok = src[i].GetProperty("tokens");
                foreach (var (key, json) in new[] { ("Accent", "accent"), ("AppBase", "bg"), ("AccentText", "accentText"), ("Selection", "selection") })
                    Assert.True(C(tok.GetProperty(json).GetString()!) == Of(key), $"{Themes[i]}: {key} не как в выборе");
                Assert.True(C(fin[i].GetProperty("text").GetString()!) == Of("TextPrimary"), $"{Themes[i]}: TextPrimary");
                Assert.True(C(fin[i].GetProperty("textDim").GetString()!) == Of("TextDim"), $"{Themes[i]}: TextDim");
            }
        });
    }

    // П-592: подача (ThemeExtras) - у каждой темы свои кнопки, поля, заголовок окна и пункт меню под мышью; надпись на каждом
    // >= 4,5:1 к своему фону, наложенному на карточку и основу окна (альфа учитывается). В 95-м пункт меню под мышью синий -
    // надпись белая (FlyoutHoverText), а не чёрная, как в остальном меню.
    [Fact]
    public void Подача_каждой_темы_надписи_на_кнопках_полях_заголовке_и_меню_читаются()
    {
        WpfRunner.Run(() =>
        {
            static Color Over(Color fg, Color bg)
            {
                var a = fg.A / 255.0;
                return Color.FromRgb((byte)Math.Round(fg.R * a + bg.R * (1 - a)), (byte)Math.Round(fg.G * a + bg.G * (1 - a)), (byte)Math.Round(fg.B * a + bg.B * (1 - a)));
            }
            foreach (var id in Themes)
            {
                var t = new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/Themes/{id}.xaml") };
                var x = new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/ThemeExtras/{id}.xaml") };
                Color Of(ResourceDictionary d, string key) => ((SolidColorBrush)d[key]).Color;
                var bg = Of(t, "AppBase");
                var card = Over(Of(x, "CardBg"), bg);
                var pairs = new (string What, Color Fg, Color Bg)[]
                {
                    ("кнопка на карточке", Of(x, "BtnText"), Over(Of(x, "BtnBg"), card)),
                    ("кнопка на фоне окна", Of(x, "BtnText"), Over(Of(x, "BtnBg"), bg)),
                    ("кнопка под мышью", Of(x, "BtnText"), Over(Of(x, "BtnHoverBg"), Over(Of(x, "BtnBg"), card))),
                    ("поле ввода", Of(x, "FieldText"), Over(Of(x, "FieldBg"), card)),
                    ("заголовок окна", Of(x, "TitleText"), Over(Of(x, "TitleBarBg"), bg)),
                    ("меню", Of(t, "OverlayText"), Of(t, "MenuBg")),
                    ("пункт меню под мышью", Of(x, "FlyoutHoverText"), Over(Of(x, "FlyoutHover"), Of(t, "MenuBg"))),
                    ("текст на карточке", Of(t, "TextPrimary"), card),
                    ("подпись на карточке", Of(t, "TextDim"), card),
                    ("выбранный пункт навигации", Of(t, "TextPrimary"), Over(Of(x, "NavCheckedBg"), bg)),
                };
                foreach (var (what, fg, back) in pairs)
                    Assert.True(ViewChecks.Contrast(Over(fg, back), back) >= 4.5, $"{id}: {what} {ViewChecks.Contrast(Over(fg, back), back):F2} < 4.5 ({fg} на {back})");
                // подача: у ретро углы прямые, у терминала скобки, у Макинтоша тень, у 95-го объём; у обычных - ничего этого
                var style = ThemeCatalog.Get(id).Style;
                Assert.Equal(style is "win95" or "crt" or "mac84" ? 0.0 : 1.0, Math.Min(1, ((CornerRadius)x["CardRadius"]).TopLeft));
                Assert.Equal(style == "crt" ? Visibility.Visible : Visibility.Collapsed, (Visibility)x["Brackets"]);
                Assert.Equal(style == "mac84", Of(x, "BtnShadow").A > 0);
                Assert.Equal(style == "win95", Of(x, "BevelHi").A > 0 && Of(x, "BevelLo").A > 0);
                Assert.Equal(style == "mac84", x["WindowPattern"] is DrawingBrush);
            }
        });
    }

    [Fact]
    public void Разметка_берёт_цвета_темы_динамически()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Fixtures.RepoRoot, "src", "PcInfo.App"), "*.xaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(@"\Themes\") && !f.Contains(@"\obj\") && !f.Contains(@"\bin\")))
        {
            var text = File.ReadAllText(file);
            foreach (var key in new[] { "TextPrimary", "TextDim", "Accent", "AppBase", "GlassBg", "GlassBorder", "MenuBg", "WindowBg", "OverlayText" })
                Assert.DoesNotContain("{StaticResource " + key + "}", text);
            Assert.DoesNotContain("<DropShadowEffect", text);
        }
    }

    [Fact]
    public void Отчёт_картинкой_без_личного_и_нужного_размера()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness(Synthetic.Sources());
            try
            {
                var bmp = PcInfo.App.Views.ReportView.RenderPng(ui.Vm);
                Assert.Equal(1840, bmp.PixelWidth);
                Assert.InRange(bmp.PixelHeight, 600, 20000);
                ViewChecks.Save(bmp, "report");
                var card = new PcInfo.App.Views.ReportCard { DataContext = ui.Vm };
                Snapshot.Render(card, 920);
                var text = string.Join("\n", ViewChecks.Texts(card).Select(t => t.Text));
                Assert.Empty(Privacy.Find(text, Synthetic.Secrets));
                Assert.Contains("XPS 15 9530", text);
                Assert.Empty(Privacy.Find(ui.Vm.ReportText, Synthetic.Secrets));
            }
            finally { ui.Close(); }
        });
    }
}

/// <summary>
/// Память и устойчивость. Окно с данными собирается и разбирается 24 раза без роста памяти
/// и хэндлов. Рисуются страницы без полей ввода: WPF держит в памяти TextBox, нарисованный
/// без окна (проверено пробой: голый TextBox, 8 из 8 живы после GC) - это свойство пробы, а не
/// программы. Целиком окно со всеми страницами проверяет LaunchLaws: 20 настоящих запусков.
/// </summary>
// 13.12 q21: хэндлы и память всего процесса - только без параллельных классов (коллекция «memory»): в «wpf» рядом шли
// другие законы, и их потоки и окна давали ступеньки +16..+57 хэндлов посреди ряда (1218 -> 1360 при ровном хвосте).
[Collection("memory")]
public class StabilityLaws
{
    [Fact]
    public void Двадцать_окон_подряд_без_роста_памяти_и_хэндлов()
    {
        long Mem()
        {
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            return GC.GetTotalMemory(true);
        }
        // 12.12: каждое окно - отдельным заходом в поток WPF, между ними диспетчер доделывает фоновую работу (чистка слабых
        // подписок привязок): в одном заходе на 24 окна она не шла никогда, и «рост» был свойством пробы, а не программы
        var samples = new List<(long mem, int handles)>();
        for (var i = 0; i < 24; i++)
        {
            WpfRunner.Invoke(() =>
            {
                var ui = new UiHarness();
                foreach (var page in new[] { AppPage.Hardware, AppPage.Report }) ui.Render(page, 1280, 800);
                ui.Close();
                return 0;
            });
            WpfRunner.Invoke(() => { System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle); return 0; });
            samples.Add((WpfRunner.Invoke(Mem), Process.GetCurrentProcess().HandleCount));
        }
        var warm = samples[3];
        var last = samples[^1];
        Assert.True(last.mem - warm.mem < 25L << 20, $"память выросла на {(last.mem - warm.mem) >> 20} МБ: {string.Join(", ", samples.Select(s => s.mem >> 20))}");
        Assert.True(last.handles - warm.handles <= 10, $"хэндлы: {string.Join(", ", samples.Select(s => s.handles))}");
    }

    [Fact]
    public void Датчики_двух_часов_в_окне_не_копят_строки_и_точки()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var src = new PcInfo.Core.Demo.DemoSensorSource(17, gapChance: 0.1);
                for (var t = 200; t < 7400; t++) ui.Vm.Sensors.Apply(t, src.Read());
                Assert.Equal(PcInfo.Core.Demo.DemoSensorSource.Catalog.Length, ui.Vm.Sensors.Groups.Sum(g => g.Rows.Count));
                Assert.True(ui.Vm.Sensors.History.TotalPoints <= PcInfo.Core.Demo.DemoSensorSource.Catalog.Length * 600);
                Assert.NotNull(ui.Vm.Sensors.Selected);
                Assert.Equal(PcInfo.Core.Sensors.DeviceKind.Cpu, ui.Vm.Sensors.Selected!.Reading.DeviceKind);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Перегрев_в_окне_одно_предупреждение_на_эпизод()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var src = new PcInfo.Core.Demo.DemoSensorSource(3, heat: 0);
                var before = ui.Vm.Sensors.AlertCount;
                for (var t = 1000; t < 1100; t++) ui.Vm.Sensors.Apply(t, src.Read());
                Assert.Equal(before, ui.Vm.Sensors.AlertCount);
                src.Heat = 60; // процессор под 110 °C, видеокарта под 100
                for (var t = 1100; t < 1200; t++) ui.Vm.Sensors.Apply(t, src.Read());
                Assert.NotNull(ui.Vm.Sensors.AlertText);
                var during = ui.Vm.Sensors.AlertCount - before;
                Assert.InRange(during, 2, 5); // по одному на каждый перегретый датчик, не на каждый кадр
                src.Heat = -10;
                for (var t = 1200; t < 1300; t++) ui.Vm.Sensors.Apply(t, src.Read());
                Assert.Null(ui.Vm.Sensors.AlertText);
            }
            finally { ui.Close(); }
        });
    }

    [Fact]
    public void Пороги_из_полей_мусор_и_края()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                var s = ui.Vm.Sensors;
                s.CpuLimit = "абв";
                s.GpuLimit = "500";
                s.StorageLimit = "55,4";
                s.BoardLimit = "-1";
                s.ApplyLimits();
                Assert.Equal(new Thresholds(Thresholds.Default.Cpu, 120, 55, 30), ui.Vm.Settings.Limits);
                Assert.Equal("120", s.GpuLimit);
                Assert.Equal(ui.Vm.Settings.Limits, s.Monitor.Limits);
            }
            finally { ui.Close(); }
        });
    }
}
