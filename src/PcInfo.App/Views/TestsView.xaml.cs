using System.IO;
using System.Windows;
using System.Windows.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

public partial class TestsView : UserControl
{
    public TestsView() => InitializeComponent();

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TestsViewModel vm) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = System.IO.Directory.Exists(vm.Folder) ? vm.Folder : null };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) vm.Folder = dlg.FolderName;
    }

    /// <summary>Итог полного прогона картинкой: свежая карточка шириной 720, в два раза чётче экрана.</summary>
    public static System.Windows.Media.Imaging.BitmapSource RenderPng(FullRunViewModel vm)
    {
        var card = new Border
        {
            Padding = new Thickness(20),
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("CardBg"),
            Child = new StackPanel { Children = { new TextBlock { Text = Strings.T("Full.ReportTitle", Loc.Instance.Lang), FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) }, new FullRunCard { DataContext = vm } } },
        };
        return Snapshot.Render(card, 720, null, 2);
    }

    private void Save(string name, string filter, Action<FullRunViewModel, string> write)
    {
        if (DataContext is not TestsViewModel { FullRun: { } vm }) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter, DefaultExt = Path.GetExtension(name) };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            write(vm, dlg.FileName);
            vm.Status = Strings.F("Report.Saved", Loc.Instance.Lang, Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.Status = Strings.F("Tests.Failed", Loc.Instance.Lang, ex.Message);
        }
    }

    private void OnSaveHtml(object sender, RoutedEventArgs e) => Save("pc-tests.html", "HTML|*.html", (vm, path) => vm.SaveHtml(path));

    private void OnSavePng(object sender, RoutedEventArgs e) => Save("pc-tests.png", "PNG|*.png", (vm, path) => Snapshot.SavePng(RenderPng(vm), path));
}
