using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

/// <summary>
/// Страница «Диспетчер задач» (этап 12). Щелчок по строке - выбрать, по стрелке или двойной - раскрыть приложение;
/// Del - снять задачу, Enter - раскрыть, Ctrl+F - поиск. Подтверждения - MessageBox с «Нет» по умолчанию.
/// </summary>
public partial class TasksView : UserControl
{
    public TasksView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm)
                vm.Confirm = text => MessageBox.Show(Window.GetWindow(this)!, text, Strings.T("Nav.Tasks", Loc.Instance.Lang),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        };
        // в узком окне правые колонки прячутся, а не налезают на имя
        Table.SizeChanged += (_, e) => Vm?.SetAvailableWidth(e.NewSize.Width - 20);
        // стрелки клавиатуры двигают выбор - действия идут за ним
        Table.SelectionChanged += (_, _) =>
        {
            if (Table.SelectedItem is TaskRowVm r && Vm is { } vm && !ReferenceEquals(vm.Selected, r)) vm.Pick(r);
        };
    }

    private TasksViewModel? Vm => DataContext as TasksViewModel;

    /// <summary>Ширина таблицы без показа окна (законы вида): та же, что даст раскладка.</summary>
    public void SyncWidth()
    {
        if (Table.ActualWidth > 0) Vm?.SetAvailableWidth(Table.ActualWidth - 20);
    }

    /// <summary>Узкое окно: карточка инструментов плотнее, чтобы под ней было видно строки таблицы.</summary>
    public void ApplyCompact(bool compact)
    {
        ToolCard.Padding = compact ? new Thickness(12, 8, 12, 2) : new Thickness(16, 14, 16, 14);
        ToolCard.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 12);
    }

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void OnRow(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not TaskRowVm row) return;
        if (row.IsHeader) return;
        if (row.CanExpand && (e.ClickCount >= 2 || e.GetPosition((IInputElement)sender).X < row.Indent + 24)) vm.Toggle(row);
        vm.Pick(row);
        Table.SelectedItem = row;
        e.Handled = true;
    }

    private void OnTableKey(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (Table.SelectedItem is TaskRowVm r && !ReferenceEquals(vm.Selected, r)) vm.Pick(r);
        switch (e.Key)
        {
            case Key.Delete when vm.HasProcSelection:
                vm.TryEndTask();
                e.Handled = true;
                break;
            case Key.Enter or Key.Right or Key.Left when vm.Selected is { CanExpand: true } row && (e.Key == Key.Enter || row.IsExpanded == (e.Key == Key.Left)):
                vm.Toggle(row);
                e.Handled = true;
                break;
        }
    }

    private void OnRunKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Vm is { } vm) { vm.TryRunTask(); e.Handled = true; }
        if (e.Key == Key.Escape && Vm is { } v2) { v2.RunOpen = false; e.Handled = true; }
    }

    private void OnCloseAffinity(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.AffinityOpen = false;
    }
}
