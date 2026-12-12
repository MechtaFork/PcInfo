using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

/// <summary>
/// Страница «История папок» (этап 13). Щелчок - подробности, по стрелке или двойной - свернуть ветку, Enter - то же,
/// Del - очистить запись (с подтверждением и копией .reg), Ctrl+F - поиск.
/// </summary>
public partial class FoldersView : UserControl
{
    public FoldersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm)
                vm.Confirm = text => MessageBox.Show(Window.GetWindow(this)!, text, Strings.T("Nav.Folders", Loc.Instance.Lang),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        };
        Table.SelectionChanged += (_, _) =>
        {
            if (Table.SelectedItem is FolderRowVm r && Vm is { } vm && !ReferenceEquals(vm.Selected, r)) vm.Pick(r);
        };
    }

    private FoldersViewModel? Vm => DataContext as FoldersViewModel;

    /// <summary>Узкое окно: карточки плотнее, подробности ниже, строка итога прячется - видно строки таблицы.</summary>
    public void ApplyCompact(bool compact)
    {
        ToolCard.Padding = compact ? new Thickness(12, 8, 12, 2) : new Thickness(16, 14, 16, 14);
        ToolCard.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 12);
        // широкое окно - подробности справа от таблицы, узкое - под ней и ниже
        Grid.SetRow(DetailCard, compact ? 3 : 2);
        Grid.SetColumn(DetailCard, compact ? 0 : 1);
        Grid.SetColumnSpan(DetailCard, compact ? 2 : 1);
        DetailCard.Width = compact ? double.NaN : 430;
        DetailCard.MaxHeight = compact ? 96 : double.PositiveInfinity;
        DetailCard.Margin = compact ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        StatusText.MaxHeight = compact ? 0 : double.PositiveInfinity;
    }

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void OnRow(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not FolderRowVm row) return;
        if (row.CanExpand && (e.ClickCount >= 2 || e.GetPosition((IInputElement)sender).X < row.Indent + 24)) vm.Toggle(row);
        vm.Pick(row);
        Table.SelectedItem = row;
        e.Handled = true;
    }

    private void OnTableKey(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || vm.Selected is not { } row) return;
        if (e.Key == Key.Enter && row.CanExpand) { vm.Toggle(row); e.Handled = true; }
        else if (e.Key == Key.Delete && vm.CanClean) { vm.Clean(); e.Handled = true; }
    }

    private void OnOpenHive(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var d = new OpenFileDialog { Title = Strings.T("Bag.OpenHive", Loc.Instance.Lang), Filter = "NTUSER.DAT, UsrClass.dat|*.dat;*.DAT|*.*|*.*" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            using var fs = new FileStream(d.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[fs.Length];
            fs.ReadExactly(data);
            vm.AddHive(data, Path.GetFileName(d.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.Status = Strings.F("Bag.HiveLocked", Loc.Instance.Lang, ex.Message);
        }
    }

    private void Save(string name, string filter, Func<FoldersViewModel, string> make)
    {
        if (Vm is not { } vm) return;
        var d = new SaveFileDialog { FileName = name, Filter = filter };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(d.FileName, make(vm), new System.Text.UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.Status = ex.Message; }
    }

    private void OnCsv(object sender, RoutedEventArgs e) => Save("folder-history.csv", "CSV|*.csv", vm => vm.ExportCsv());

    private void OnHtml(object sender, RoutedEventArgs e) => Save("folder-history.html", "HTML|*.html", vm => vm.ExportHtml());

    private void OnJson(object sender, RoutedEventArgs e) => Save("folder-history.json", "JSON|*.json", vm => vm.ExportJson());
}
