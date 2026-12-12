using System.Windows.Input;
using System.ComponentModel;
using System.Diagnostics;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Settings;

namespace PcInfo.App;

public partial class MainWindow : Window
{
    /// <summary>Уже этой ширины окно перестраивается: навигация уходит наверх.</summary>
    public const double CompactWidth = 900;

    private readonly MainViewModel _vm;
    private readonly bool _persist;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _smoke;

    public MainWindow(MainViewModel vm, bool persistPlacement)
    {
        InitializeComponent();
        _vm = vm;
        _persist = persistPlacement;
        // Данные - корню, а не окну: законы вида раскладывают корень отдельно от окна.
        Root.DataContext = vm;
        PreviewKeyDown += OnKeys;
        // первое открытие: справка «Как пользоваться» уже открыта (окно в законах не показывается - там её нет)
        Loaded += (_, _) => { if (!_vm.HelpSeen) _vm.HelpOpen = true; };
        ReportPage.DataContext = vm;
        NavHardware.IsChecked = true;
        // Снег и иней - за карточками, но не под текстом, стоящим прямо на фоне окна (заголовок, навигация, шапка страницы).
        FxBack.AddHole(TitleBar);
        // навигация - по пунктам, а не всей колонкой: иначе под пустой колонкой иней обрывался ровной полосой
        foreach (var r in Nav.Children.OfType<RadioButton>()) FxBack.AddHole(r);
        FxBack.AddHole(PageHeader);
        Relabel();
        Loc.Instance.Changed += Relabel;
        var self = new WeakReference<Window>(this);
        vm.Gpu.SceneHostFactory = full => Views.TestsView.OpenScene(self.TryGetTarget(out var w) ? w : null, full);
        // Подписка слабая: окна проверок не показываются и не всегда получают Closed - статическое событие не должно их держать.
        var weak = new WeakReference<MainWindow>(this);
        Action? onTheme = null;
        onTheme = () => { if (weak.TryGetTarget(out var w)) w.RefreshFx(); else ThemeService.Changed -= onTheme; };
        ThemeService.Changed += onTheme;
        RefreshFx();
        vm.PropertyChanged += OnVmChanged;
        vm.Tasks.PropertyChanged += OnTasksChanged;
        vm.Sensors.Alert += _ => { if (!_smoke) SystemSounds.Exclamation.Play(); };
        // П-611 (В-23, «Вариант 2»): значок в трее только для оповещений о перегреве (выключатель в «Датчиках») и мини-окно
        Tray = new TrayAlerts(TrayFactory ?? (() => new WinTrayIcon()));
        Tray.Open += () => { _vm.Page = AppPage.Sensors; if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); };
        vm.Sensors.Alert += a => Tray.OnAlert(a, Loc.Instance.Lang);
        vm.Sensors.TrayAlertsChanged += on => Tray.Enabled = on && !_smoke;
        vm.Sensors.MiniRequested += OpenMini;
        Loaded += (_, _) => Tray.Enabled = vm.Sensors.TrayAlerts && !_smoke;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); vm.Toast = ""; };
        AddHandler(SensorsView.RestartAdminEvent, new RoutedEventHandler((_, _) => RestartAsAdmin()));
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
        StateChanged += (_, _) => OnStateChanged();
        Loaded += async (_, _) =>
        {
            vm.Sensors.Start();
            await vm.Hardware.LoadAsync();
        };
        SourceInitialized += (_, _) => { RestorePlacement(); RegisterHotkey(_vm.Search.HotkeyOn); };
        vm.Search.HotkeyChanged += RegisterHotkey;
        Closing += OnClosing;
    }

    public MainViewModel ViewModel => _vm;

    private AppPage? _shownPage;

    public static bool IsCompact(double width) => width < CompactWidth;

    /// <summary>Узкое окно: навигация строкой сверху; широкое - колонкой слева.</summary>
    public void ApplyLayout(double width)
    {
        var compact = IsCompact(width);
        // В узком окне у кнопок заголовка только значки (подписи - в подсказках), иначе они
        // наезжают на название программы.
        AdminText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ThemeName.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _vm.Tasks.Compact = compact;
        _vm.Folders.Compact = compact;
        FoldersPage.ApplyCompact(compact);
        SearchPage.ApplyCompact(compact);
        TasksPage.ApplyCompact(compact);
        if (compact)
        {
            NavColumn.Width = new GridLength(0);
            NavColumn.MinWidth = 0;
            NavRow.Height = GridLength.Auto;
            Grid.SetRow(Nav, 0);
            Grid.SetColumn(Nav, 0);
            Grid.SetColumnSpan(Nav, 2);
            Nav.Orientation = Orientation.Horizontal;
            Nav.Margin = new Thickness(0, 0, 0, 10);
            foreach (var r in Nav.Children.OfType<RadioButton>()) r.Margin = new Thickness(0, 0, 4, 4);
        }
        else
        {
            // П-617: колонка по самому длинному пункту, не меньше 208 (в «Макинтоше 84» и терминале шрифт шире - «Порты и устройства» резался)
            NavColumn.Width = GridLength.Auto;
            NavColumn.MinWidth = 208;
            NavRow.Height = new GridLength(0);
            Grid.SetRow(Nav, 1);
            Grid.SetColumnSpan(Nav, 1);
            Nav.Orientation = Orientation.Vertical;
            Nav.Margin = new Thickness(0, 0, 12, 0);
            foreach (var r in Nav.Children.OfType<RadioButton>()) r.Margin = new Thickness(0, 0, 0, 4);
        }
    }

    private void OnStateChanged()
    {
        // Развёрнутое окно с WindowChrome вылезает за экран на толщину рамки.
        Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Page): ShowPage(); break;
            case nameof(MainViewModel.Theme):
            case nameof(MainViewModel.IsAdmin): Relabel(); break;
            case nameof(MainViewModel.Toast):
                _toastTimer.Stop();
                if (!string.IsNullOrEmpty(_vm.Toast)) _toastTimer.Start();
                break;
        }
    }

    private void OnTasksChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TasksViewModel.AlwaysOnTop)) Topmost = _vm.Tasks.AlwaysOnTop;
    }

    private void OnNav(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<AppPage>(tag, out var page)) _vm.Page = page;
    }

    /// <summary>Показать страницу (тесты зовут напрямую).</summary>
    public void ShowPage()
    {
        OverviewPage.Visibility = _vm.Page == AppPage.Overview ? Visibility.Visible : Visibility.Collapsed;
        HardwarePage.Visibility = _vm.Page == AppPage.Hardware ? Visibility.Visible : Visibility.Collapsed;
        SensorsPage.Visibility = _vm.Page == AppPage.Sensors ? Visibility.Visible : Visibility.Collapsed;
        PortsPage.Visibility = _vm.Page == AppPage.Ports ? Visibility.Visible : Visibility.Collapsed;
        DiskPage.Visibility = _vm.Page == AppPage.Disk ? Visibility.Visible : Visibility.Collapsed;
        TasksPage.Visibility = _vm.Page == AppPage.Tasks ? Visibility.Visible : Visibility.Collapsed;
        FoldersPage.Visibility = _vm.Page == AppPage.Folders ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = _vm.Page == AppPage.Search ? Visibility.Visible : Visibility.Collapsed;
        TestsPage.Visibility = _vm.Page == AppPage.Tests ? Visibility.Visible : Visibility.Collapsed;
        ReportPage.Visibility = _vm.Page == AppPage.Report ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Visibility = _vm.Page is AppPage.Hardware or AppPage.Ports ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.Visibility = _vm.Page is AppPage.Hardware or AppPage.Ports ? Visibility.Visible : Visibility.Collapsed;
        var radio = _vm.Page switch
        {
            AppPage.Overview => NavOverview,
            AppPage.Sensors => NavSensors,
            AppPage.Ports => NavPorts,
            AppPage.Disk => NavDisk,
            AppPage.Tasks => NavTasks,
            AppPage.Folders => NavFolders,
            AppPage.Search => NavSearch,
            AppPage.Tests => NavTests,
            AppPage.Report => NavReport,
            _ => NavHardware,
        };
        if (radio.IsChecked != true) radio.IsChecked = true;
        if (_shownPage != _vm.Page)
        {
            _shownPage = _vm.Page;
            FrameworkElement page = _vm.Page switch
            {
                AppPage.Overview => OverviewPage, AppPage.Sensors => SensorsPage, AppPage.Ports => PortsPage, AppPage.Disk => DiskPage,
                AppPage.Tasks => TasksPage, AppPage.Folders => FoldersPage, AppPage.Search => SearchPage, AppPage.Tests => TestsPage,
                AppPage.Report => ReportPage, _ => HardwarePage,
            };
            Controls.PageTransition.Play(page, live: IsVisible && !_smoke);
        }
        Relabel();
    }

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        PageTitle.Text = Strings.T("Nav." + _vm.Page, lang);
        AdminText.Text = Strings.T(_vm.IsAdmin ? "Admin.Yes" : "Admin.No", lang);
        AdminButton.IsEnabled = !_vm.IsAdmin;
        AdminButton.ToolTip = AdminText.Text + ". " + Strings.T("Admin.Restart.Hint", lang);
        ThemeName.Text = ThemeCatalog.Name(_vm.Theme, lang);
        ThemeList.ItemsSource = ThemeCatalog.All.Select(t => new
        {
            t.Id,
            Name = (t.Id == _vm.Theme ? "✓ " : "") + ThemeCatalog.Name(t.Id, lang),
            Note = ThemeCatalog.Note(t.Id, lang),
            Swatch = ThemeSwatchFill(t.Id),
            SwatchBorder = ThemeSwatchBorder(t.Id),
        }).ToList();
        FxButton.Content = Strings.T(ThemeService.FxEnabled ? "Top.Fx.On" : "Top.Fx.Off", lang);
    }

    /// <summary>Мини-значок темы в списке тем (Алексей 12.12: «у всех не хватает мини иконки каждой темы»): квадрат
    /// с диагональю основа/акцент (AppBase/Accent) и рамкой цветом текста (TextPrimary) - из словаря САМОЙ темы.</summary>
    public static System.Windows.Media.Brush ThemeSwatchFill(string id)
    {
        var d = SwatchDict(id);
        var fill = new System.Windows.Media.LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 1) };
        fill.GradientStops.Add(new System.Windows.Media.GradientStop(((System.Windows.Media.SolidColorBrush)d["AppBase"]).Color, 0.5));
        fill.GradientStops.Add(new System.Windows.Media.GradientStop(((System.Windows.Media.SolidColorBrush)d["Accent"]).Color, 0.5));
        fill.Freeze();
        return fill;
    }
    public static System.Windows.Media.Brush ThemeSwatchBorder(string id) => (System.Windows.Media.SolidColorBrush)SwatchDict(id)["TextPrimary"];
    private static ResourceDictionary SwatchDict(string id)
    {
        if (!SwatchDicts.TryGetValue(id, out var d))
            SwatchDicts[id] = d = new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources/Themes/{id}.xaml") };
        return d;
    }
    private static readonly Dictionary<string, ResourceDictionary> SwatchDicts = new(StringComparer.Ordinal);

    /// <summary>Слои эффектов по текущей теме и выключателю (смена темы, эффектов, запуск).</summary>
    public void RefreshFx()
    {
        FxBack.Set(ThemeService.ActiveFx);
        FxFront.Set(ThemeService.ActiveFx);
        if (FxButton is not null) FxButton.Content = Strings.T(ThemeService.FxEnabled ? "Top.Fx.On" : "Top.Fx.Off", Loc.Instance.Lang);
    }

    private void OnFxToggle(object sender, RoutedEventArgs e) => _vm.ToggleFx();

    private void OnThemeButton(object sender, RoutedEventArgs e) => ThemePopup.IsOpen = !ThemePopup.IsOpen;

    private void OnThemePicked(object sender, RoutedEventArgs e)
    {
        ThemePopup.IsOpen = false;
        if (sender is Button { Tag: string id }) _vm.SetTheme(id);
    }

    /// <summary>
    /// Клавиши (задание 79): Ctrl+1..9, Ctrl+0 - страницы, F1 - справка, Esc - закрыть справку, F5 - обновить (на «Месте на
    /// диске» - сканировать), Ctrl+Shift+C - копировать страницу текстом.
    /// </summary>
    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>Обработать клавишу (законы зовут напрямую). Вернуть, обработана ли.</summary>
    public bool HandleKey(Key key, ModifierKeys mods)
    {
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        if (ctrl && !shift && PageOfKey(key) is { } page)
        {
            _vm.Page = page;
            ShowPage();
            return true;
        }
        if (key == Key.F && ctrl && !shift && _vm.Page == AppPage.Tasks) { TasksPage.FocusSearch(); return true; }
        if (key == Key.F && ctrl && !shift && _vm.Page == AppPage.Folders) { FoldersPage.FocusSearch(); return true; }
        if (key == Key.F && ctrl && !shift && _vm.Page == AppPage.Search) { SearchPage.FocusSearch(); return true; }
        if (key == Key.F1 && mods == ModifierKeys.None) { _vm.ToggleHelp(); return true; }
        if (key == Key.Escape && _vm.HelpOpen) { _vm.HelpOpen = false; return true; }
        if (key == Key.F5 && mods == ModifierKeys.None)
        {
            if (_vm.Page == AppPage.Disk) { if (!_vm.Disk.IsBusy) _ = _vm.Disk.ScanAsync(); }
            else if (_vm.Page == AppPage.Folders) _ = _vm.Folders.LoadAsync();
            else if (_vm.Page == AppPage.Search) { if (!_vm.Search.Busy) _ = _vm.Search.BuildAsync(); }
            else if (_vm.Page == AppPage.Tasks) _vm.Tasks.Refresh();
            else if (_vm.RefreshCommand.CanExecute(null)) _vm.RefreshCommand.Execute(null);
            return true;
        }
        if (ctrl && shift && key == Key.C && _vm.Page is AppPage.Hardware or AppPage.Ports) { OnCopy(this, new RoutedEventArgs()); return true; }
        return false;
    }

    /// <summary>Ctrl+1..9 и Ctrl+0 (десятая) - страницы по порядку; клавиш больше, чем страниц, - не наша.</summary>
    public static AppPage? PageOfKey(Key key)
    {
        int n;
        if (key is >= Key.D1 and <= Key.D9) n = key - Key.D1;
        else if (key is >= Key.NumPad1 and <= Key.NumPad9) n = key - Key.NumPad1;
        else if (key is Key.D0 or Key.NumPad0) n = 9;
        else return null;
        return n < Enum.GetValues<AppPage>().Length ? (AppPage)n : null;
    }

    private void OnCopy(object sender, RoutedEventArgs e) =>
        _vm.ShowToast(ClipboardText.Set(_vm.CurrentText()) ? Strings.T("Top.Copied", Loc.Instance.Lang) : Strings.F("Tests.Failed", Loc.Instance.Lang, "clipboard"));

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => RestartAsAdmin();

    private void RestartAsAdmin()
    {
        if (_vm.IsAdmin) return;
        try
        {
            Process.Start(new ProcessStartInfo(_vm.Services.ExePath) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (Win32Exception)
        {
            _vm.ShowToast(Strings.T("Admin.Restart.Failed", Loc.Instance.Lang));
        }
    }

    // ---- горячая клавиша вызова поиска (Ctrl+Alt+F), пока программа открыта ----

    private const int HotkeyId = 0x5043; // «PC»
    private HwndSource? _hwndSource;
    private bool _hotkeyOn;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private void RegisterHotkey(bool on)
    {
        if (_smoke) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (_hotkeyOn) { UnregisterHotKey(hwnd, HotkeyId); _hotkeyOn = false; }
        if (!on) return;
        _hwndSource ??= HwndSource.FromHwnd(hwnd);
        _hwndSource?.RemoveHook(HotkeyHook);
        _hwndSource?.AddHook(HotkeyHook);
        // MOD_ALT 1 | MOD_CONTROL 2 | MOD_NOREPEAT 0x4000; занята другой программой - просто не работает
        _hotkeyOn = RegisterHotKey(hwnd, HotkeyId, 0x0001 | 0x0002 | 0x4000, 0x46);
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0312 /* WM_HOTKEY */ || wParam.ToInt32() != HotkeyId) return IntPtr.Zero;
        handled = true;
        ShowSearch();
        return IntPtr.Zero;
    }

    /// <summary>Вызов окна поиска: развернуть, наверх, страница «Поиск файлов», курсор в поле.</summary>
    public void ShowSearch()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _vm.Page = AppPage.Search;
        ShowPage();
        Dispatcher.BeginInvoke(SearchPage.FocusSearch, DispatcherPriority.Input);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void RestorePlacement()
    {
        if (!_persist) return;
        var p = WindowPlacement.Restore(SettingsStore.LoadWindow(), SettingsStore.Screens(), Width, Height, MinWidth, MinHeight);
        Width = p.Width;
        Height = p.Height;
        if (p.Left is { } l && p.Top is { } t)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Трей оповещений о перегреве (законы подставляют фабрику без настоящего значка).</summary>
    public TrayAlerts Tray { get; }
    public static Func<ITrayIcon>? TrayFactory { get; set; }
    public Views.MiniSensorsWindow? Mini { get; private set; }

    /// <summary>Одно мини-окно на программу: повторное нажатие поднимает уже открытое.</summary>
    public void OpenMini()
    {
        if (Mini is not null) { Mini.Activate(); return; }
        Mini = new Views.MiniSensorsWindow(_vm.Sensors, persist: _persist);
        Mini.Closed += (_, _) => Mini = null;
        Mini.Show();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        Mini?.Close();
        Tray.Dispose();
        if (_persist)
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (double.IsFinite(r.Width) && r.Width > 0)
                SettingsStore.SaveWindow(new WindowPlacement.Placement(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized));
        }
        Detach();
        _vm.Dispose();
    }

    /// <summary>Отписаться от общих событий (язык - статический): иначе закрытое окно живёт вечно.</summary>
    public void Detach()
    {
        Loc.Instance.Changed -= Relabel;
        _vm.Search.HotkeyChanged -= RegisterHotkey;
        if (_hotkeyOn) { UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId); _hotkeyOn = false; }
        _hwndSource?.RemoveHook(HotkeyHook);
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Tasks.PropertyChanged -= OnTasksChanged;
        _toastTimer.Stop();
    }

    /// <summary>
    /// Проверка запуска (--smoke): собрать сведения, пройти все страницы с раскладкой и
    /// выйти. Окно при этом за краем экрана и без фокуса.
    /// </summary>
    public void RunSmokeAndExit()
    {
        _smoke = true;
        _vm.Search.AutoIndex = false; // проверка запуска не строит индекс дисков и не следит за ними
        var deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        deadline.Tick += (_, _) => Application.Current.Shutdown(2);
        deadline.Start();
        Loaded += async (_, _) =>
        {
            var sw = Stopwatch.StartNew();
            while (_vm.Hardware.Snapshot is null) await Task.Delay(100);
            Console.WriteLine($"smoke: hardware {sw.ElapsedMilliseconds} ms");
            await _vm.Ports.RefreshAsync();
            Console.WriteLine($"smoke: ports {sw.ElapsedMilliseconds} ms");
            await _vm.Sensors.TickAsync();
            Console.WriteLine($"smoke: sensors {sw.ElapsedMilliseconds} ms");
            foreach (var page in Enum.GetValues<AppPage>())
            {
                _vm.Page = page;
                UpdateLayout();
                await Task.Delay(50);
                Console.WriteLine($"smoke: page {page} {sw.ElapsedMilliseconds} ms");
            }
            var ok = _vm.Hardware.Sections.Count > 0;
            using (var self = Process.GetCurrentProcess())
                Console.WriteLine($"smoke: sections={_vm.Hardware.Sections.Count(s => s.Id != PcInfo.Core.Hardware.Drivers.SectionId)} drivers={_vm.Hardware.Sections.Count(s => s.Id == PcInfo.Core.Hardware.Drivers.SectionId)} usb={_vm.Ports.UsbRows.Count} ports={_vm.Ports.ListeningRows.Count} sensors={_vm.Sensors.History.SeriesCount} handles={self.HandleCount}");
            Close();
            Application.Current.Shutdown(ok ? 0 : 1);
        };
    }
}
