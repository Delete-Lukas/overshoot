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
        TableRow.Height = !hasTable ? new GridLength(0) : hasPlots ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        TableBox.MaxHeight = hasPlots ? 210 : double.PositiveInfinity;
        TableBox.VerticalAlignment = hasPlots ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        UpdateHeight();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeight();

    /// <summary>The page fills the window. If the window is too small for readable charts, the page gets longer and can be scrolled.</summary>
    private void UpdateHeight()
    {
        if (_tool?.Result is not { } result)
            return;
        double content = 0;
        if (result.Plots.Count > 0)
            content = 150 * (_expanded is null ? Math.Ceiling(result.Plots.Count / (double)Math.Max(1, result.Columns)) : 1);
        if (result.Table is { } table)
            content += Math.Min(210, 50 + 20 * table.Rows.Count);
        // Each command box: title, button and up to seven lines without scrolling.
        double boxes = result.Commands.Length == 0 ? 0 : result.HasUndo ? 2 : 1;
        // In a narrow window the commands go below, because the charts need the width.
        bool isNarrow = Scroller.ActualWidth < 760;
        Grid.SetColumn(CommandBox, isNarrow ? 0 : 1);
        Grid.SetRow(CommandBox, isNarrow ? 3 : 0);
        Grid.SetRowSpan(CommandBox, isNarrow ? 1 : 3);
        CommandBox.Margin = isNarrow ? new Thickness(0, 6, 0, 0) : new Thickness(6, 0, 0, 0);
        CommandStack.Orientation = isNarrow ? Orientation.Horizontal : Orientation.Vertical;
        UndoBox.Margin = isNarrow ? new Thickness(14, 0, 0, 0) : new Thickness(0, 14, 0, 0);
        content = isNarrow ? content + (boxes > 0 ? 230 : 0) : Math.Max(content, 220 * boxes);
        content = Math.Max(content, result.Cards.Count > 0 ? 200 : 0);
        double height = Math.Max(Scroller.ActualHeight, Header.ActualHeight + content);
        Page.Height = height;
        if (boxes > 0)
            CommandText.MaxHeight = UndoText.MaxHeight = isNarrow ? 130 : Math.Max(120, (height - Header.ActualHeight) / boxes - 85);
    }

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Arrange(ToolResult result)
    {
        if (!result.Plots.Any(plot => plot.Title == _expanded))
            _expanded = null;
        foreach (PlotCard card in Plots.Children)
            card.Visibility = Visible(_expanded is null || ((PlotModel)card.DataContext).Title == _expanded);
        Plots.Columns = _expanded is null ? result.Columns : 1;
        UpdateHeight();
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

    private void OnCopyUndo(object sender, RoutedEventArgs e) => MainWindow.TryCopy(() => Clipboard.SetText(_tool!.Result.Undo));
}
