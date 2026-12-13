using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

public partial class DiskView : UserControl
{
    public DiskView()
    {
        InitializeComponent();
        Map.Hovered += n => Vm?.Hover(n);
        Map.Opened += n => Vm?.Zoom(n);
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm) vm.Confirm = text => MessageBox.Show(Window.GetWindow(this)!, text, Strings.T("Disk.Junk", Loc.Instance.Lang),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        };
    }

    private DiskViewModel? Vm => DataContext as DiskViewModel;

    private void OnFolder(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = Strings.T("Disk.Folder", Loc.Instance.Lang) };
        if (d.ShowDialog(Window.GetWindow(this)) == true) Vm?.UseFolder(d.FolderName);
    }

    private void Save(string name, string filter, Func<DiskViewModel, string?> make)
    {
        if (Vm is not { } vm || make(vm) is not { } text) return;
        var d = new SaveFileDialog { FileName = name, Filter = filter };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(d.FileName, text, new System.Text.UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.Status = ex.Message; }
    }

    private void OnExportCsv(object sender, RoutedEventArgs e) => Save("pc-disk.csv", "CSV|*.csv", vm => vm.ExportCsv());

    private void OnExportHtml(object sender, RoutedEventArgs e) => Save("pc-disk.html", "HTML|*.html", vm => vm.ExportHtml());

    // щелчок по стрелке - раскрыть, по строке - выбрать (карта подсвечивает), двойной - открыть папку на карте
    private void OnTreeRow(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not DirRow row) return;
        if (e.ClickCount >= 2) { vm.Zoom(row.Node); vm.Pick(row); }
        else if (e.GetPosition((IInputElement)sender).X < row.Indent + 30) vm.Toggle(row);
        else vm.Pick(row);
        e.Handled = true;
    }
}
