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
}
