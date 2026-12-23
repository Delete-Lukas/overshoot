using CommunityToolkit.Mvvm.ComponentModel;
using Overshoot.App.Localization;
using Overshoot.Core.Charts;
using Overshoot.Core.Logs;

namespace Overshoot.App.ViewModels;

/// <summary>One line in a chart, for example "P" or "Motor 1".</summary>
public sealed partial class SeriesViewModel : ObservableObject
{
    private readonly string _nameKey;
    private readonly object[] _nameValues;
    private readonly string _fieldName;

    /// <param name="values">The numbers, or null if the log does not contain this field.</param>
    public SeriesViewModel(string nameKey, string color, string fieldName, double[] time, float[]? values, params object[] nameValues)
    {
        _nameKey = nameKey;
        _nameValues = nameValues;
        _fieldName = fieldName;
        Color = color;
        Values = values;
        if (values is not null)
        {
            Reducer = new LineReducer(time, values);
            FullRange = Reducer.Range(0, values.Length - 1);
        }
    }

    public string Name => Loc.Instance.Format(_nameKey, _nameValues);

    public string Color { get; }

    public float[]? Values { get; }

    /// <summary>Picks the points that have to be drawn.</summary>
    public LineReducer? Reducer { get; }

    public bool IsAvailable => Values is not null;

    /// <summary>Explains a greyed-out line when the mouse is over its name.</summary>
    public string ToolTip => Loc.Instance.Format(IsAvailable ? "series_toggle" : "series_missing", _fieldName);

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    /// <summary>The value under the mouse, as text.</summary>
    [ObservableProperty]
    public partial string CursorText { get; set; } = "";

    public void ShowValueAt(int? index) =>
        CursorText = index is { } i && Values is { } values
            ? float.IsNaN(values[i]) ? "–" : values[i].ToString("0.#", Loc.Instance.Culture)
            : "";

    /// <summary>Smallest and largest value of the whole flight.</summary>
    public (float Min, float Max)? FullRange { get; }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ToolTip));
    }
}

/// <summary>One chart of the log viewer with its lines, or the reason why it is empty.</summary>
public sealed partial class ChartViewModel(string titleKey, string unitKey, string missingKey, TimeViewport viewport)
    : ObservableObject
{
    public TimeViewport Viewport { get; } = viewport;

    public string Title => Loc.Instance[titleKey];

    public string Unit => Loc.Instance[UnitKey];

    /// <summary>Which text is shown as unit. Set it before <see cref="Show"/>.</summary>
    public string UnitKey
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(Unit));
        }
    } = unitKey;

    /// <summary>Why the chart is empty.</summary>
    public string MissingText => Loc.Instance[missingKey];

    /// <summary>Keeps this range always visible, for example 0 to 100 percent throttle.</summary>
    public (double Min, double Max)? FixedRange { get; init; }

    public double[] Time { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SeriesViewModel> Series { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasData { get; private set; }

    [ObservableProperty]
    public partial bool FitVisibleRange { get; set; }

    /// <summary>The chart must be built again, because the lines changed.</summary>
    public event Action? DataChanged;

    /// <summary>A line was switched on or off.</summary>
    public event Action? VisibilityChanged;

    public void Show(double[] time, IReadOnlyList<SeriesViewModel> series)
    {
        foreach (SeriesViewModel old in Series)
            old.PropertyChanged -= OnSeriesChanged;
        foreach (SeriesViewModel added in series)
        {
            // Lines the user switched off stay off, also for the next axis or flight.
            if (Series.FirstOrDefault(old => old.Name == added.Name) is { } same)
                added.IsVisible = same.IsVisible;
            added.PropertyChanged += OnSeriesChanged;
        }

        Time = time;
        Series = series;
        HasData = series.Any(line => line.IsAvailable);
        DataChanged?.Invoke();
        ShowValuesAtCursor();
    }

    /// <summary>The range of the vertical axis with some space above and below the lines.</summary>
    public (double Min, double Max) VerticalRange()
    {
        double min = FixedRange?.Min ?? double.PositiveInfinity;
        double max = FixedRange?.Max ?? double.NegativeInfinity;

        foreach (SeriesViewModel line in Series)
        {
            if (!line.IsVisible || line.Reducer is null)
                continue;
            var range = FitVisibleRange
                ? line.Reducer.Range(SampleTiming.IndexAt(Time, Viewport.Start), SampleTiming.IndexAt(Time, Viewport.End))
                : line.FullRange;
            if (range is { } r)
            {
                min = Math.Min(min, r.Min);
                max = Math.Max(max, r.Max);
            }
        }

        if (min > max)
            return (0, 1);
        double space = max > min ? (max - min) * 0.05 : 1;
        return (min - space, max + space);
    }

    public void ShowValuesAtCursor()
    {
        int? index = Viewport.Cursor is { } time && Time.Length > 0 ? SampleTiming.IndexAt(Time, time) : null;
        foreach (SeriesViewModel line in Series)
            line.ShowValueAt(index);
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(MissingText));
        foreach (SeriesViewModel line in Series)
            line.RefreshTexts();
    }

    private void OnSeriesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SeriesViewModel.IsVisible))
            VisibilityChanged?.Invoke();
    }
}
