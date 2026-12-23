using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using Table = Overshoot.App.Tools.Table;
using TableRow = Overshoot.App.Tools.TableRow;
using System.Windows.Media;
using Overshoot.App.Localization;
using Overshoot.App.Tools;

namespace Overshoot.App.Controls;

/// <summary>Shows a small <see cref="Table"/>. The first column is a name, the others are values.</summary>
public sealed class TableView : Grid
{
    public static readonly DependencyProperty TableProperty = DependencyProperty.Register(
        nameof(Table), typeof(Table), typeof(TableView), new PropertyMetadata(null, (sender, _) => ((TableView)sender).Fill()));

    public Table? Table { get => (Table?)GetValue(TableProperty); set => SetValue(TableProperty, value); }

    private void Fill()
    {
        Children.Clear();
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        if (Table is not { } table)
            return;

        for (int column = 0; column < table.Headers.Count; column++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 420 });
            Add(table.Headers[column], 0, column, "Muted");
        }
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int row = 0; row < table.Rows.Count; row++)
        {
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TableRow data = table.Rows[row];
            if (data.IsHighlighted)
            {
                var mark = new Border { Background = (Brush)FindResource("LineBrush"), CornerRadius = new CornerRadius(3) };
                SetRow(mark, row + 1);
                SetColumnSpan(mark, table.Headers.Count);
                Children.Add(mark);
            }
            for (int column = 0; column < data.Cells.Count; column++)
            {
                TextBlock text = Add(data.Cells[column], row + 1, column, "Value");
                if (column == 0 && data.Time is { } time)
                {
                    // Works like a link: with the mouse, and with Tab and Enter.
                    var link = new Hyperlink(new Run(data.Cells[0])) { Foreground = (Brush)FindResource("AccentBrush"), ToolTip = Loc.Instance["open_moment"], CommandParameter = time };
                    link.SetBinding(Hyperlink.CommandProperty, new Binding("DataContext.OpenMomentCommand") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Window), 1) });
                    text.Inlines.Clear();
                    text.Inlines.Add(link);
                }
                if (column == 0 && data.Color is { } color)
                {
                    text.Margin = new Thickness(18, 2, 24, 2);
                    var dot = new Border
                    {
                        Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = (Brush)new BrushConverter().ConvertFromString(color)!,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0),
                    };
                    SetRow(dot, row + 1);
                    Children.Add(dot);
                }
            }
        }
    }

    private TextBlock Add(string text, int row, int column, string style)
    {
        var block = new TextBlock { Text = text, Style = (Style)FindResource(style), Margin = new Thickness(5, 2, 24, 2) };
        SetRow(block, row);
        SetColumn(block, column);
        Children.Add(block);
        return block;
    }
}
