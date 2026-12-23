using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Shows how the quad reacts to a stick jump.</summary>
public sealed class StepTool(AppSettings settings) : ToolViewModel("step", settings,
    new ChoiceOption("view", "stepcurve", "stepcurve", "follow", "sensitivity"),
    new ChoiceOption("sticks", "allsticks", "allsticks", "slowsticks", "faststicks"),
    new NumberOption("min_input", StepResponse.SmallestStickInput, 10, 500, 5, "deg/s"),
    new ToggleOption("spread", true))
{
    private const double FastSticks = 500;

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string view = ((ChoiceOption)Options[0]).Value, sticks = ((ChoiceOption)Options[1]).Value;
        double smallest = ((NumberOption)Options[2]).Value;
        bool showSpread = ((ToggleOption)Options[3]).Value;
        var options = new StepOptions(sticks == "faststicks" ? Math.Max(smallest, FastSticks) : smallest, sticks == "slowsticks" ? FastSticks : null);

        (ToolInput Flight, Axis Axis)[] jobs = [.. Axes.SelectMany(axis => flights.Select(flight => (flight, axis)))];
        var results = new StepResponseResult[jobs.Length];
        Parallel.For(0, jobs.Length, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 4 },
            i => results[i] = StepResponse.Calculate(jobs[i].Flight.Log, jobs[i].Axis, jobs[i].Flight.Range, cancel, options));

        var plots = new List<PlotModel>();
        var rows = new List<TableRow>();
        foreach (Axis axis in Axes)
        {
            var lines = new List<PlotLine>();
            var bands = new List<PlotBand>();
            var messages = new List<string>();
            for (int i = 0; i < jobs.Length; i++)
            {
                if (jobs[i].Axis != axis)
                    continue;
                (ToolInput flight, StepResponseResult r) = (jobs[i].Flight, results[i]);
                rows.Add(new TableRow(
                [
                    $"{Name(axis)} · {flight.Name}", Number(r.Overshoot * 100, "0", "%"), Number(r.Delay * 1000, "0.0", "ms"), Number(r.RiseTime * 1000, "0.0", "ms"),
                    Number(r.FinalValue, "0.00"), Number(r.Frequencies?.Bandwidth, "0", "Hz"),
                    r.Frequencies?.ErrorPeak is { } peak ? $"{Number(peak.Value, "0.00")} · {Number(peak.Hz, "0", "Hz")}" : "–",
                    L.Format("value_windows", r.WindowsUsed, r.WindowsQuiet, r.WindowsRejected),
                ], flight.Color));

                if (r.Status != AnalysisStatus.Ok)
                {
                    messages.Add($"{flight.Name}: {Explain(r)}");
                    continue;
                }
                switch (view)
                {
                    case "stepcurve":
                        double[] ms = [.. r.Time.Select(t => t * 1000)];
                        lines.Add(new PlotLine(flight.Name, flight.Color, ms, r.Average));
                        if (showSpread && r.Low.Length > 0)
                            bands.Add(new PlotBand(flight.Color, ms, r.Low, r.High));
                        break;
                    case "follow" when r.Frequencies!.Hz.Length > 1:
                        lines.Add(new PlotLine(flight.Name, flight.Color, r.Frequencies.Hz, r.Frequencies.Follow));
                        break;
                    case "sensitivity" when r.Frequencies!.Hz.Length > 1:
                        lines.Add(new PlotLine(flight.Name, flight.Color, r.Frequencies.Hz, r.Frequencies.Error));
                        break;
                    default:
                        messages.Add($"{flight.Name}: {L["step_no_frequencies"]}");
                        break;
                }
            }
            plots.Add(new PlotModel(Name(axis), view == "stepcurve" ? "ms" : "Hz", "")
            {
                Lines = lines, Bands = bands, Message = string.Join(Environment.NewLine, messages),
                XRange = view == "stepcurve" ? (-StepResponse.SecondsBefore * 1000, StepResponse.ResponseSeconds * 1000) : null,
                YRange = (0, Math.Clamp(lines.Select(line => line.Y.Max()).DefaultIfEmpty(0).Max() * 1.1, 1.5, 3)),
            });
        }

        string[] withForward = [.. flights.Where(HasFeedforward).Select(flight => flight.Name)];
        return new ToolResult
        {
            Plots = plots,
            Table = new Table([L["info_axis"], L["step_overshoot"], L["step_delay"], L["step_rise"], L["step_final"], L["step_bandwidth"], L["step_errorpeak"], L["step_windows"]], rows),
            Notes = withForward.Length > 0 ? [L.Format("step_feedforward", string.Join(", ", withForward))] : [],
        };
    }

    public static string Explain(StepResponseResult result) => result.Status switch
    {
        AnalysisStatus.MissingField => Missing(result.MissingFields),
        AnalysisStatus.NotFollowing => L.Format("step_not_following", result.Explained),
        _ => L.Format("step_not_enough", result.WindowsUsed, StepResponse.FewestWindows, result.WindowsQuiet),
    };

    private static bool HasFeedforward(ToolInput flight) =>
        flight.Log.Settings.GetNumbers("ff_weight").Concat(flight.Log.Settings.GetNumbers("feedforward_weight")).Any(weight => weight > 0);
}
