using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overshoot.App.Localization;
using Overshoot.App.Tools;
using ScottPlot;
using ScottPlot.Plottables;

namespace Overshoot.App.Controls;

/// <summary>Draws one <see cref="PlotModel"/>. The mouse zooms and moves, a double-click makes the chart big.</summary>
public partial class PlotCard : UserControl
{
    // Dark = quiet, light = loud. One hue only, so that brighter always means more.
    private static readonly IColormap HeatColors = new ScottPlot.Colormaps.CustomInterpolated(
        [.. new[] { "#101a2b", "#0e3d7e", "#1c5fb8", "#338ced", "#7fb6f5", "#cce3fd", "#ffffff" }.Select(hex => Color.FromHex(hex))]);

    private readonly List<(PlotLine Line, TextBlock Value)> _legend = [];
    private PlotModel? _model;

    public PlotCard()
    {
        InitializeComponent();
        Plot.UserInputProcessor.DoubleLeftClickBenchmark(false);
        Plot.Menu?.Clear();
        DataContextChanged += (_, _) => Draw(DataContext as PlotModel);
        Plot.MouseMove += OnMouseMove;
        Plot.MouseLeave += (_, _) => ShowValues(null);
        Plot.PreviewMouseDoubleClick += OnDoubleClick;
    }

    /// <summary>The user wants to see only this chart, or all of them again.</summary>
    public static readonly RoutedEvent ExpandEvent =
        EventManager.RegisterRoutedEvent("Expand", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(PlotCard));

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _model is null)
            return;
        // A zoomed chart is first shown completely again.
        AxisLimits before = Plot.Plot.Axes.GetLimits();
        SetRanges(_model);
        if (before.Equals(Plot.Plot.Axes.GetLimits()))
            RaiseEvent(new RoutedEventArgs(ExpandEvent, this));
        else
            Plot.Refresh();
        e.Handled = true;
    }

    private void Draw(PlotModel? model)
    {
        _model = model;
        if (model is null)
            return;

        Plot.Visibility = model.HasData ? Visibility.Visible : Visibility.Collapsed;
        BigMessage.Visibility = model.HasData ? Visibility.Collapsed : Visibility.Visible;
        SmallMessage.Visibility = model.HasData && model.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FillLegend(model);

        Plot.Reset();
        Plot.UserInputProcessor.DoubleLeftClickBenchmark(false);
        Plot plot = Plot.Plot;
        plot.FigureBackground.Color = Colors.Transparent;
        plot.DataBackground.Color = Colors.Transparent;
        plot.Axes.Color(Color.FromHex("#9AA3AF"));
        plot.Axes.FrameColor(Color.FromHex("#272C34"));
        plot.Grid.MajorLineColor = Color.FromHex("#20252C");
        // Invisible, but they keep room for the last number of the other two axes.
        plot.Axes.Top.FrameLineStyle.Width = plot.Axes.Right.FrameLineStyle.Width = 0;
        plot.Axes.Top.MinimumSize = 10;
        plot.Axes.Right.MinimumSize = model.Map is null ? 24 : 4;
        plot.HideLegend();
        string xUnit = model.XUnit.Length > 0 ? " " + model.XUnit : "";
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic { LabelFormatter = x => $"{x:0.###}{xUnit}", IntegerTicksOnly = model.IsCount };
        if (model.YUnit.Length > 0)
        {
            plot.Axes.Left.Label.Text = model.YUnit;
            plot.Axes.Left.Label.FontSize = 11;
            plot.Axes.Left.Label.Bold = false;
        }

        if (model.Map is { } map)
        {
            Heatmap heat = plot.Add.Heatmap(map.Values);
            heat.FlipVertically = true; // row 0 at the bottom
            heat.Position = new CoordinateRect(map.Left, map.Right, map.Bottom, map.Top);
            heat.Colormap = HeatColors;
            heat.ManualRange = new ScottPlot.Range(map.Darkest, map.Brightest);
            heat.NaNCellColor = Colors.Transparent;
            ScottPlot.Panels.ColorBar bar = plot.Add.ColorBar(heat);
            bar.Axis.TickLabelStyle.ForeColor = Color.FromHex("#9AA3AF");
            bar.Axis.FrameLineStyle.Color = Color.FromHex("#272C34");
            bar.Axis.MajorTickStyle.Color = bar.Axis.MinorTickStyle.Color = Color.FromHex("#272C34");
            bar.Width = 10;
            bar.Label = "dB";
            bar.LabelStyle.ForeColor = Color.FromHex("#9AA3AF");
            bar.LabelStyle.FontSize = 11;
        }
        foreach (PlotBand band in model.Bands)
        {
            FillY area = plot.Add.FillY(band.X, band.Low, band.High);
            area.FillColor = Color.FromHex(band.Color).WithAlpha(0.18);
            area.LineWidth = 0;
            area.MarkerSize = 0;
        }
        foreach (PlotLine line in model.Lines)
        {
            Scatter drawn = plot.Add.ScatterLine(line.X, line.Y, Color.FromHex(line.Color));
            drawn.LineWidth = model.Map is null ? 1.6f : 0.8f; // on a map the colours are more important
            if (model.IsCount)
                drawn.MarkerSize = 8;
            if (line.Dashed)
                drawn.LinePattern = LinePattern.Dotted;
        }
        foreach (PlotMarker marker in model.Markers)
        {
            VerticalLine drawn = plot.Add.VerticalLine(marker.X, 1, Color.FromHex("#6b7480"), LinePattern.Dotted);
            drawn.Text = marker.Text;
            drawn.LabelFontSize = 10;
            drawn.LabelFontColor = Color.FromHex("#9AA3AF");
            drawn.LabelBackgroundColor = Color.FromHex("#14171c");
            drawn.LabelOppositeAxis = true;
        }
        if (model.Markers.Count > 0)
            plot.Axes.Top.MinimumSize = 18;
        SetRanges(model);
        Plot.Refresh();
    }

    private void SetRanges(PlotModel model)
    {
        Plot.Plot.Axes.AutoScale();
        if (model.XRange is { } x)
            Plot.Plot.Axes.SetLimitsX(x.From, x.To);
        if (model.YRange is { } y)
            Plot.Plot.Axes.SetLimitsY(y.From, y.To);
    }

    private void FillLegend(PlotModel model)
    {
        Legend.Children.Clear();
        _legend.Clear();
        foreach (PlotLine line in model.Lines)
        {
            var entry = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
            entry.Children.Add(new System.Windows.Shapes.Line
            {
                X2 = 14, Stroke = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(line.Color)!, StrokeThickness = 3,
                StrokeDashArray = line.Dashed ? [1, 1] : null, VerticalAlignment = System.Windows.VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0),
            });
            entry.Children.Add(new TextBlock { Text = line.Name, Style = (Style)FindResource("Value"), TextWrapping = TextWrapping.NoWrap });
            var value = new TextBlock { Style = (Style)FindResource("Muted"), FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(6, 0, 0, 0), MinWidth = 36 };
            entry.Children.Add(value);
            _legend.Add((line, value));
            Legend.Children.Add(entry);
        }
    }

    // ---------- values under the mouse ----------

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        Point position = e.GetPosition(Plot);
        ShowValues(Plot.Plot.GetCoordinates((float)(position.X * Plot.DisplayScale), (float)(position.Y * Plot.DisplayScale)));
    }

    private void ShowValues(Coordinates? mouse)
    {
        if (_model is not { } model)
            return;
        System.Globalization.CultureInfo culture = Loc.Instance.Culture;
        foreach ((PlotLine line, TextBlock text) in _legend)
            text.Text = mouse is { } m && ValueAt(line, m.X) is { } value ? value.ToString("0.##", culture) : "";

        Position.Text = "";
        if (mouse is not { } point)
            return;
        string xText = string.Format(culture, "{0:0.##} {1}", point.X, model.XUnit);
        if (model.Map is not { } map)
        {
            Position.Text = xText;
        }
        else if (point.X > map.Left && point.X < map.Right && point.Y > map.Bottom && point.Y < map.Top)
        {
            int rows = map.Values.GetLength(0), columns = map.Values.GetLength(1);
            double value = map.Values[Math.Min(rows - 1, (int)((point.Y - map.Bottom) / (map.Top - map.Bottom) * rows)),
                Math.Min(columns - 1, (int)((point.X - map.Left) / (map.Right - map.Left) * columns))];
            Position.Text = string.Format(culture, "{0} · {1:0.#} {2} · {3}", xText, point.Y, model.YUnit,
                double.IsNaN(value) ? Loc.Instance["no_data"] : value.ToString("0.0 dB", culture));
        }
    }

    private static double? ValueAt(PlotLine line, double x)
    {
        if (line.X.Length == 0 || x < line.X[0] || x > line.X[^1])
            return null;
        int index = Array.BinarySearch(line.X, x);
        index = index >= 0 ? index : ~index;
        // Take the closer neighbour.
        if (index > 0 && (index == line.X.Length || x - line.X[index - 1] < line.X[index] - x))
            index--;
        return double.IsNaN(line.Y[index]) ? null : line.Y[index];
    }
}
