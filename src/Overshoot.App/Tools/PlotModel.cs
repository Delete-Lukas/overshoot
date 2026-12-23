using Overshoot.App.Localization;
using Overshoot.Core.Guide;
using Overshoot.Core.Logs;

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

    /// <summary>The horizontal axis counts things. So it has only whole numbers, and every value gets a dot.</summary>
    public bool IsCount { get; init; }

    /// <summary>Why the chart is empty or incomplete.</summary>
    public string Message { get; init; } = "";

    public bool HasData => Map is not null || Lines.Count > 0;
}

/// <param name="Color">Small coloured mark in front of the first cell, or null.</param>
/// <param name="IsHighlighted">For rows that need attention, for example different settings.</param>
public sealed record TableRow(IReadOnlyList<string> Cells, string? Color = null, bool IsHighlighted = false)
{
    /// <summary>A moment in the flight, in seconds. A click opens it in the log viewer.</summary>
    public double? Time { get; init; }
}

public sealed record Table(IReadOnlyList<string> Headers, IReadOnlyList<TableRow> Rows);

/// <param name="Label">Small heading, or empty.</param>
public sealed record CardPart(string Label, string Text)
{
    public bool HasLabel => Label.Length > 0;
}

/// <summary>A box with text, for example a tuning hint.</summary>
/// <param name="Badge">Short remark in the corner, or empty.</param>
public sealed record Card(string Title, string Badge, IReadOnlyList<CardPart> Parts)
{
    public bool HasBadge => Badge.Length > 0;

    /// <summary>A page that shows more about it, or null.</summary>
    public string? PageId { get; init; }

    public bool HasPage => PageId is not null;

    public string PageText => PageId is null ? "" : Loc.Instance.Format("open_page", Loc.Instance[$"page_{PageId}"]);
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

    /// <summary>Only the page "Tuning guide" has this.</summary>
    public GuideModel? Guide { get; init; }

    /// <summary>Explanations and warnings above the charts.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Text to copy, for example commands for Betaflight.</summary>
    public string Commands { get; init; } = "";

    /// <summary>Commands that take the change back, or empty.</summary>
    public string Undo { get; init; } = "";

    public bool HasUndo => Undo.Length > 0;

    /// <summary>Commands from the demo must never end up on a real quad.</summary>
    public bool CanCopy { get; init; } = true;

    public ToolResult With(PidChange? change, FlightLog log) => change is null ? this : this with
    {
        Commands = change.Commands, Undo = change.Undo, CanCopy = !log.IsSynthetic,
        Notes = log.IsSynthetic ? [.. Notes, Loc.Instance["guide_demo_commands"]] : Notes,
    };
}
