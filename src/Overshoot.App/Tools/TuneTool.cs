using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Learns how the quad reacts and predicts what other PIDs would do, before anyone flies them.</summary>
public sealed class TuneTool : ToolViewModel
{
    public TuneTool(AppSettings settings) : base("tune", settings,
        new ButtonsOption("goal", "goal_balanced", "goal_calm", "goal_balanced", "goal_sharp", "goal_own"),
        Factor("own_p"), Factor("own_i"), Factor("own_d"), Factor("own_f"))
    {
        Goal.Changed += ShowSliders;
        ShowSliders();
        // Whoever moves a slider wants to see the own values.
        foreach (NumberOption option in Options.OfType<NumberOption>())
        {
            option.Changed += () =>
            {
                if (option.Value != 1)
                    Goal.Saved = "goal_own";
            };
        }
    }

    private void ShowSliders()
    {
        foreach (NumberOption option in Options.OfType<NumberOption>())
            option.IsVisible = Goal.Value == "goal_own";
    }

    private static NumberOption Factor(string key) => new(key, 1, 0.5, 1.5, 0.05, "×");

    private ButtonsOption Goal => (ButtonsOption)Options[0];

    /// <summary>The factors belong to the PIDs of one flight, so another flight starts at 1 again.</summary>
    protected override void OnMainFlightChanged(FlightLog log)
    {
        foreach (NumberOption option in Options.OfType<NumberOption>())
            option.Reset();
        if (Goal.Value == "goal_own")
            Goal.Reset();
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        ToolInput flight = flights[0];
        FlightAnalysis analysis = AnalysisCache.Get(flight, cancel);
        IReadOnlyList<AxisPid> pids = PidSliders.FromLog(flight.Log.Settings);
        bool hasD2 = pids.Any(pid => pid.D2 is > 0);
        double[] own = [.. Options.OfType<NumberOption>().Select(option => option.Value)];
        string goal = Goal.Value;

        var steps = new List<PlotModel>();
        var disturbances = new List<PlotModel>();
        var rows = new List<TableRow>();
        var notes = new List<string>();
        var changes = new Dictionary<Axis, GainFactors>();
        var newPids = new Dictionary<Axis, AxisPid>();
        bool isUnstable = false, goesOn = false, missesLimits = false, isLearned = false;
        foreach (Axis axis in Axes.Take(2))
        {
            cancel.ThrowIfCancellationRequested();
            var stepPlot = new PlotModel($"{Name(axis)} · {L["tune_step"]}", "ms", "") { XRange = (-20, 300) };
            var disturbancePlot = new PlotModel($"{Name(axis)} · {L["tune_disturbance"]}", "Hz", "×") { XRange = (0, 100) };
            IReadOnlyList<QuadModelFit> models = AnalysisCache.GetModels(flight, axis, cancel);
            QuadModelFit model = models[0];
            if (model.Status != FitStatus.Ok)
            {
                string reason = model.Status switch
                {
                    FitStatus.MissingField => Missing(model.MissingFields),
                    FitStatus.NotEnoughData => L["tune_not_enough"],
                    _ => L["tune_no_fit"],
                };
                steps.Add(stepPlot with { Message = reason });
                disturbances.Add(disturbancePlot with { Message = reason });
                continue;
            }

            isLearned = true;
            GainFactors factors = new(own[0], own[1], own[2], own[3]);
            if (goal != "goal_own")
            {
                TuneSuggestion suggestion = TuneFinder.Find(models,
                    goal switch { "goal_calm" => TuneGoal.Calm, "goal_sharp" => TuneGoal.Sharp, _ => TuneGoal.Balanced },
                    analysis.Noise[(int)axis].DTerm?.Rms(TuningHints.NoiseStartsAtHz, double.MaxValue), TuningHints.DTermNoiseLimit);
                factors = suggestion.Step;
                goesOn |= suggestion.NeedsMoreSteps;
                missesLimits |= !suggestion.ReachesLimits;
            }

            // Betaflight only knows whole numbers. The prediction uses exactly the values that will be entered.
            AxisPid? before = pids.FirstOrDefault(pid => pid.Axis == axis), after = before is null ? null : Change(before, factors);
            if (before is not null && after is not null)
            {
                static double Share(double? now, double? old, double wanted) => old is > 0 && now is { } value ? value / old.Value : wanted;
                factors = new GainFactors(Share(after.P, before.P, factors.P), Share(after.I, before.I, factors.I), Share(after.D, before.D, factors.D), Share(after.F, before.F, factors.F));
            }
            bool isChange = factors != new GainFactors();
            LoopPrediction now = model.Predict(new GainFactors()), next = model.Predict(factors);
            isUnstable |= !next.IsStable;
            if (isChange)
                changes[axis] = factors;
            if (isChange && after is not null)
                newPids[axis] = after;

            StepResponseResult measured = analysis.Steps[(int)axis];
            double[] Ms(double[] seconds) => [.. seconds.Select(t => t * 1000)];
            double[] hz = [.. Enumerable.Range(1, 100).Select(i => (double)i)];
            steps.Add(stepPlot with
            {
                Lines =
                [
                    new PlotLine(L["tune_measured"], ChartColors.Grey, Ms(measured.Time), measured.Average),
                    new PlotLine(L["tune_now"], ChartColors.Blue, Ms(now.Time), now.Step),
                    .. isChange && next.IsStable ? [new PlotLine(L["tune_next"], ChartColors.Orange, Ms(next.Time), next.Step)] : Array.Empty<PlotLine>(),
                ],
            });
            disturbances.Add(disturbancePlot with
            {
                Lines =
                [
                    new PlotLine(L["tune_now"], ChartColors.Blue, hz, [.. hz.Select(f => model.Disturbance(f, new GainFactors()))]),
                    .. isChange && next.IsStable ? [new PlotLine(L["tune_next"], ChartColors.Orange, hz, [.. hz.Select(f => model.Disturbance(f, factors))])] : Array.Empty<PlotLine>(),
                ],
            });

            string Pair(double? old, double? value, string format = "0", string unit = "") =>
                !isChange || Number(old, format) == Number(value, format) ? Number(old, format, unit) : $"{Number(old, format)} → {Number(value, format, unit)}";
            rows.Add(new TableRow(
            [
                Name(axis), Pair(before?.P, after?.P), Pair(before?.I, after?.I), Pair(before?.D, after?.D), .. hasD2 ? [Pair(before?.D2, after?.D2)] : Array.Empty<string>(), Pair(before?.F, after?.F),
                Pair(now.Overshoot * 100, next.IsStable ? next.Overshoot * 100 : null, "0", "%"), Pair(now.Delay * 1000, next.IsStable ? next.Delay * 1000 : null, "0", "ms"),
                Pair(now.Reserve, next.Reserve, "0", "°"), Number(model.Mismatch * 100, "0.0", "%"),
            ], null, isChange));
        }

        PidChange? commands = null;
        if (isLearned)
        {
            if (analysis.Motors?.Suspect is { } suspect)
                notes.Add(L.Format("tune_motor_first", suspect.Number));
            if (isUnstable)
                notes.Add(L["tune_unstable"]);
            else if (changes.Count == 0)
                notes.Add(L[goal == "goal_own" ? "tune_own_start" : missesLimits ? "tune_no_better" : "tune_good"]);
            else
                commands = PidChange.Create(flight.Log.Settings, pid => newPids.GetValueOrDefault(pid.Axis, pid));
            if (changes.Count > 0 && !isUnstable)
            {
                if (goesOn)
                    notes.Add(L["tune_first_step"]);
                else if (missesLimits)
                    notes.Add(L["tune_compromise"]);
                if (commands is null)
                    notes.Add(L["guide_no_pids"]);
                if (changes.Values.Any(k => k.D > 1 || k.P > 1))
                    notes.Add(L["hints_motor_temperature"]);
            }
            notes.Add(L["tune_note"]);
            if (flights.Count > 1)
                notes.Add(L.Format("only_main_flight", flight.Name));
        }
        return new ToolResult
        {
            Plots = [.. steps, .. disturbances], Columns = 2, Notes = notes,
            Table = rows.Count == 0 ? null : new Table([L["info_axis"], "P", "I", "D", .. hasD2 ? [SecondD(flight.Log.Settings)] : Array.Empty<string>(), "F", L["step_overshoot"], Capital(L["measure_Delay"]), L["tune_reserve"], L["tune_mismatch"]], rows),
        }.With(commands, flight.Log);
    }

    private static string SecondD(LogSettings log) => PidSliders.SecondD(log) == "d_max" ? "D max" : "D min";

    private static AxisPid Change(AxisPid pid, GainFactors k) => PidSliders.Apply(pid, new PidFactors(PI: k.P, I: k.P > 0 ? k.I / k.P : 1, D: k.D, F: k.F));
}

/// <summary>Finds low-pass frequencies that fit to the vibrations of this flight.</summary>
public sealed class FilterFinderTool : ToolViewModel
{
    public FilterFinderTool(AppSettings settings) : base("filterfinder", settings,
        new ButtonsOption("filter_choice", "filter_auto", "filter_auto", "filter_own"),
        new NumberOption("own_gyro", 1, 0.5, 1.5, 0.05, "×"), new NumberOption("own_dterm", 1, 0.5, 1.5, 0.05, "×"))
    {
        Options[0].Changed += ShowSliders;
        ShowSliders();
        foreach (NumberOption option in Options.OfType<NumberOption>())
        {
            option.Changed += () =>
            {
                if (option.Value != 1)
                    ((ButtonsOption)Options[0]).Saved = "filter_own";
            };
        }
    }

    private void ShowSliders()
    {
        foreach (NumberOption option in Options.OfType<NumberOption>())
            option.IsVisible = ((ButtonsOption)Options[0]).Value == "filter_own";
    }

    protected override void OnMainFlightChanged(FlightLog log)
    {
        foreach (ToolOption option in Options)
            option.Reset();
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        ToolInput flight = flights[0];
        FlightAnalysis analysis = AnalysisCache.Get(flight, cancel);
        if (FilterFinder.Create(analysis) is not { } finder)
            return new ToolResult { Notes = [Missing("gyroADC[0..1], gyro_lpf1_static_hz, gyro_lpf2_static_hz, dterm_lpf1_static_hz")] };

        bool isOwn = ((ButtonsOption)Options[0]).Value == "filter_own";
        FilterSuggestion suggestion = isOwn
            ? new FilterSuggestion(FilterAdvice.Good, ((NumberOption)Options[1]).Value, ((NumberOption)Options[2]).Value)
            : finder.Suggest();
        FilterPrediction now = finder.Predict(1, 1), next = finder.Predict(suggestion.Gyro, suggestion.DTerm);
        bool isChange = suggestion.Gyro != 1 || suggestion.DTerm != 1;
        PlotModel[] plots = [.. Axes.Take(2).Select(axis =>
        {
            Spectrum before = analysis.Noise[(int)axis].Filtered!;
            return new PlotModel($"{Name(axis)} · {L["choice_Gyro"]}", "Hz", "dB")
            {
                Lines =
                [
                    new PlotLine(L["tune_now"], ChartColors.Blue, before.Frequency, before.Decibel),
                    .. suggestion.Gyro != 1 && finder.PredictSpectrum(axis, suggestion.Gyro) is { } after
                        ? [new PlotLine(L["tune_next"], ChartColors.Orange, after.Frequency, after.Decibel)] : Array.Empty<PlotLine>(),
                ],
                XRange = (0, before.Frequency[^1]),
            };
        })];

        var notes = new List<string>();
        if (!isOwn)
            notes.Add(L[$"filter_advice_{suggestion.Advice}"]);
        PidChange? commands = FilterFinder.Commands(flight.Log.Settings, suggestion.Gyro, suggestion.DTerm);
        if (isChange && commands is null)
            notes.Add(L["filter_old_version"]);
        if (isChange && (suggestion.Gyro > 1 || suggestion.DTerm > 1))
            notes.Add(L["hints_motor_temperature"]);
        notes.Add(L["filter_finder_note"]);
        if (flights.Count > 1)
            notes.Add(L.Format("only_main_flight", flight.Name));

        TableRow Row(string name, double? before, double? after, string format, string unit) => new(isChange ? [name, Number(before, format, unit), Number(after, format, unit)] : [name, Number(before, format, unit)]);
        return new ToolResult
        {
            Plots = plots, Columns = 2, Notes = notes,
            Table = new Table(isChange ? ["", L["tune_now"], L["tune_next"]] : ["", L["tune_now"]],
            [
                Row(L["filter_gyro_factor"], 1, suggestion.Gyro, "0.00", "×"), Row(L["filter_dterm_factor"], 1, suggestion.DTerm, "0.00", "×"),
                Row(L["filter_gyro_noise"], now.GyroNoise, next.GyroNoise, "0.0", "deg/s"), Row(L["filter_dterm_noise"], now.DNoise, next.DNoise, "0.0", ""),
                Row(L["filter_gyro_delay"], now.GyroDelay * 1000, next.GyroDelay * 1000, "0.00", "ms"), Row(L["filter_dterm_delay"], now.DDelay * 1000, next.DDelay * 1000, "0.00", "ms"),
            ]),
        }.With(commands, flight.Log);
    }
}
