namespace Overshoot.App.ViewModels;

/// <summary>
/// The part of the flight that is visible right now. All charts share one viewport,
/// so zooming in one chart moves all of them.
/// </summary>
public sealed class TimeViewport
{
    /// <summary>Do not zoom in further than this many seconds.</summary>
    public const double SmallestSpan = 0.005;

    /// <summary>Length of the whole flight in seconds.</summary>
    public double Duration { get; private set; } = 1;

    public double Start { get; private set; }

    public double End { get; private set; } = 1;

    public double Span => End - Start;

    /// <summary>The selected time range, or null.</summary>
    public (double Start, double End)? Selection { get; private set; }

    /// <summary>Time under the mouse, or null when the mouse is not over a chart.</summary>
    public double? Cursor { get; private set; }

    /// <summary>Things that happened during the flight, drawn as dotted lines.</summary>
    public IReadOnlyList<Overshoot.Core.Logs.FlightEvent> Events { get; private set; } = [];

    public event Action? RangeChanged;
    public event Action? SelectionChanged;
    public event Action? CursorChanged;

    /// <summary>Starts again for a new flight.</summary>
    public void Open(double duration, IReadOnlyList<Overshoot.Core.Logs.FlightEvent>? events = null)
    {
        Events = events ?? [];
        Duration = Math.Max(duration, SmallestSpan);
        Cursor = null;
        Selection = null;
        SetRange(0, Duration);
        SelectionChanged?.Invoke();
        CursorChanged?.Invoke();
    }

    /// <summary>Shows the given range. The range is kept inside the flight.</summary>
    public void SetRange(double start, double end)
    {
        double span = Math.Clamp(end - start, Math.Min(SmallestSpan, Duration), Duration);
        double center = (start + end) / 2;
        Start = Math.Clamp(center - span / 2, 0, Duration - span);
        End = Start + span;
        RangeChanged?.Invoke();
    }

    /// <summary>Zooms while the time under the mouse stays in place. Factor below 1 zooms in.</summary>
    public void Zoom(double factor, double aroundTime)
    {
        double span = Math.Clamp(Span * factor, Math.Min(SmallestSpan, Duration), Duration);
        double share = (aroundTime - Start) / Span;
        double start = aroundTime - share * span;
        SetRange(start, start + span);
    }

    public void Pan(double seconds) => SetRange(Start + seconds, End + seconds);

    public void ShowAll() => SetRange(0, Duration);

    public void Select(double from, double to)
    {
        double start = Math.Clamp(Math.Min(from, to), 0, Duration);
        double end = Math.Clamp(Math.Max(from, to), 0, Duration);
        Selection = end > start ? (start, end) : null;
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        Selection = null;
        SelectionChanged?.Invoke();
    }

    public void MoveCursor(double? time)
    {
        Cursor = time is { } t ? Math.Clamp(t, 0, Duration) : null;
        CursorChanged?.Invoke();
    }
}
