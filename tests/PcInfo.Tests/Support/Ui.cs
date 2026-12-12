using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcInfo.App;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core.Bench;
using PcInfo.Core.Demo;
using PcInfo.Core.Hardware;
using PcInfo.Core.Ports;
using PcInfo.Core.Settings;
using PcInfo.Core.Sources;

namespace PcInfo.Tests.Support;

internal static class TestSetup
{
    /// <summary>Тесты не читают и не пишут настройки человека (%APPDATA%\PcInfo).</summary>
    [ModuleInitializer]
    public static void NoSettings() => SettingsStore.Folder = null;
}

/// <summary>Главное окно с поддельными данными, разложенное без показа.</summary>
internal sealed class UiHarness
{
    public MainWindow Window { get; }
    public MainViewModel Vm { get; }
    public FrameworkElement Root { get; }

    public static AppServices Services(HardwareSources hw, DemoSensorSource? sensors = null) =>
        new(() => hw, () => sensors ?? new DemoSensorSource(5), new DemoPortSource(), new DemoPortSource(), new DemoUsbSource(),
            new FakeBenchFileSystem(), () => false, "PcInfo.exe") { LiveSensors = false, Stats = () => new DemoSystemStats(), Gpu = new FakeGpuBench(), Video = new FakeVideoBench(),
              Drives = () => new[] { "C:\\", "D:\\" }, Env = _ => null, Tasks = new DemoTaskSource(), ProcControl = new FakeProcessControl(), TaskActions = new FakeTaskActions(),
              ShellBags = new DemoShellBags(), BagCleaner = new FakeBagCleaner(), FolderExists = DemoShellBags.Exists, IsRemovableRoot = DemoShellBags.Removable, BagBackupDir = @"D:\Temp\bags" }; // диск: без настоящих мест кеша и Корзины

    /// <summary>Собрать окно и наполнить все страницы (вызывать на WPF-потоке).</summary>
    static UiHarness() => PcInfo.App.Views.TestsView.OffscreenScenes = true; // окна сцен - за краем экрана

    public UiHarness(HardwareSources? hw = null, AppSettings? settings = null, Func<DateTime>? wallClock = null, bool demoResults = false)
    {
        hw ??= Fixtures.Sources("pc-home.json");
        var services = Services(hw) with { WallClock = wallClock ?? (() => new DateTime(2026, 10, 25, 14, 5, 0)) };
        Vm = new MainViewModel(services, settings ?? AppSettings.Default with { Language = PcInfo.App.Services.Loc.Instance.Lang })
            { ReportDate = new DateTime(2026, 10, 25) };
        Window = new MainWindow(Vm, persistPlacement: false);
        // Окно не показывается никогда: раскладывается и рисуется его содержимое. Корень
        // остаётся в окне, чтобы смена темы доходила до него, как в настоящей программе.
        Root = (FrameworkElement)Window.Content;
        Vm.Hardware.SetSnapshot(HardwareCollector.Collect(hw));
        Vm.Hardware.SetDrivers(PcInfo.Core.Demo.DemoDrivers.List(), PcInfo.Core.Sources.SourceStatus.Ok); // П-611: раздел драйверов во всех кадрах
        Vm.Sensors.Start();
        var demo = new DemoSensorSource(9);
        for (var i = 0; i < 150; i++) Vm.Sensors.Apply(i, demo.Read());
        var ports = new DemoPortSource();
        var usb = new DemoUsbSource();
        Vm.Ports.SetData(DeviceTree.Usb(usb.Devices()), PortList.Listening(ports, ports, PcInfo.App.Services.Loc.Instance.Lang), usb.FreePorts());
        Vm.Tests.Folder = @"D:\Temp"; // в кадрах README - не путь с именем пользователя
        Vm.Tests.DiskRows = TestsViewModel.DiskResultRows(new DiskResult(3.1e9, 3.4e9, 210e6, 70e6, 51000, 17000), PcInfo.App.Services.Loc.Instance.Lang);
        Vm.Tests.MemRows = TestsViewModel.MemResultRows(new MemResult(18e9, 25e9, 14e9, 82.5, 1L << 30, 0), PcInfo.App.Services.Loc.Instance.Lang);
        var lang = PcInfo.App.Services.Loc.Instance.Lang;
        Vm.Perf.ScoreRows = PerfViewModel.ScoreRowsOf(new[]
        {
            new ScoreResult("int", 1012, 12450, 1.1, 0.6), new ScoreResult("float", 998, 10870, 1.8, 0.9),
            new ScoreResult("deflate", 1005, 9800, 2.4, 3.1), new ScoreResult("aes", 1001, 6100, 1.9, 4.4),
            new ScoreResult("sha256", 997, 14100, 0.9, 1.2), new ScoreResult("sort", 1003, 10400, 2.2, 1.9),
        }, lang);
        Vm.Perf.CacheRows = PerfViewModel.CacheRowsOf(new[]
        {
            new CacheResult("L1", 16384, 3.1e11, 1.6e11, 1.5e11, 0.9), new CacheResult("L2", 2L << 20, 1.2e11, 7e10, 8e10, 2.6),
            new CacheResult("L3", 16L << 20, 6e10, 4e10, 4.5e10, 10.2), new CacheResult("RAM", 512L << 20, 2.4e10, 1.9e10, 1.7e10, 78.5),
        }, lang);
        Vm.Perf.StabilityRows = PerfViewModel.StabilityRowsOf(new StabilityResult(4L << 30, 2, 0, 38, false), lang);
        Vm.Perf.LatencyRows = PerfViewModel.LatencyRowsOf(new LatencyResult(0.42, 1.31, 2.05, 3, 412, 8), false, lang);
        if (demoResults)
        {
            // прошлый (из «файла») и этот прогон каждого теста - таблицы и карточка общего балла заполнены
            var recs = DemoBench.Records(new DateTime(2026, 12, 12, 14, 5, 0));
            foreach (var r in recs) Vm.BenchHistory.Add(r);
            Vm.FullRun.RefreshCard();
        }
        Vm.RebuildReport();
    }

    /// <summary>
    /// После смены темы: Application рассылает новые ресурсы только своим окнам, а корень
    /// у нас без окна - пересобираем его ссылки на ресурсы так, как это сделало бы окно.
    /// </summary>
    public void RefreshResources() => Root.Resources = new ResourceDictionary();

    public void ApplyTheme(string id)
    {
        PcInfo.App.Services.ThemeService.Apply(id);
        RefreshResources();
    }

    public RenderTargetBitmap Render(AppPage page, double width, double height)
    {
        Vm.Page = page;
        Window.ShowPage();
        // Корень живёт в окне, и раскладка окна (по его Width/Height) идёт вместе с нашей:
        // размер окна - тот же, что у снимка, иначе после смены узкого на широкое кнопки
        // заголовка раскладывались по старому размеру.
        Window.Width = width;
        Window.Height = height;
        Window.ApplyLayout(width);
        // Окно не показано, и диспетчер раскладки не доходит до его содержимого сам: помечаем
        // всё дерево, как это сделала бы раскладка показанного окна после смены видимости.
        var stack = new Stack<DependencyObject>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is UIElement u) u.InvalidateMeasure();
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
        return PcInfo.App.Services.Snapshot.Render(Root, width, height);
    }

    /// <summary>
    /// Закрыть окно: оно ни разу не показывалось, но живёт в Application.Windows, пока его
    /// не закроют (без этого закон «20 окон» видел рост памяти на 2 МБ за окно).
    /// </summary>
    public void Close() => Window.Close();
}

/// <summary>Законы вида по нарисованному: кегль, контраст, обрезка, наложения, ключи вместо текста.</summary>
internal static class ViewChecks
{
    public sealed record TextInfo(TextBlock Block, Rect Bounds, string Text);

    public static bool Shown(DependencyObject e, DependencyObject root)
    {
        for (var d = e; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is UIElement u && (u.Visibility != Visibility.Visible || u.Opacity <= 0.01)) return false;
            if (d == root) return true;
        }
        return true;
    }

    /// <summary>Видимая область элемента: пересечение с окнами прокрутки предков.</summary>
    public static Rect Viewport(FrameworkElement e, FrameworkElement root)
    {
        var r = e.TransformToAncestor(root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
        var clip = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        for (var d = VisualTreeHelper.GetParent(e); d is not null && d != root; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollContentPresenter sp)
                clip.Intersect(sp.TransformToAncestor(root).TransformBounds(new Rect(0, 0, sp.ActualWidth, sp.ActualHeight)));
        r.Intersect(clip);
        return r;
    }

    private static bool IsInside(DependencyObject d, DependencyObject outer)
    {
        for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p)) if (p == outer) return true;
        return false;
    }

    public static List<TextInfo> Texts(FrameworkElement root)
    {
        var list = new List<TextInfo>();
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is UIElement u && u.Visibility != Visibility.Visible) continue;
            if (d is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text) && tb.ActualWidth > 0 && Shown(tb, root))
            {
                var vp = Viewport(tb, root);
                if (!vp.IsEmpty && vp.Width > 1 && vp.Height > 1) list.Add(new TextInfo(tb, vp, tb.Text));
            }
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
        return list;
    }

    public static double Luminance(Color c)
    {
        static double Ch(byte v)
        {
            var x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static Color Blend(Color fg, Color bg)
    {
        var a = fg.A / 255.0;
        return Color.FromRgb((byte)(fg.R * a + bg.R * (1 - a)), (byte)(fg.G * a + bg.G * (1 - a)), (byte)(fg.B * a + bg.B * (1 - a)));
    }

    /// <summary>Самый частый цвет пикселей прямоугольника (фон под текстом).</summary>
    public static Color Background(byte[] px, int stride, int w, int h, Rect r)
    {
        var counts = new Dictionary<int, int>();
        int x0 = Math.Max(0, (int)r.X), y0 = Math.Max(0, (int)r.Y), x1 = Math.Min(w, (int)Math.Ceiling(r.Right)), y1 = Math.Min(h, (int)Math.Ceiling(r.Bottom));
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var i = y * stride + x * 4;
                var key = ((px[i + 2] >> 2) << 12) | ((px[i + 1] >> 2) << 6) | (px[i] >> 2);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        if (counts.Count == 0) return Colors.Black;
        var best = counts.MaxBy(kv => kv.Value).Key;
        return Color.FromRgb((byte)(((best >> 12) & 63) << 2), (byte)(((best >> 6) & 63) << 2), (byte)((best & 63) << 2));
    }

    /// <summary>Проблемы вида; <paramref name="only"/> - проверять только тексты внутри этого элемента (слой поверх страницы).</summary>
    public static List<string> Problems(FrameworkElement root, BitmapSource bmp, string where, FrameworkElement? only = null)
    {
        var problems = new List<string>();
        var texts = only is null ? Texts(root) : Texts(root).Where(t => IsInside(t.Block, only)).ToList();
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bmp.CopyPixels(px, stride, 0);
        var keyLike = new System.Text.RegularExpressions.Regex(@"^[A-Z][A-Za-z]+\.[A-Z][A-Za-z0-9.]+$");

        foreach (var t in texts)
        {
            var tb = t.Block;
            if (tb.FontSize < 13 - 0.01) problems.Add($"{where}: кегль {tb.FontSize} у «{t.Text}»");
            if (keyLike.IsMatch(t.Text)) problems.Add($"{where}: ключ вместо текста «{t.Text}»");
            // Обрезка: однострочный текст уже, чем ему нужно, или вылезает за окно.
            // DesiredSize включает поля (Margin) - их вычитаем.
            // 12.12 П-617: DesiredSize обрезается доступным местом (MeasureCore) - «Порты и устройства» в «Макинтоше 84»
            // резался, а закон молчал; ширину текста считаем сами по шрифту.
            var need = Math.Max(tb.DesiredSize.Width - tb.Margin.Left - tb.Margin.Right, TextWidth(tb));
            if (tb.TextWrapping == TextWrapping.NoWrap && need > tb.ActualWidth + 1 && tb.TextTrimming == TextTrimming.None)
                problems.Add($"{where}: обрезан «{t.Text}» ({need:F0} > {tb.ActualWidth:F0})");
            else if (tb.TextTrimming == TextTrimming.None && ClippedBy(tb, root) is { } by)
                problems.Add($"{where}: «{t.Text}» срезан справа местом предка ({by})");
            var full = tb.TransformToAncestor(root).TransformBounds(new Rect(0, 0, tb.ActualWidth, tb.ActualHeight));
            if (full.Right > root.ActualWidth + 1) problems.Add($"{where}: «{t.Text}» за правым краем окна");
            // Контраст по нарисованному фону.
            // Значки шрифта значков - не текст, их контраст проверяет закон тем.
            var icon = tb.FontFamily.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase);
            if (!icon && tb.Foreground is SolidColorBrush fg && t.Bounds.Width >= 4 && t.Bounds.Height >= 8)
            {
                var bg = Background(px, stride, w, h, t.Bounds);
                var ratio = Contrast(Blend(fg.Color, bg), bg);
                var large = tb.FontSize >= 18.66 || (tb.FontSize >= 14 && tb.FontWeight.ToOpenTypeWeight() >= 600);
                var minimum = large ? 3.0 : 4.5;
                if (ratio < minimum) problems.Add($"{where}: контраст {ratio:F2} < {minimum} у «{t.Text}» ({fg.Color} на {bg})");
            }
        }

        // Слово, разорванное переносом («Проток / ол»): текст без пробелов в несколько строк.
        foreach (var t in texts)
        {
            var tb = t.Block;
            if (tb.TextWrapping != TextWrapping.NoWrap && !t.Text.Contains(' ') && t.Text.Length > 3
                && tb.DesiredSize.Height - tb.Margin.Top - tb.Margin.Bottom > tb.FontSize * tb.FontFamily.LineSpacing * 1.6)
                problems.Add($"{where}: слово разорвано переносом «{t.Text}»");
        }

        // Кнопка поверх чужого текста (заголовок окна под кнопками в узком окне).
        var buttons = new List<(System.Windows.Controls.Primitives.ButtonBase B, Rect R)>();
        var st = new Stack<DependencyObject>();
        st.Push(only ?? root);
        while (st.Count > 0)
        {
            var d = st.Pop();
            if (d is UIElement u && u.Visibility != Visibility.Visible) continue;
            if (d is System.Windows.Controls.Primitives.ButtonBase b && b.ActualWidth > 0 && Shown(b, root))
                buttons.Add((b, Viewport(b, root)));
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) st.Push(VisualTreeHelper.GetChild(d, i));
        }
        foreach (var t in texts)
            foreach (var (b, r) in buttons)
            {
                if (r.IsEmpty || t.Block.IsDescendantOf(b) || b.IsDescendantOf(t.Block)) continue;
                var x = t.Bounds;
                x.Intersect(r);
                if (!x.IsEmpty && x.Width * x.Height > 6) problems.Add($"{where}: кнопка поверх текста «{t.Text}»");
            }

        // Наложения: два видимых текста не должны пересекаться.
        for (var i = 0; i < texts.Count; i++)
            for (var j = i + 1; j < texts.Count; j++)
            {
                var a = texts[i].Bounds;
                a.Intersect(texts[j].Bounds);
                if (!a.IsEmpty && a.Width * a.Height > 6)
                    problems.Add($"{where}: «{texts[i].Text}» наложен на «{texts[j].Text}»");
            }
        return problems;
    }

    /// <summary>
    /// Кто из предков (до <paramref name="upTo"/> или окна прокрутки) обрезает текст справа: его место в раскладке уже
    /// текста (StackPanel в узкой ячейке режет последние буквы, а сам текст «полный»). Нет такого - null.
    /// </summary>
    public static string? ClippedBy(FrameworkElement e, DependencyObject upTo)
    {
        for (var d = VisualTreeHelper.GetParent(e); d is not null && d != upTo; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollContentPresenter or ScrollViewer) return null;
            if (d is not FrameworkElement p || p.ActualWidth <= 0) continue;
            var r = e.TransformToAncestor(p).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            // элемент, которому дали меньше места, чем он просил, рисуется своего размера, но с обрезкой раскладки
            var limit = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(p) is { } g && !g.Bounds.IsEmpty ? g.Bounds.Right
                : p.ClipToBounds ? p.ActualWidth : double.PositiveInfinity;
            if (r.Right > limit + 1.5) return $"{p.GetType().Name} {limit:0} < {r.Right:0}";
        }
        return null;
    }

    /// <summary>Ширина текста одной строкой этим шрифтом (без ограничений раскладки) плюс внутренние поля.</summary>
    public static double TextWidth(TextBlock tb)
    {
        if (tb.Inlines.Count > 1) return 0; // составной текст (Run с разным шрифтом) - не считаем
        var ft = new FormattedText(tb.Text, System.Globalization.CultureInfo.CurrentUICulture, tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(tb), 1.0);
        // запас 2 px: разметка округляет ширину по пикселям иначе, чем FormattedText
        return ft.WidthIncludingTrailingWhitespace + tb.Padding.Left + tb.Padding.Right - 2;
    }

    public static void Save(BitmapSource bmp, string name)
    {
        var dir = Environment.GetEnvironmentVariable("PCINFO_SHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        PcInfo.App.Services.Snapshot.SavePng(bmp, Path.Combine(dir, name + ".png"));
    }
}
