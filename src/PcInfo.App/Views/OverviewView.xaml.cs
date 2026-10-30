using System.Windows;
using System.Windows.Controls;

namespace PcInfo.App.Views;

public partial class OverviewView : UserControl
{
    /// <summary>Уже этой ширины страницы список уходит наверх, подробности - под него.</summary>
    public const double StackWidth = 700;

    public OverviewView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
    }

    public static bool IsStacked(double width) => width > 0 && width < StackWidth;

    /// <summary>Широкая страница: список слева; узкая: список сверху во всю ширину (законы зовут напрямую).</summary>
    public void ApplyLayout(double width)
    {
        var stacked = IsStacked(width);
        ListColumn.Width = stacked ? new GridLength(0, GridUnitType.Auto) : new GridLength(280);
        Grid.SetColumn(Detail, stacked ? 0 : 1);
        Grid.SetRow(Detail, stacked ? 1 : 0);
        Grid.SetColumnSpan(Detail, stacked ? 2 : 1);
        Grid.SetColumnSpan(List, stacked ? 2 : 1);
        List.Margin = stacked ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 12, 0);
    }
}
