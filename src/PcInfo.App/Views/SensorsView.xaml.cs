using System.Windows;
using System.Windows.Controls;

namespace PcInfo.App.Views;

public partial class SensorsView : UserControl
{
    public SensorsView() => InitializeComponent();

    /// <summary>Кнопка «Перезапустить от администратора» - просьба к главному окну.</summary>
    public static readonly RoutedEvent RestartAdminEvent = EventManager.RegisterRoutedEvent(
        "RestartAdmin", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SensorsView));

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => RaiseEvent(new RoutedEventArgs(RestartAdminEvent, this));

    /// <summary>Кнопка «Наверх» видна, когда список прокручен вниз больше чем на полэкрана.</summary>
    public static bool ShowTop(double offset, double viewport) => viewport > 0 && offset > Math.Max(160, viewport / 2);

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e) =>
        TopButton.Visibility = ShowTop(Scroll.VerticalOffset, Scroll.ViewportHeight) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Наверх (законы зовут напрямую).</summary>
    public void OnTop(object? sender, RoutedEventArgs? e) => Scroll.ScrollToTop();

    /// <summary>Журнал датчиков в CSV (П-611).</summary>
    private void OnSaveLog(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PcInfo.App.ViewModels.SensorsViewModel vm) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"sensors-{DateTime.Now:yyyyMMdd-HHmm}.csv", Filter = "CSV|*.csv", DefaultExt = ".csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try { System.IO.File.WriteAllText(dlg.FileName, vm.Log.Csv(), new System.Text.UTF8Encoding(true)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { vm.LogStatus = ex.Message; }
    }
}
