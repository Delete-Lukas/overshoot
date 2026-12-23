using Overshoot.App.Localization;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;

namespace Overshoot.App.Tools;

/// <summary>Small helpers that several tools use.</summary>
internal static class ToolTexts
{
    private static Loc L => Loc.Instance;

    public static readonly Axis[] Axes = [Axis.Roll, Axis.Pitch, Axis.Yaw];

    public static string Name(Axis axis) => L[$"axis_{axis.ToString().ToLowerInvariant()}"];

    public static string Name(Signal signal) => L[$"choice_{signal}"];

    /// <summary>Starts with a capital letter, for table headers.</summary>
    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], L.Culture) + text[1..];

    public static string Missing(string fields) => L.Format("missing_fields", fields);

    /// <summary>A number, or a dash if it is unknown.</summary>
    public static string Number(double? value, string format = "0.0", string unit = "") =>
        value is { } v && double.IsFinite(v) ? v.ToString(format, L.Culture) + (unit.Length > 0 ? " " + unit : "") : "–";

    /// <summary>With one flight every signal has its own colour. With several flights the colour shows the flight.</summary>
    public static string ColorOf(Signal signal) => signal switch
    {
        Signal.GyroUnfiltered => ChartColors.Grey,
        Signal.Gyro or Signal.P => ChartColors.Blue,
        Signal.D or Signal.PidSum => ChartColors.Aqua,
        Signal.F or Signal.PidError => ChartColors.Yellow,
        _ => ChartColors.Orange,
    };

    public static double[,] ToDecibel(double[,] amplitude)
    {
        var result = new double[amplitude.GetLength(0), amplitude.GetLength(1)];
        for (int row = 0; row < result.GetLength(0); row++)
        {
            for (int column = 0; column < result.GetLength(1); column++)
                result[row, column] = double.IsNaN(amplitude[row, column]) ? double.NaN : Spectrum.ToDecibel(amplitude[row, column]);
        }
        return result;
    }

    /// <summary>
    /// Gives all maps the same colours, otherwise a quiet one would look as loud as a noisy one.
    /// The brightest colour is the loudest value, the darkest is 50 dB below.
    /// </summary>
    public static PlotModel[] WithSameColors(PlotModel[] plots)
    {
        // Stick movements (below 30 Hz) are much stronger than vibrations. They would make everything else dark.
        const double lowestVibration = 30;
        double loudest = double.NegativeInfinity;
        foreach (PlotModel plot in plots)
        {
            if (plot.Map is not { } map)
                continue;
            bool frequencyIsUp = plot.YUnit == "Hz";
            (double from, double to) = frequencyIsUp ? (map.Bottom, map.Top) : (map.Left, map.Right);
            int rows = map.Values.GetLength(0), columns = map.Values.GetLength(1);
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    double part = frequencyIsUp ? (row + 0.5) / rows : (column + 0.5) / columns;
                    if (from + part * (to - from) >= lowestVibration && map.Values[row, column] > loudest)
                        loudest = map.Values[row, column];
                }
            }
        }
        if (double.IsInfinity(loudest))
            return plots;
        return [.. plots.Select(plot => plot.Map is { } map ? plot with { Map = map with { Darkest = loudest - 40, Brightest = loudest } } : plot)];
    }
}
