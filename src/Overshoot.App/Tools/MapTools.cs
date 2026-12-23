using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Shows at which throttle which vibration appears.</summary>
public sealed class ThrottleTool(AppSettings settings) : ToolViewModel("throttle", settings,
    new ChoiceOption("signal1", nameof(Signal.GyroUnfiltered), SpectrumTool.SignalIds),
    new ChoiceOption("signal2", nameof(Signal.Gyro), ["off", .. SpectrumTool.SignalIds]),
    new ChoiceOption("signal3", nameof(Signal.D), ["off", .. SpectrumTool.SignalIds]),
    new ChoiceOption("frequencies", "allhz", "allhz", "to100hz"))
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        Signal[] signals = [.. Options.Take(3).Select(option => ((ChoiceOption)option).Value).Where(id => id != "off").Distinct().Select(Enum.Parse<Signal>)];
        bool onlyLow = ((ChoiceOption)Options[3]).Value == "to100hz";
        (ToolInput Flight, Signal Signal)[] columns = [.. signals.SelectMany(signal => flights.Select(flight => (flight, signal)))];
        PlotModel[] plots = new PlotModel[columns.Length * Axes.Length];
        Parallel.For(0, plots.Length, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 4 }, i =>
        {
            Axis axis = Axes[i / columns.Length];
            (ToolInput flight, Signal signal) = columns[i % columns.Length];
            string title = $"{Name(axis)} · {Name(signal)}" + (flights.Count > 1 ? $" · {flight.Name}" : "");
            var empty = new PlotModel(title, "Hz", "%");
            SignalData data = Signals.Read(flight.Log, signal, axis);
            if (data.Values is null)
            {
                plots[i] = empty with { Message = Missing(data.Missing) };
                return;
            }
            if (FlightFields.ThrottlePercent(flight.Log) is null)
            {
                plots[i] = empty with { Message = L["missing_throttle"] };
                return;
            }
            if (Noise.CalculateThrottleMap(flight.Log, data.Values, flight.Range, cancel) is not { } map)
            {
                plots[i] = empty with { Message = L["noise_too_short"] };
                return;
            }
            double half = map.Frequency[1] / 2;
            plots[i] = empty with
            {
                Map = new PlotMap(ToDecibel(map.Amplitude), -half, map.Frequency[^1] + half, 0, 100, 0, 1),
                XRange = (0, onlyLow ? 100 : map.Frequency[^1]), YRange = (0, 100),
            };
        });
        return new ToolResult { Plots = WithSameColors(plots), Columns = Math.Max(1, columns.Length), Notes = [L["map_note"]] };
    }
}

/// <summary>Shows when during the flight which vibration appeared.</summary>
public sealed class TimeTool(AppSettings settings) : ToolViewModel("time", settings,
    new ChoiceOption("signal", nameof(Signal.GyroUnfiltered), SpectrumTool.SignalIds),
    new ChoiceOption("frequencies", "allhz", "allhz", "to100hz"),
    new ToggleOption("rpm_lines", true))
{
    private const int Columns = 500;

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        Signal signal = Enum.Parse<Signal>(((ChoiceOption)Options[0]).Value);
        bool onlyLow = ((ChoiceOption)Options[1]).Value == "to100hz";
        bool showRpm = ((ToggleOption)Options[2]).Value;
        PlotModel[] plots = new PlotModel[flights.Count * Axes.Length];
        Parallel.For(0, plots.Length, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 4 }, i =>
        {
            Axis axis = Axes[i / flights.Count];
            ToolInput flight = flights[i % flights.Count];
            var empty = new PlotModel($"{Name(axis)} · {Name(signal)}" + (flights.Count > 1 ? $" · {flight.Name}" : ""), "s", "Hz");
            SignalData data = Signals.Read(flight.Log, signal, axis);
            if (data.Values is null)
            {
                plots[i] = empty with { Message = Missing(data.Missing) };
                return;
            }
            if (Noise.CalculateTimeMap(flight.Log, data.Values, Columns, flight.Range, cancel) is not { } map)
            {
                plots[i] = empty with { Message = L["noise_too_short"] };
                return;
            }
            double half = map.Frequency[1] / 2;
            plots[i] = empty with
            {
                Map = new PlotMap(ToDecibel(map.Amplitude), map.Start, map.End, -half, map.Frequency[^1] + half, 0, 1),
                Lines = showRpm ? [.. MotorLines(flight), .. NotchLines(flight)] : [],
                XRange = (map.Start, map.End), YRange = (0, onlyLow ? 100 : map.Frequency[^1]),
            };
        });
        return new ToolResult { Plots = WithSameColors(plots), Columns = flights.Count, Notes = [L["map_note"]] };
    }

    /// <summary>The average speed of the four motors.</summary>
    private static IEnumerable<PlotLine> MotorLines(ToolInput flight)
    {
        float[][] motors = [.. Enumerable.Range(0, 4).Select(i => Signals.MotorHz(flight.Log, i)).OfType<float[]>()];
        if (motors.Length > 0)
            yield return Thin(flight, L["choice_rpm"], ChartColors.Orange, i => motors.Average(motor => motor[i]));
    }

    private static IEnumerable<PlotLine> NotchLines(ToolInput flight) =>
        Signals.DynamicNotchHz(flight.Log).Select((values, n) => Thin(flight, L.Format("dynamic_notch", n + 1), ChartColors.Yellow, i => values[i]));

    /// <summary>A line with only as many points as the screen can show.</summary>
    private static PlotLine Thin(ToolInput flight, string name, string color, Func<int, double> value)
    {
        (int first, int last) = Signals.Indexes(flight.Log, flight.Range);
        int step = Math.Max(1, (last - first) / 1500);
        int[] indexes = [.. Enumerable.Range(0, (last - first) / step + 1).Select(k => first + k * step)];
        return new PlotLine(name, color, [.. indexes.Select(i => flight.Log.Time[i])], [.. indexes.Select(value)]);
    }
}
