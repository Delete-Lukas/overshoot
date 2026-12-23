using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Shows how far the quad is away from what the sticks ask for.</summary>
public sealed class ErrorTool(AppSettings settings) : ToolViewModel("error", settings,
    new NumberOption("error_range", 100, 20, 500, 10, "deg/s"))
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        double range = ((NumberOption)Options[0]).Value;
        (double from, double to, int steps) = Distribution.WholeNumberSteps(-range, range, 100);
        var distributions = new List<PlotModel>();
        var bySetpoint = new List<PlotModel>();
        var rows = new List<TableRow>();
        foreach (Axis axis in Axes)
        {
            cancel.ThrowIfCancellationRequested();
            var shares = new List<PlotLine>();
            var errors = new List<PlotLine>();
            var bands = new List<PlotBand>();
            var missing = new List<string>();
            foreach (ToolInput flight in flights)
            {
                SignalData data = Signals.Read(flight.Log, Signal.PidError, axis);
                if (data.Values is null || Distribution.Calculate(flight.Log, data.Values, from, to, steps, flight.Range) is not { } d)
                {
                    missing.Add(Missing(data.Missing));
                    continue;
                }
                shares.Add(new PlotLine(flight.Name, flight.Color, d.Center, d.Percent));
                rows.Add(new TableRow([$"{Name(axis)} · {flight.Name}", Number(d.MeanSize), Number(d.Percentile95), Number(d.Largest), Number(d.Mean, "0.00")], flight.Color));

                float[] setpoint = flight.Log.Get(FlightFields.Setpoint(axis))!;
                double highest = Math.Max(100, setpoint.Max(Math.Abs));
                if (ErrorBySetpoint.Calculate(flight.Log, axis, highest, 20, flight.Range) is { } by)
                {
                    int[] known = [.. Enumerable.Range(0, by.Setpoint.Length).Where(i => !double.IsNaN(by.MeanError[i]))];
                    if (known.Length > 1)
                    {
                        double[] x = [.. known.Select(i => by.Setpoint[i])];
                        errors.Add(new PlotLine(flight.Name, flight.Color, x, [.. known.Select(i => by.MeanError[i])]));
                        bands.Add(new PlotBand(flight.Color, x,
                            [.. known.Select(i => by.MeanError[i] - by.StandardError[i])], [.. known.Select(i => by.MeanError[i] + by.StandardError[i])]));
                    }
                }
            }
            string message = string.Join(Environment.NewLine, missing.Distinct());
            distributions.Add(new PlotModel($"{Name(axis)} · {L["error_distribution"]}", "deg/s", "%") { Lines = shares, Message = message });
            bySetpoint.Add(new PlotModel($"{Name(axis)} · {L["error_by_setpoint"]}", "deg/s", "deg/s") { Lines = errors, Bands = bands, Message = message });
        }
        return new ToolResult
        {
            Plots = [.. distributions, .. bySetpoint],
            Table = new Table([L["info_axis"], L["stat_mean_size"], L["stat_p95"], L["stat_largest"], L["stat_mean"]], rows),
        };
    }
}

/// <summary>Shows how the quad was really flown.</summary>
public sealed class StatisticsTool(AppSettings settings) : ToolViewModel("statistics", settings,
    new ChoiceOption("signal", nameof(Signal.Setpoint), [.. SpectrumTool.SignalIds, "motors", "rpm", "power"]))
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string chosen = ((ChoiceOption)Options[0]).Value;
        // One chart for each axis, motor or value.
        (string Title, string Unit, Func<FlightLog, SignalData> Read)[] charts = chosen switch
        {
            "motors" => [.. Enumerable.Range(0, 4).Select(i => (L.Format("series_motor", i + 1), "%", (Func<FlightLog, SignalData>)(log => new(MotorPercent(log, i), $"motor[{i}], motorOutput"))))],
            "rpm" => [.. Enumerable.Range(0, 4).Select(i => (L.Format("series_motor", i + 1), "Hz", (Func<FlightLog, SignalData>)(log => new(Signals.MotorHz(log, i), $"eRPM[{i}], motor_poles"))))],
            "power" =>
            [
                (L["series_throttle"], "%", log => new(FlightFields.ThrottlePercent(log), "setpoint[3], rcCommand[3]")),
                (L["choice_battery"], "V", log => new(Signals.BatteryVolts(log), "vbatLatest, vbatcellvoltage")),
            ],
            _ => [.. Axes.Select(axis => (Name(axis), chosen is "P" or "I" or "D" or "F" or "PidSum" ? "" : "deg/s", (Func<FlightLog, SignalData>)(log => Signals.Read(log, Enum.Parse<Signal>(chosen), axis))))],
        };

        var plots = new List<PlotModel>();
        var rows = new List<TableRow>();
        foreach ((string title, string unit, Func<FlightLog, SignalData> read) in charts)
        {
            cancel.ThrowIfCancellationRequested();
            (ToolInput Flight, SignalData Data)[] inputs = [.. flights.Select(flight => (flight, read(flight.Log)))];
            float[] all = [.. inputs.Where(input => input.Data.Values is not null).SelectMany(input => input.Data.Values!).Where(float.IsFinite)];
            var lines = new List<PlotLine>();
            if (all.Length > 0)
            {
                (double low, double high) = (all.Min(), all.Max());
                if (high - low < 1e-6)
                    (low, high) = (low - 1, high + 1);
                int steps = 80;
                if (all.All(float.IsInteger))
                    (low, high, steps) = Distribution.WholeNumberSteps(low, high, 100);
                foreach ((ToolInput flight, SignalData data) in inputs)
                {
                    if (data.Values is null || Distribution.Calculate(flight.Log, data.Values, low, high, steps, flight.Range) is not { } d)
                        continue;
                    lines.Add(new PlotLine(flight.Name, flight.Color, d.Center, d.Percent));
                    rows.Add(new TableRow([$"{title} · {flight.Name}", Number(d.Mean, "0.0", unit), Number(d.MeanSize, "0.0", unit), Number(d.Percentile95, "0.0", unit), Number(d.Largest, "0.0", unit)], flight.Color));
                }
            }
            plots.Add(new PlotModel(title, unit, "%")
            {
                Lines = lines,
                Message = string.Join(Environment.NewLine, inputs.Where(input => input.Data.Values is null).Select(input => Missing(input.Data.Missing)).Distinct()),
            });
        }
        return new ToolResult
        {
            Plots = plots, Columns = charts.Length == 4 ? 2 : charts.Length,
            Table = new Table(["", L["stat_mean"], L["stat_mean_size"], L["stat_p95"], L["stat_largest"]], rows),
        };
    }

    private static float[]? MotorPercent(FlightLog log, int motor) =>
        log.Get(FlightFields.Motor(motor)) is { } values && log.Settings.GetNumbers("motorOutput") is [var low, var high] && high > low
            ? Array.ConvertAll(values, value => (float)((value - low) / (high - low) * 100))
            : null;
}

/// <summary>Shows the settings of all compared flights next to each other.</summary>
public sealed class SetupTool(AppSettings settings) : ToolViewModel("setup", settings,
    new TextOption("search"), new ToggleOption("only_core", false), new ToggleOption("only_different", false))
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string search = ((TextOption)Options[0]).Value.Trim();
        bool onlyCore = ((ToggleOption)Options[1]).Value, onlyDifferent = ((ToggleOption)Options[2]).Value;
        var rows = new List<TableRow>();
        foreach (string key in flights.SelectMany(flight => flight.Log.Settings.All).Select(setting => setting.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(LogSettings.GroupOf))
        {
            string?[] values = [.. flights.Select(flight => flight.Log.Settings.Get(key))];
            bool isDifferent = values.Distinct().Count() > 1;
            if ((onlyDifferent && !isDifferent) || (onlyCore && LogSettings.GroupOf(key) == SettingGroup.Other)
                || !key.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            rows.Add(new TableRow([L[$"settings_{LogSettings.GroupOf(key)}"], key, .. values.Select(value => value ?? "–")], null, isDifferent));
        }
        string[] notes =
        [
            .. flights.Any(flight => flight.Log.Settings.Count == 0) ? [L["notice_NoSettings"]] : Array.Empty<string>(),
            .. flights.Count == 1 ? [L["setup_compare"]] : Array.Empty<string>(),
        ];
        return new ToolResult { Table = new Table([L["setup_group"], L["setup_name"], .. flights.Select(flight => flight.Name)], rows), Notes = notes };
    }
}
