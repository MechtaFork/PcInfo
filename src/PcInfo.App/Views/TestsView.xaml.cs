using System.Windows;
using System.Windows.Controls;
using PcInfo.App.ViewModels;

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
}
