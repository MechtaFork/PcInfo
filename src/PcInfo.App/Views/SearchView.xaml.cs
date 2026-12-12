using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

/// <summary>
/// Страница «Поиск файлов» (этап 14). Ввод - поиск сразу; Enter в поле - запомнить и перейти к результатам; стрелка вниз -
/// к результатам. В таблице: Enter / двойной щелчок - открыть, Ctrl+Enter - папка, Del - в Корзину, Ctrl+Shift+C - путь,
/// правая кнопка - меню Проводника, перетаскивание - файл в другую программу.
/// </summary>
public partial class SearchView : UserControl
{
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp" };
    private Point _down;
    private bool _maybeDrag;

    public SearchView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SearchViewModel old) old.PropertyChanged -= OnVmChanged;
            if (Vm is not { } vm) return;
            vm.PropertyChanged += OnVmChanged;
            vm.Compact = _compact;
            vm.Confirm = text => MessageBox.Show(Window.GetWindow(this)!, text, Strings.T("Nav.Search", Loc.Instance.Lang),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        };
        Table.SelectionChanged += (_, _) =>
        {
            if (Table.SelectedItem is SearchRowVm r && Vm is { } vm && !ReferenceEquals(vm.Selected, r)) vm.Pick(r);
        };
        // не LayoutUpdated: его держит общий менеджер раскладки - закрытые окна оставались в памяти (закон 20 окон, 12.12)
        Search.SizeChanged += (_, _) => AlignHint();
        Search.IsVisibleChanged += (_, _) => AlignHint();
        Unloaded += (_, _) => { if (Vm is { } vm) vm.PropertyChanged -= OnVmChanged; };
        Loaded += (_, _) => { if (Vm is { } vm) { vm.PropertyChanged -= OnVmChanged; vm.PropertyChanged += OnVmChanged; } };
    }

    private SearchViewModel? Vm => DataContext as SearchViewModel;

    /// <summary>Заглушка «Искать…» - ровно там, где начнётся текст (у каждой темы свои внутренние поля поля ввода).</summary>
    public void AlignHint()
    {
        if (Search.Template?.FindName("PART_ContentHost", Search) is not FrameworkElement host || !host.IsVisible && host.ActualWidth == 0) return;
        var x = host.TranslatePoint(new Point(0, 0), Search).X + 2; // 2 - отступ текста внутри поля Windows
        if (Math.Abs(SearchHint.Margin.Left - x) > 0.5) SearchHint.Margin = new Thickness(x, 0, 0, 0);
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchViewModel.Selected)) ShowImage();
    }

    /// <summary>Картинка в предпросмотре: уменьшенная копия, файл не держится открытым.</summary>
    private void ShowImage()
    {
        PreviewImage.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        if (Vm?.Selected is not { IsDir: false } r || !ImageExt.Contains(Path.GetExtension(r.Path))) return;
        try
        {
            var fi = new FileInfo(r.Path);
            if (!fi.Exists || fi.Length > 40L << 20) return;
            var bmp = new BitmapImage();
            using (var s = new FileStream(r.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 320;
                bmp.StreamSource = s;
                bmp.EndInit();
            }
            bmp.Freeze();
            PreviewImage.Source = bmp;
            PreviewImage.Visibility = Visibility.Visible;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException) { }
    }

    /// <summary>Узкое окно: подробности под таблицей, колонки папки, создания и атрибутов прячутся.</summary>
    private bool _compact;

    public void ApplyCompact(bool compact)
    {
        _compact = compact;
        AlignHint();
        if (Vm is { } vm) vm.Compact = compact;
        ToolCard.Padding = compact ? new Thickness(12, 8, 12, 8) : new Thickness(16, 14, 16, 14);
        ToolCard.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 12);
        HFolder.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        HCreated.Width = new GridLength(compact ? 0 : 150);
        HAttr.Width = new GridLength(compact ? 0 : 84);
        // узкое окно: подробностей нет - строкам нужна вся высота; действия - Enter, Ctrl+Enter, Del и правая кнопка
        DetailCard.MaxWidth = compact ? 0 : double.PositiveInfinity;
        DetailCard.Margin = compact ? new Thickness(0) : new Thickness(12, 0, 0, 0);
    }

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter) { vm.Remember(); FocusTable(); e.Handled = true; }
        else if (e.Key == Key.Down && vm.Results.Count > 0) { FocusTable(); e.Handled = true; }
    }

    private void FocusTable()
    {
        if (Table.Items.Count == 0) return;
        if (Table.SelectedIndex < 0) Table.SelectedIndex = 0;
        Table.UpdateLayout();
        (Table.ItemContainerGenerator.ContainerFromIndex(Table.SelectedIndex) as ListBoxItem)?.Focus();
    }

    private void OnTableKey(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || vm.Selected is null) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Enter && ctrl) { vm.Remember(); vm.OpenFolder(); e.Handled = true; }
        else if (e.Key == Key.Enter) { vm.Remember(); vm.Open(); e.Handled = true; }
        else if (e.Key == Key.Delete) { vm.Recycle(); e.Handled = true; }
        else if (e.Key == Key.C && ctrl && shift) { OnCopyPath(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private void OnTableDouble(object sender, MouseButtonEventArgs e)
    {
        if (Vm is { Selected: not null } vm && (e.OriginalSource as DependencyObject)?.FindParent<ListBoxItem>() is not null) { vm.Remember(); vm.Open(); }
    }

    private void OnTableDown(object sender, MouseButtonEventArgs e)
    {
        _down = e.GetPosition(Table);
        _maybeDrag = (e.OriginalSource as DependencyObject)?.FindParent<ListBoxItem>() is not null;
    }

    /// <summary>Перетаскивание найденного файла в Проводник, почту, редактор.</summary>
    private void OnTableMove(object sender, MouseEventArgs e)
    {
        if (!_maybeDrag || e.LeftButton != MouseButtonState.Pressed || Vm?.Selected is not { } r) return;
        var p = e.GetPosition(Table);
        if (Math.Abs(p.X - _down.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _down.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _maybeDrag = false;
        if (!File.Exists(r.Path) && !Directory.Exists(r.Path)) return;
        var data = new DataObject(DataFormats.FileDrop, new[] { r.Path });
        DragDrop.DoDragDrop(Table, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    /// <summary>Правая кнопка: меню Проводника (как в Проводнике), не вышло - своё.</summary>
    private void OnRowRight(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not SearchRowVm row) return;
        vm.Pick(row);
        Table.SelectedItem = row;
        e.Handled = true;
        var hwnd = Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        var pt = PointToScreen(e.GetPosition(this));
        if (vm.Services.ShellMenu is { } menu && hwnd != IntPtr.Zero && menu(hwnd, row.Path, (int)pt.X, (int)pt.Y)) return;
        if (Resources["RowMenu"] is ContextMenu cm) { cm.PlacementTarget = (UIElement)sender; cm.IsOpen = true; }
    }

    private void OnOpen(object sender, RoutedEventArgs e) => Vm?.Open();

    private void OnOpenFolder(object sender, RoutedEventArgs e) => Vm?.OpenFolder();

    private void OnRecycle(object sender, RoutedEventArgs e) => Vm?.Recycle();

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (Vm is { SelectedPath: { } p } vm && ClipboardText.Set(p)) vm.Status = Strings.T("Find.Copied", Loc.Instance.Lang);
    }

    private void OnCopyName(object sender, RoutedEventArgs e)
    {
        if (Vm is { SelectedPath: { } p } vm && ClipboardText.Set(Path.GetFileName(p.TrimEnd('\\')))) vm.Status = Strings.T("Find.Copied", Loc.Instance.Lang);
    }

    private void OnProperties(object sender, RoutedEventArgs e)
    {
        if (Vm is not { SelectedPath: { } p } vm || vm.Services.ShellProperties is not { } props) return;
        var hwnd = Window.GetWindow(this) is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        props(hwnd, p);
    }

    private void Save(string name, string filter, Func<SearchViewModel, string> make)
    {
        if (Vm is not { } vm) return;
        var d = new SaveFileDialog { FileName = name, Filter = filter };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(d.FileName, make(vm), new System.Text.UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.Status = ex.Message; }
    }

    private void OnCsv(object sender, RoutedEventArgs e) => Save("search-results.csv", "CSV|*.csv", vm => vm.ExportCsv());

    private void OnTxt(object sender, RoutedEventArgs e) => Save("search-results.txt", "TXT|*.txt", vm => vm.ExportTxt());

    private void OnEfu(object sender, RoutedEventArgs e) => Save("search-results.efu", "EFU|*.efu", vm => vm.ExportEfu());
}

internal static class TreeExt
{
    public static T? FindParent<T>(this DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p is not null; p = p is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }
}
