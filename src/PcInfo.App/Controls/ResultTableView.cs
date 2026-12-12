using System.Windows;
using System.Windows.Controls;
using PcInfo.Core.Bench;

namespace PcInfo.App.Controls;

/// <summary>
/// Таблица результатов теста (этап 10): строка заголовков (название и единица), первая колонка - подписи слева,
/// остальные - числа вправо; под числом мелко серым - прошлый прогон; если тест в этом сеансе не запускали, вся таблица
/// серая и внизу «Прошлый прогон: дата время». Одна и та же у всех тестов - «не в разных местах написано».
/// </summary>
public sealed class ResultTableView : StackPanel
{
    public static readonly DependencyProperty TableProperty = DependencyProperty.Register(nameof(Table), typeof(ResultTable),
        typeof(ResultTableView), new PropertyMetadata(null, (d, _) => ((ResultTableView)d).Rebuild()));

    public ResultTable? Table
    {
        get => (ResultTable?)GetValue(TableProperty);
        set => SetValue(TableProperty, value);
    }

    /// <summary>Сетка таблицы (законы вида: числа прижаты вправо, ничего не обрезано).</summary>
    public Grid? Grid { get; private set; }

    public ResultTableView()
    {
        Margin = new Thickness(0, 6, 0, 0);
        Visibility = Visibility.Collapsed;
    }

    private static TextBlock Text(string text, string style, bool right, bool dim)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        t.SetResourceReference(StyleProperty, style);
        if (dim) t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        return t;
    }

    private static double Gap(int cols) => cols > 5 ? 10 : 14;

    private void Rebuild()
    {
        Children.Clear();
        Grid = null;
        var t = Table;
        if (t is null || t.Rows.Count == 0) { Visibility = Visibility.Collapsed; return; }
        Visibility = Visibility.Visible;
        var g = new Grid();
        var cols = t.Headers.Count;
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = cols > 5 ? 70 : 90 });
        for (var i = 1; i < cols; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < cols; c++)
        {
            var h = Text(t.Headers[c], "Label", c > 0, false);
            h.FontWeight = FontWeights.SemiBold;
            // много колонок - заголовки уже и переносятся в 2-3 строки: таблица влезает в узкое окно (закон «не за краем»)
            h.MaxWidth = c == 0 ? double.PositiveInfinity : cols > 5 ? 76 : 118;
            h.Margin = new Thickness(c == 0 ? 0 : Gap(cols), 0, 0, 4);
            h.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(h, c);
            g.Children.Add(h);
        }
        // черта под заголовком
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
        line.SetResourceReference(Border.BackgroundProperty, "GlassBorder");
        Grid.SetColumnSpan(line, cols);
        g.Children.Add(line);
        for (var r = 0; r < t.Rows.Count; r++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = t.Rows[r];
            for (var c = 0; c < cols && c < row.Count; c++)
            {
                var cell = row[c];
                var panel = new StackPanel { Margin = new Thickness(c == 0 ? 0 : Gap(cols), 3, 0, 3), HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                panel.Children.Add(Text(cell.Text, c == 0 ? "Label" : "Value", c > 0, t.PrevOnly));
                if (cell.Prev is { } p)
                {
                    var prev = Text(p, "Label", true, true);
                    prev.FontSize = 13;
                    panel.Children.Add(prev);
                }
                Grid.SetRow(panel, r + 1);
                Grid.SetColumn(panel, c);
                g.Children.Add(panel);
            }
        }
        Grid = g;
        Children.Add(g);
        if (t.PrevCaption is { } cap)
        {
            var note = Text(cap, "NoteText", false, true);
            note.Margin = new Thickness(0, 4, 0, 0);
            Children.Add(note);
        }
    }
}
