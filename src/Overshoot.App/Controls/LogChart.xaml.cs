using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overshoot.App.ViewModels;
using Overshoot.Core.Logs;
using ScottPlot;
using ScottPlot.Plottables;

namespace Overshoot.App.Controls;

/// <summary>
/// Draws one <see cref="ChartViewModel"/> and turns mouse moves into zooming, panning and selecting.
/// The time range itself lives in the shared <see cref="TimeViewport"/>, so all charts move together.
/// </summary>
public partial class LogChart : UserControl
{
    // The same space on the left and right in every chart, so that equal times are exactly below each other.
    private const float SpaceLeft = 58, SpaceRight = 14, SpaceBottom = 24, SpaceTop = 6;

    private enum DragMode { None, Pan, Select }

    private readonly List<IPlottable> _lines = [];
    private HorizontalSpan? _selection;
    private ChartViewModel? _chart;
    private DragMode _drag;
    private double _dragStartX;
    private double _dragStartTime;
    private double _dragStartViewStart;

    public LogChart()
    {
        InitializeComponent();
        StylePlot();

        DataContextChanged += (_, _) => Connect(DataContext as ChartViewModel);
        MouseLayer.SizeChanged += (_, _) => UpdateView();
        MouseLayer.MouseWheel += OnWheel;
        MouseLayer.MouseLeftButtonDown += OnMouseDown;
        MouseLayer.MouseMove += OnMouseMove;
        MouseLayer.MouseLeftButtonUp += (_, _) => MouseLayer.ReleaseMouseCapture();
        MouseLayer.LostMouseCapture += (_, _) => _drag = DragMode.None;
        MouseLayer.MouseLeave += (_, _) => _chart?.Viewport.MoveCursor(null);
    }

    private double PlotWidth => Math.Max(1, MouseLayer.ActualWidth - SpaceLeft - SpaceRight);

    private void StylePlot()
    {
        Plot plot = Plot.Plot;
        // We handle the mouse ourselves, because all charts have to move together.
        Plot.UserInputProcessor.Disable();

        plot.FigureBackground.Color = Colors.Transparent;
        plot.DataBackground.Color = Colors.Transparent;
        plot.Axes.Color(Color.FromHex("#9AA3AF"));
        plot.Axes.FrameColor(Color.FromHex("#272C34"));
        plot.Grid.MajorLineColor = Color.FromHex("#20252C");
        plot.Axes.Top.IsVisible = false;
        plot.Axes.Right.IsVisible = false;
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic { LabelFormatter = t => $"{t:0.####} s" };
        plot.Layout.Fixed(new PixelPadding(SpaceLeft, SpaceRight, SpaceBottom, SpaceTop));
    }

    private void Connect(ChartViewModel? chart)
    {
        if (_chart is { } old)
        {
            old.DataChanged -= Rebuild;
            old.VisibilityChanged -= UpdateView;
            old.PropertyChanged -= OnChartPropertyChanged;
            old.Viewport.RangeChanged -= UpdateView;
            old.Viewport.SelectionChanged -= UpdateSelection;
            old.Viewport.CursorChanged -= UpdateCursorLine;
        }

        _chart = chart;
        if (chart is null)
            return;

        chart.DataChanged += Rebuild;
        chart.VisibilityChanged += UpdateView;
        chart.PropertyChanged += OnChartPropertyChanged;
        chart.Viewport.RangeChanged += UpdateView;
        chart.Viewport.SelectionChanged += UpdateSelection;
        chart.Viewport.CursorChanged += UpdateCursorLine;
        Rebuild();
    }

    private void OnChartPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartViewModel.FitVisibleRange))
            UpdateView();
    }

    /// <summary>Creates all lines again, for example for another flight or axis.</summary>
    private void Rebuild()
    {
        if (_chart is not { } chart)
            return;

        Missing.Visibility = chart.HasData ? Visibility.Collapsed : Visibility.Visible;
        Plot.Plot.Clear();
        _lines.Clear();

        // Added first, so it lies behind the lines.
        _selection = Plot.Plot.Add.HorizontalSpan(0, 0);
        _selection.FillStyle.Color = Color.FromHex("#338CED").WithAlpha(0.12);
        _selection.LineStyle.Color = Color.FromHex("#338CED");
        foreach (FlightEvent happened in chart.Viewport.Events)
        {
            VerticalLine line = Plot.Plot.Add.VerticalLine(happened.Time, 1, Color.FromHex("#6b7480"), LinePattern.Dotted);
            line.Text = Localization.Loc.Instance[$"event_{happened.Kind}"];
            line.LabelFontSize = 10;
            line.LabelFontColor = Color.FromHex("#9AA3AF");
            line.LabelBackgroundColor = Color.FromHex("#14171c");
            line.LabelRotation = -90;
            line.LabelAlignment = Alignment.MiddleLeft;
            line.LabelOffsetY = -4;
        }
        UpdateSelection();
        UpdateView();
    }

    private void UpdateView()
    {
        if (_chart is not { HasData: true } chart)
            return;

        foreach (IPlottable old in _lines)
            Plot.Plot.Remove(old);
        _lines.Clear();

        // One sample more on both sides, so the lines reach the edges of the chart.
        int first = SampleTiming.IndexAt(chart.Time, chart.Viewport.Start);
        int last = Math.Min(chart.Time.Length - 1, SampleTiming.IndexAt(chart.Time, chart.Viewport.End) + 1);
        int columns = Math.Max(100, (int)(PlotWidth * Plot.DisplayScale));
        foreach (SeriesViewModel series in chart.Series)
        {
            if (!series.IsVisible || series.Reducer is null)
                continue;
            (double[] time, float[] values) = series.Reducer.Reduce(first, last, columns);
            SignalXY line = Plot.Plot.Add.SignalXY(time, values);
            line.Color = Color.FromHex(series.Color);
            line.LineWidth = 1f;
            line.MarkerSize = 0;
            _lines.Add(line);
        }

        (double min, double max) = chart.VerticalRange();
        Plot.Plot.Axes.SetLimits(chart.Viewport.Start, chart.Viewport.End, min, max);
        Plot.Refresh();
        UpdateCursorLine();
    }

    private void UpdateSelection()
    {
        if (_selection is null || _chart is null)
            return;
        _selection.IsVisible = _chart.Viewport.Selection is not null;
        if (_chart.Viewport.Selection is { } range)
        {
            _selection.X1 = range.Start;
            _selection.X2 = range.End;
        }
        Plot.Refresh();
    }

    private void UpdateCursorLine()
    {
        TimeViewport? view = _chart?.Viewport;
        bool visible = view?.Cursor is { } time && time >= view.Start && time <= view.End;
        CursorLine.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
            return;
        CursorLine.X1 = CursorLine.X2 = SpaceLeft + (view!.Cursor!.Value - view.Start) / view.Span * PlotWidth;
        CursorLine.Y1 = SpaceTop;
        CursorLine.Y2 = Math.Max(SpaceTop, MouseLayer.ActualHeight - SpaceBottom);
    }

    // ---------- mouse ----------

    private double TimeAt(double x) => _chart!.Viewport.Start + (x - SpaceLeft) / PlotWidth * _chart.Viewport.Span;

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_chart is null)
            return;
        double time = Math.Clamp(TimeAt(e.GetPosition(MouseLayer).X), _chart.Viewport.Start, _chart.Viewport.End);
        _chart.Viewport.Zoom(Math.Pow(0.8, e.Delta / 120.0), time);
        e.Handled = true;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_chart is null)
            return;
        if (e.ClickCount == 2)
        {
            _chart.Viewport.ShowAll();
            return;
        }

        _dragStartX = e.GetPosition(MouseLayer).X;
        _dragStartTime = TimeAt(_dragStartX);
        _dragStartViewStart = _chart.Viewport.Start;
        MouseLayer.CaptureMouse();
        _drag = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? DragMode.Select : DragMode.Pan;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_chart is null)
            return;
        TimeViewport view = _chart.Viewport;
        double x = e.GetPosition(MouseLayer).X;

        if (_drag == DragMode.Pan)
        {
            double start = _dragStartViewStart - (x - _dragStartX) / PlotWidth * view.Span;
            view.SetRange(start, start + view.Span);
        }
        else if (_drag == DragMode.Select)
        {
            view.Select(_dragStartTime, TimeAt(x));
        }

        bool insidePlot = x >= SpaceLeft && x <= MouseLayer.ActualWidth - SpaceRight;
        view.MoveCursor(insidePlot ? TimeAt(x) : null);
    }
}
