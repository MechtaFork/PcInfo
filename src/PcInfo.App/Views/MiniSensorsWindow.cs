using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;
using PcInfo.Core.Sensors;
using PcInfo.Core.Settings;

namespace PcInfo.App.Views;

/// <summary>
/// П-611, ответ Алексея на В-23 (12.12, «Вариант 2»): мини-окно датчиков поверх игр по кнопке «Мини-окно поверх игр»
/// в «Датчиках». Без рамки, поверх всех окон, не в панели задач; перетаскивается мышью, закрывается крестиком или Esc;
/// место запоминается (mini.txt). Строки - MiniSensors.Pick по тому же кадру, что и «Датчики» (опрос один на всё);
/// горячее - цветом предупреждения темы. Цвета - из словаря темы (DynamicResource), как у главного окна.
/// </summary>
public sealed class MiniSensorsWindow : Window
{
    private readonly SensorsViewModel _vm;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _close = new() { Content = "✕", Width = 26, Height = 26, Padding = new Thickness(0), Focusable = false };
    private IReadOnlyList<SensorReading> _last = Array.Empty<SensorReading>();
    private readonly bool _persist;

    public IReadOnlyList<MiniRow> Rows { get; private set; } = Array.Empty<MiniRow>();

    public MiniSensorsWindow(SensorsViewModel vm, bool persist = true)
    {
        _vm = vm;
        _persist = persist;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        MinWidth = 200;
        SetResourceReference(BackgroundProperty, "MenuBg");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        SetResourceReference(BorderBrushProperty, "GlassBorderStrong");
        BorderThickness = new Thickness(1);
        _close.SetResourceReference(StyleProperty, "PillButton");
        _close.Click += (_, _) => Close();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_close, Dock.Right);
        head.Children.Add(_close);
        head.Children.Add(_title);
        var root = new StackPanel { Margin = new Thickness(12, 8, 10, 10) };
        root.Children.Add(head);
        root.Children.Add(_rows);
        Content = root;
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button) try { DragMove(); } catch (InvalidOperationException) { } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // место - через тот же разбор, что у главного окна: на отключённом мониторе окно не потеряется
        var saved = persist ? SettingsStore.LoadMini() : null;
        var p = saved is null ? null : WindowPlacement.Restore(saved, SettingsStore.Screens(), 220, 160, 200, 120);
        if (p is { Left: double l, Top: double t }) { WindowStartupLocation = WindowStartupLocation.Manual; Left = l; Top = t; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _vm.Applied += OnFrame;
        Loc.Instance.Changed += Relabel;
        Closed += (_, _) =>
        {
            _vm.Applied -= OnFrame;
            Loc.Instance.Changed -= Relabel;
            if (_persist && double.IsFinite(Left) && double.IsFinite(Top)) SettingsStore.SaveMini(new WindowPlacement.Placement(Left, Top, ActualWidth, ActualHeight, false));
        };
        Relabel();
    }

    private void OnFrame(double t, IReadOnlyList<SensorReading> frame) { _last = frame; Render(); }

    private void Relabel()
    {
        var lang = Loc.Instance.Lang;
        Title = "PcInfo - " + Strings.T("Mini.Title", lang);
        _title.Text = Strings.T("Mini.Title", lang);
        _close.ToolTip = Strings.T("Mini.Close", lang);
        Render();
    }

    /// <summary>Перерисовать по последнему кадру (законы зовут напрямую).</summary>
    public void Show(IReadOnlyList<SensorReading> frame) { _last = frame; Render(); }

    private void Render()
    {
        Rows = _vm.MiniRows(_last);
        _rows.Children.Clear();
        if (Rows.Count == 0)
        {
            var empty = new TextBlock { Text = Strings.T("Mini.Empty", Loc.Instance.Lang), Opacity = 0.8 };
            _rows.Children.Add(empty);
            return;
        }
        foreach (var r in Rows)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = r.Label, Margin = new Thickness(0, 0, 16, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            var value = new TextBlock { Text = r.Value, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right, Tag = r.Key };
            if (r.Hot) value.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            Grid.SetColumn(value, 1);
            g.Children.Add(label);
            g.Children.Add(value);
            _rows.Children.Add(g);
        }
    }
}
