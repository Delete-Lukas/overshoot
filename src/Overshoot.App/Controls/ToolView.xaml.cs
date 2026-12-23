using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overshoot.App.Tools;

namespace Overshoot.App.Controls;

/// <summary>Shows any <see cref="ToolViewModel"/>: options at the top, charts in the middle, table at the bottom.</summary>
public partial class ToolView : UserControl
{
    private ToolViewModel? _tool;

    /// <summary>Title of the enlarged chart, so it stays enlarged when an option changes.</summary>
    private string? _expanded;

    public ToolView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Connect(DataContext as ToolViewModel);
        AddHandler(PlotCard.ExpandEvent, new RoutedEventHandler(OnExpand));
    }

    /// <summary>The part of the page that is saved as a picture.</summary>
    public FrameworkElement Picture => _tool?.Result.Cards.Count > 0 ? (FrameworkElement)CardBox.Content : Figure;

    private void Connect(ToolViewModel? tool)
    {
        if (_tool is not null)
            _tool.PropertyChanged -= OnToolChanged;
        _tool = tool;
        _expanded = null;
        if (tool is null)
            return;
        tool.PropertyChanged += OnToolChanged;
        ResetButton.Visibility = tool.Options.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Show(tool.Result);
    }

    private void OnToolChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ToolViewModel.Result))
            Show(_tool!.Result);
    }

    private void Show(ToolResult result)
    {
        // Existing charts are used again, because creating them takes longer than drawing.
        while (Plots.Children.Count > result.Plots.Count)
            Plots.Children.RemoveAt(Plots.Children.Count - 1);
        for (int i = 0; i < result.Plots.Count; i++)
        {
            if (i < Plots.Children.Count)
                ((PlotCard)Plots.Children[i]).DataContext = result.Plots[i];
            else
                Plots.Children.Add(new PlotCard { DataContext = result.Plots[i] });
        }
        Arrange(result);

        bool hasPlots = result.Plots.Count > 0, hasTable = result.Table is not null;
        Plots.Visibility = Visible(hasPlots);
        TableBox.Visibility = Visible(hasTable);
        Split.Visibility = Visible(hasPlots && hasTable);
        CardBox.Visibility = Visible(result.Cards.Count > 0);
        CommandBox.Visibility = Visible(result.Commands.Length > 0);
        SplitRow.Height = new GridLength(hasPlots && hasTable ? 6 : 0);
        PlotRow.Height = hasPlots ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        TableRow.Height = !hasTable ? new GridLength(0) : hasPlots || result.Commands.Length > 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        TableBox.MaxHeight = hasPlots ? 210 : double.PositiveInfinity;
        CommandBox.Margin = new Thickness(0, hasPlots ? 0 : 30 + 22 * (result.Table?.Rows.Count ?? 0) + 24, 0, 0); // below the table
        CommandBox.VerticalAlignment = VerticalAlignment.Top;
        TableBox.VerticalAlignment = hasPlots ? VerticalAlignment.Stretch : VerticalAlignment.Top;
    }

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Arrange(ToolResult result)
    {
        if (!result.Plots.Any(plot => plot.Title == _expanded))
            _expanded = null;
        foreach (PlotCard card in Plots.Children)
            card.Visibility = Visible(_expanded is null || ((PlotModel)card.DataContext).Title == _expanded);
        Plots.Columns = _expanded is null ? result.Columns : 1;
    }

    private void OnExpand(object sender, RoutedEventArgs e)
    {
        string title = ((PlotModel)((PlotCard)e.OriginalSource).DataContext).Title;
        _expanded = _expanded is null ? title : null;
        Arrange(_tool!.Result);
    }

    private void OnNumberKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            ((TextBox)sender).GetBindingExpression(TextBox.TextProperty).UpdateSource();
    }

    private void OnCopyCommands(object sender, RoutedEventArgs e) => MainWindow.TryCopy(() => Clipboard.SetText(_tool!.Result.Commands));
}
