namespace Overshoot.App.Tools;

/// <summary>The colours of the charts. They stay distinguishable on the dark background, also for colour-blind people.</summary>
public static class ChartColors
{
    public const string Blue = "#338ced", Orange = "#e76624", Aqua = "#00a888", Yellow = "#d28e05", Grey = "#6b7480";

    /// <summary>One colour for each flight that is compared.</summary>
    public static readonly IReadOnlyList<string> Flights = [Blue, Orange, Aqua, Yellow];
}

public sealed record PlotLine(string Name, string Color, double[] X, double[] Y, bool Dashed = false);

/// <summary>A coloured area between two curves.</summary>
public sealed record PlotBand(string Color, double[] X, double[] Low, double[] High);

/// <summary>A dotted vertical line with a short text.</summary>
public sealed record PlotMarker(double X, string Text);

/// <summary>A coloured map. Row 0 of the values is at the bottom, NaN means "no data".</summary>
public sealed record PlotMap(double[,] Values, double Left, double Right, double Bottom, double Top, double Darkest, double Brightest);

/// <summary>Everything one chart shows, without knowing how it is drawn.</summary>
public sealed record PlotModel(string Title, string XUnit, string YUnit)
{
    public IReadOnlyList<PlotLine> Lines { get; init; } = [];
    public IReadOnlyList<PlotBand> Bands { get; init; } = [];
    public IReadOnlyList<PlotMarker> Markers { get; init; } = [];
    public PlotMap? Map { get; init; }

    /// <summary>Fixed ranges of the axes, or null to fit the data.</summary>
    public (double From, double To)? XRange { get; init; }
    public (double From, double To)? YRange { get; init; }

    /// <summary>Why the chart is empty or incomplete.</summary>
    public string Message { get; init; } = "";

    public bool HasData => Map is not null || Lines.Count > 0;
}

/// <param name="Color">Small coloured mark in front of the first cell, or null.</param>
/// <param name="IsHighlighted">For rows that need attention, for example different settings.</param>
public sealed record TableRow(IReadOnlyList<string> Cells, string? Color = null, bool IsHighlighted = false);

public sealed record Table(IReadOnlyList<string> Headers, IReadOnlyList<TableRow> Rows);

/// <summary>A tuning hint, ready to be shown.</summary>
public sealed record Card(string Title, string Confidence, string Evidence, string Change)
{
    public bool HasConfidence => Confidence.Length > 0;
    public bool HasChange => Change.Length > 0;
}

/// <summary>What a tool found out.</summary>
public sealed record ToolResult
{
    public static readonly ToolResult Empty = new();

    public IReadOnlyList<PlotModel> Plots { get; init; } = [];

    /// <summary>How many charts are next to each other.</summary>
    public int Columns { get; init; } = 3;

    public Table? Table { get; init; }

    public IReadOnlyList<Card> Cards { get; init; } = [];

    /// <summary>Explanations and warnings above the charts.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Text to copy, for example commands for Betaflight.</summary>
    public string Commands { get; init; } = "";
}
