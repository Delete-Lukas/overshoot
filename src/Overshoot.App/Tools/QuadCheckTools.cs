using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Which motor or propeller shakes, works too hard or loses its rhythm?</summary>
public sealed class MotorTool(AppSettings settings) : ToolViewModel("motors", settings)
{
    private static readonly string[] Colors = [ChartColors.Blue, ChartColors.Orange, ChartColors.Aqua, ChartColors.Yellow];

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        ToolInput flight = flights[0];
        if (AnalysisCache.Get(flight, cancel).Motors is not { } report)
            return new ToolResult { Notes = [L["motors_none"]] };

        string Motor(int number) => $"{L.Format("series_motor", number)} ({L[$"motor_place_{number}"]})";
        var notes = new List<string>();
        bool hasSpeeds = report.Motors.All(motor => motor.Speed is not null);
        if (report.Suspect is { } suspect)
            notes.Add(L.Format("motors_suspect", Motor(suspect.Number), suspect.Vibration / suspect.Others));
        else if (report.VibrationWindows >= MotorCheck.FewestWindows)
            notes.Add(L["motors_no_suspect"]);
        else if (hasSpeeds)
            notes.Add(L["motors_not_separable"]);
        if (report.Balance is { } balance)
        {
            (double Value, string Plus, string Minus)[] pairs = [(balance.Back, "back", "front"), (balance.Right, "right", "left"), (balance.Diagonal, "14", "23")];
            string[] uneven = [.. pairs.Where(pair => Math.Abs(pair.Value) > MotorReport.UnevenBalance)
                .Select(pair => L.Format($"motors_uneven_{(pair.Value > 0 ? pair.Plus : pair.Minus)}", Math.Abs(pair.Value)))];
            notes.AddRange(uneven.Length > 0 ? uneven : [L["motors_balanced"]]);
        }
        notes.AddRange(report.Motors.Where(motor => motor.Stalls.Count > 0).Select(motor => L.Format("motors_stall", Motor(motor.Number), motor.Stalls.Count, motor.Stalls[0])));

        var byThrottle = new List<PlotLine>();
        for (int motor = 0; motor < 4; motor++)
        {
            int[] known = [.. Enumerable.Range(0, 10).Where(step => !double.IsNaN(report.ByThrottle[motor, step]))];
            if (known.Length > 0)
                byThrottle.Add(new PlotLine(L.Format("series_motor", motor + 1), Colors[motor], [.. known.Select(step => step * 10.0 + 5)], [.. known.Select(step => report.ByThrottle[motor, step])]));
        }
        string noSpeeds = Missing("eRPM[0..3], motor_poles");
        return new ToolResult
        {
            Columns = 2, Notes = notes,
            Plots =
            [
                new PlotModel(L["motors_vibration"], "%", "deg/s") { Lines = byThrottle, Message = byThrottle.Count > 0 ? "" : hasSpeeds ? L["motors_not_separable"] : noSpeeds },
                new PlotModel(L["motors_speed"], "s", "Hz")
                {
                    Lines = hasSpeeds ? [.. Enumerable.Range(0, 4).Select(motor => Overview(flight, Signals.MotorHz(flight.Log, motor)!, L.Format("series_motor", motor + 1), Colors[motor]))] : [],
                    Message = hasSpeeds ? "" : noSpeeds,
                },
            ],
            Table = new Table(["", L["motors_vibration_short"], L["motors_power"], L["motors_speed_short"], L["motors_stalls"]],
                [.. report.Motors.Select(motor => new TableRow([Motor(motor.Number), Number(motor.Vibration, "0.0", "deg/s"), Number(motor.Output, "0", "%"), Number(motor.Speed, "0", "Hz"),
                    hasSpeeds ? motor.Stalls.Count.ToString(L.Culture) : "–"], Colors[motor.Number - 1], report.Suspect?.Number == motor.Number)
                    { Time = motor.Stalls.Count > 0 ? motor.Stalls[0] : null })]),
        };
    }

    /// <summary>Averages of short parts. Thousands of points would only be a thick line.</summary>
    private static PlotLine Overview(ToolInput flight, float[] values, string name, string color)
    {
        (int first, int last) = Signals.Indexes(flight.Log, flight.Range);
        int part = Math.Max(1, (last - first + 1) / 400), count = (last - first + 1) / part;
        return new PlotLine(name, color, [.. Enumerable.Range(0, count).Select(i => flight.Log.Time[first + i * part + part / 2])],
            [.. Enumerable.Range(0, count).Select(i => values.AsSpan(first + i * part, part).ToArray().Average(value => (double)value))]);
    }
}

/// <summary>How much the quad shakes in its own turbulent air.</summary>
public sealed class PropwashTool(AppSettings settings) : ToolViewModel("propwash", settings)
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        var lines = new List<PlotLine>();
        var rows = new List<TableRow>();
        var missing = new List<string>();
        foreach (ToolInput flight in flights)
        {
            PropwashReport report = AnalysisCache.Get(flight, cancel).Propwash!;
            if (report.Typical is not { } typical)
            {
                missing.Add(report.Missing.Length > 0 ? Missing(report.Missing) : L.Format("propwash_none", report.Skipped));
                continue;
            }
            // Every event is drawn as a thin column.
            lines.Add(new PlotLine(flight.Name, flight.Color, [.. report.Events.SelectMany(e => (double[])[e.Time - 0.05, e.Time - 0.05, e.Time + 0.05, e.Time + 0.05])],
                [.. report.Events.SelectMany(e => (double[])[0, e.Shaking, e.Shaking, 0])]));
            rows.Add(new TableRow([$"{flight.Name} · {L["propwash_typical"]}", "", Number(typical, "0.0", "deg/s"), Number(report.Calm, "0.0", "deg/s"), Judge(typical)], flight.Color, true));
        }

        ToolInput main = flights[0];
        PropwashReport own = AnalysisCache.Get(main, cancel).Propwash!;
        var notes = new List<string>();
        var worstPlot = new PlotModel(L["propwash_worst"], "s", "deg/s") { Message = string.Join(Environment.NewLine, missing.Distinct()) };
        if (own.Typical is { } value)
        {
            notes.Add(L[value < PropwashReport.Little ? "propwash_little" : value < PropwashReport.Much ? "propwash_some" : "propwash_much"]);
            if (own.Events.Count < PropwashReport.FewestEvents)
                notes.Add(L["propwash_few"]);
            PropwashEvent worst = own.Events.MaxBy(e => e.Shaking)!;
            (int first, int last) = Signals.Indexes(main.Log, (Math.Max(0, worst.Time - 0.3), Math.Min(main.Log.Duration, worst.Time + 0.9)));
            double[] time = main.Log.Time[first..(last + 1)];
            double[] Part(string field) => Array.ConvertAll(main.Log.Get(field)![first..(last + 1)], v => (double)v);
            worstPlot = worstPlot with
            {
                Title = $"{L["propwash_worst"]} · {Name(worst.Axis)}",
                Lines = [new(L["series_gyro"], ChartColors.Blue, time, Part(FlightFields.Gyro(worst.Axis))), new(L["series_setpoint"], ChartColors.Orange, time, Part(FlightFields.Setpoint(worst.Axis)))],
                Markers = [new PlotMarker(worst.Time, L["propwash_moment"])],
            };
            rows.AddRange(own.Events.OrderByDescending(e => e.Shaking).Take(12).Select(e =>
                new TableRow([L.Format("propwash_at", e.Time), Name(e.Axis), Number(e.Shaking, "0.0", "deg/s"), "", Judge(e.Shaking)]) { Time = e.Time }));
        }
        return new ToolResult
        {
            Columns = 2, Notes = notes,
            Plots = [new PlotModel(L["propwash_events"], "s", "deg/s") { Lines = lines, Message = string.Join(Environment.NewLine, missing.Distinct()) }, worstPlot],
            Table = rows.Count == 0 ? null : new Table(["", L["info_axis"], L["propwash_shaking"], L["propwash_calm"], ""], rows),
        };
    }

    private static string Judge(double shaking) => L[shaking < PropwashReport.Little ? "level_little" : shaking < PropwashReport.Much ? "level_some" : "level_much"];
}

/// <summary>All open flights in one list: which one flew best, and what was changed between them?</summary>
public sealed class RankingTool(AppSettings settings) : ToolViewModel("ranking", settings, new ButtonsOption("order", "order_points", "order_points", "order_time"))
{
    /// <summary>All open flights in the order of the list, not only the compared ones.</summary>
    public IReadOnlyList<ToolInput> AllFlights { get; set; } = [];

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        IReadOnlyList<ToolInput> all = AllFlights;
        var results = new List<(ToolInput Flight, int? Points, TableRow Row)>();
        for (int i = 0; i < all.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            FlightAnalysis a = AnalysisCache.Get(all[i], cancel);
            int? points = FlightScore.Calculate(a).Points;
            string Both(Func<StepResponseResult, double?> read, string unit) => $"{Number(read(a.Steps[0]), "0")} / {Number(read(a.Steps[1]), "0")} {unit}";
            string changed = "";
            if (i > 0)
            {
                SettingDifference[] different = [.. SettingDifference.Find(all[i - 1].Log.Settings, all[i].Log.Settings).Where(d => LogSettings.GroupOf(d.Key) is SettingGroup.Pid or SettingGroup.Filter)];
                changed = different.Length == 0 ? L["ranking_same"] : string.Join(", ", different.Take(4).Select(d => $"{d.Key} {d.First ?? "–"} → {d.Second ?? "–"}")) + (different.Length > 4 ? " …" : "");
            }
            double? noise = a.Noise.Take(2).Max(axis => axis.Filtered?.Rms(TuningHints.NoiseStartsAtHz, double.MaxValue));
            results.Add((all[i], points, new TableRow(
            [
                all[i].Name, points is null ? "–" : points.Value.ToString(L.Culture), Both(step => step.Overshoot * 100, "%"), Both(step => step.Delay * 1000, "ms"),
                Number(noise, "0.0", "deg/s"), Number(a.Propwash?.Typical, "0.0", "deg/s"), a.Motors?.Suspect is { } bad ? bad.Number.ToString(L.Culture) : "–", changed,
            ], all[i].Color.Length > 0 ? all[i].Color : null, all[i].Log == flights[0].Log)));
        }

        var known = results.Select((result, i) => (Number: i + 1.0, result.Points)).Where(result => result.Points is not null).ToList();
        if (((ButtonsOption)Options[0]).Value == "order_points")
            results = [.. results.OrderByDescending(result => result.Points ?? -1)];
        return new ToolResult
        {
            Columns = 1,
            Plots = known.Count < 2 ? [] :
            [
                new PlotModel(L["ranking_progress"], "", L["ranking_points"])
                {
                    Lines = [new PlotLine(L["ranking_points"], ChartColors.Blue, [.. known.Select(k => k.Number)], [.. known.Select(k => (double)k.Points!.Value)])], YRange = (0, 105), XRange = (0.8, all.Count + 0.2), IsCount = true,
                },
            ],
            Notes = [L["ranking_note"], .. all.Count < 2 ? [L["ranking_more"]] : Array.Empty<string>()],
            Table = new Table(["", L["ranking_points"], $"{L["step_overshoot"]} R / P", $"{Capital(L["measure_Delay"])} R / P", Capital(L["measure_Noise"]), L["page_propwash"], L["ranking_motor"], L["ranking_changed"]],
                [.. results.Select(result => result.Row)]),
        };
    }
}
