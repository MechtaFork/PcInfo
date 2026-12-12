using System.IO;
using System.Windows;
using System.Windows.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

public partial class TestsView : UserControl
{
    public TestsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is TestsViewModel old) old.PropertyChanged -= OnVmChanged;
            if (e.NewValue is TestsViewModel vm) { vm.PropertyChanged += OnVmChanged; ApplyTab(); }
        };
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TestsViewModel.Tab)) ApplyTab();
    }

    /// <summary>Показать карточки раздела выбранной вкладки (этап 10).</summary>
    public void ApplyTab()
    {
        if (DataContext is not TestsViewModel vm) return;
        foreach (var (name, tab) in TestsViewModel.SectionTab)
            if (FindName(name) is FrameworkElement e) e.Visibility = tab == vm.Tab ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Окно сцены видеокарты: владелец - окно программы; в проверках без экрана - за краем экрана.</summary>
    public static bool OffscreenScenes { get; set; }

    /// <summary>Открыть окно сцены поверх окна программы <paramref name="owner"/> (ставит MainWindow в модель видеокарты).</summary>
    public static SceneWindow OpenScene(Window? owner, bool fullScreen)
    {
        var w = new SceneWindow(fullScreen, OffscreenScenes);
        if (owner is { IsVisible: true } && !OffscreenScenes) w.Owner = owner;
        return w.Open();
    }

    private void OnChooseVideo(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TestsViewModel { Video: { } vm }) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Strings.T("Video.Filter", Loc.Instance.Lang) + "|*.mp4;*.mkv;*.mov;*.m4v;*.ts" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) vm.SourcePath = dlg.FileName;
    }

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
