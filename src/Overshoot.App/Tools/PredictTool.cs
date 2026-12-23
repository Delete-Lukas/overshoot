using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>"What would happen if I change this PID value?" The pilot moves the real numbers and sees the answer at once.</summary>
public sealed class PredictTool : ToolViewModel
{
    private static readonly string[] Terms = ["p", "i", "d", "f"];

    /// <summary>The sliders go from 40 % to 200 % of the value as flown.</summary>
    private const double Lowest = 0.4, Highest = 2;

    private bool _isLinking;

    public PredictTool(AppSettings settings) : base("predict", settings,
        [
            new ButtonsOption("predict_axis", "predict_roll", "predict_roll", "predict_pitch"),
            new ToggleOption("predict_linked", true),
            .. ((string[])["roll", "pitch"]).SelectMany(axis => Terms.Select(term => new NumberOption($"{axis}_{term}", 0, 0, 1000, 1))),
        ])
    {
        Options[0].Changed += ShowSliders;
        for (int i = 0; i < 8; i++)
        {
            int index = i;
            Slider(index).Changed += () => MoveOtherAxis(index);
        }
        ShowSliders();
    }

    private NumberOption Slider(int index) => (NumberOption)Options[2 + index];

    private Axis Shown => ((ButtonsOption)Options[0]).Index == 1 ? Axis.Pitch : Axis.Roll;

    private void ShowSliders()
    {
        // A value of 0 did nothing in this flight, so nobody can know what more of it would do.
        for (int i = 0; i < 8; i++)
            Slider(i).IsVisible = i / 4 == (int)Shown && Slider(i).Start > 0;
    }

    /// <summary>Roll and pitch usually change by the same share.</summary>
    private void MoveOtherAxis(int index)
    {
        NumberOption moved = Slider(index), other = Slider((index + 4) % 8);
        if (_isLinking || !((ToggleOption)Options[1]).Value || moved.Start <= 0 || other.Start <= 0)
            return;
        _isLinking = true;
        other.Value = Math.Clamp(Math.Round(other.Start * moved.Value / moved.Start), other.Min, other.Max);
        _isLinking = false;
    }

    protected override void OnMainFlightChanged(FlightLog log)
    {
        IReadOnlyList<AxisPid> pids = PidSliders.FromLog(log.Settings);
        _isLinking = true;
        for (int i = 0; i < 8; i++)
        {
            AxisPid? pid = pids.FirstOrDefault(pid => (int)pid.Axis == i / 4);
            double start = pid is null ? 0 : (i % 4) switch { 0 => pid.P, 1 => pid.I, 2 => pid.D, _ => pid.F ?? 0 };
            Slider(i).StartAt(start, Math.Floor(start * Lowest), Math.Ceiling(start * Highest));
        }
        _isLinking = false;
        ShowSliders();
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        ToolInput flight = flights[0];
        IReadOnlyList<AxisPid> pids = PidSliders.FromLog(flight.Log.Settings);
        if (pids.Count < 2)
            return new ToolResult { Notes = [L["predict_no_pids"]] };

        FlightAnalysis analysis = AnalysisCache.Get(flight, cancel);
        Axis shown = Shown;
        var changes = new Dictionary<Axis, AxisPid>();
        var answers = new Dictionary<Axis, WhatIf>();
        var notes = new List<string>();
        bool isChange = false;
        string shownProblem = "";
        foreach (Axis axis in Axes.Take(2))
        {
            cancel.ThrowIfCancellationRequested();
            AxisPid before = pids.First(pid => pid.Axis == axis);
            GainFactors factors = Factors((int)axis);
            bool isChanged = factors != new GainFactors();
            isChange |= isChanged;
            if (axis != shown && !isChanged)
                continue;

            IReadOnlyList<QuadModelFit> models = AnalysisCache.GetModels(flight, axis, cancel);
            if (models[0].Status != FitStatus.Ok)
            {
                string reason = models[0].Status switch
                {
                    FitStatus.MissingField => Missing(models[0].MissingFields),
                    FitStatus.NotEnoughData => L["tune_not_enough"],
                    _ => L["tune_no_fit"],
                };
                if (axis == shown)
                    shownProblem = reason;
                else
                    notes.Add(L.Format("predict_other_axis_unknown", Name(axis), reason));
                continue;
            }
            answers[axis] = WhatIf.Calculate(models, factors, analysis.Noise[(int)axis].DTerm?.Rms(TuningHints.NoiseStartsAtHz, double.MaxValue));
            if (isChanged)
            {
                changes[axis] = before with
                {
                    P = Slider((int)axis * 4).Value, I = Slider((int)axis * 4 + 1).Value, D = Slider((int)axis * 4 + 2).Value,
                    D2 = before.D2 is { } d2 ? Math.Round(d2 * factors.D) : null, F = before.F is null ? null : Slider((int)axis * 4 + 3).Value,
                };
            }
        }

        // The most important sentence comes first, and it is about both axes.
        WhatIf[] changed = [.. answers.Where(answer => changes.ContainsKey(answer.Key)).Select(answer => answer.Value)];
        string dangerous = string.Join(", ", changes.Keys.Where(axis => answers[axis].IsDangerous).Select(Name));
        if (dangerous.Length > 0)
            notes.Insert(0, L.Format("predict_danger", dangerous));
        else if (changed.Any(answer => answer.IsRisky))
            notes.Insert(0, L["predict_risky"]);
        else if (changed.Length > 0)
            notes.Insert(0, L[changed.Any(answer => answer.IsStillLow) ? "predict_still_low" : "predict_ok"]);
        else if (!isChange && shownProblem.Length == 0)
            notes.Add(L["predict_start"]);
        if (changed.Any(answer => answer.IsFar))
            notes.Add(L["predict_far"]);
        if (analysis.Motors?.Suspect is { } suspect)
            notes.Add(L.Format("tune_motor_first", suspect.Number));
        if (Enumerable.Range(0, 4).Any(i => Slider((int)shown * 4 + i).Start == 0))
            notes.Add(L.Format("predict_zero", string.Join(", ", Enumerable.Range(0, 4).Where(i => Slider((int)shown * 4 + i).Start == 0).Select(i => Terms[i].ToUpperInvariant()))));
        notes.Add(L["predict_note"]);
        if (flights.Count > 1)
            notes.Add(L.Format("only_main_flight", flight.Name));

        PlotModel[] plots =
        [
            new($"{Name(shown)} · {L["tune_step"]}", "ms", "") { XRange = (-20, 300), Message = shownProblem },
            new($"{Name(shown)} · {L["predict_flick"]}", "ms", "deg/s") { Message = shownProblem },
            new($"{Name(shown)} · {L["tune_disturbance"]}", "Hz", "×") { XRange = (0, 100), Message = shownProblem },
        ];
        Table? table = null;
        if (answers.TryGetValue(shown, out WhatIf? result))
        {
            QuadModelFit model = AnalysisCache.GetModels(flight, shown, cancel)[0];
            GainFactors factors = Factors((int)shown);
            // An unstable curve would grow without end, so it is not drawn.
            bool hasNew = changes.ContainsKey(shown) && result.New.IsStable;
            StepResponseResult measured = analysis.Steps[(int)shown];
            double[] Ms(double[] seconds) => [.. seconds.Select(t => t * 1000)];
            double[] hz = [.. Enumerable.Range(1, 100).Select(i => (double)i)];
            PlotLine[] New(double[] x, Func<double[]> y) => hasNew ? [new(L["tune_next"], ChartColors.Orange, x, y())] : [];
            plots[0] = plots[0] with
            {
                Lines = [new(L["tune_measured"], ChartColors.Grey, Ms(measured.Time), measured.Average), new(L["tune_now"], ChartColors.Blue, Ms(result.Now.Time), result.Now.Step), .. New(Ms(result.New.Time), () => result.New.Step)],
            };
            plots[1] = FlickReplay.Find(flight.Log, shown, flight.Range) is not { } flick ? plots[1] with { Message = L["predict_no_flick"] } : plots[1] with
            {
                Title = $"{plots[1].Title} ({L.Format("propwash_at", flick.Start)})",
                Lines =
                [
                    new(L["series_setpoint"], ChartColors.Yellow, Ms(flick.Time), flick.Setpoint, true), new(L["tune_measured"], ChartColors.Grey, Ms(flick.Time), flick.Gyro),
                    new(L["tune_now"], ChartColors.Blue, Ms(flick.Time), flick.Predict(result.Now)), .. New(Ms(flick.Time), () => flick.Predict(result.New)),
                ],
            };
            plots[2] = plots[2] with
            {
                Lines = [new(L["tune_now"], ChartColors.Blue, hz, [.. hz.Select(f => model.Disturbance(f, new GainFactors()))]), .. New(hz, () => [.. hz.Select(f => model.Disturbance(f, factors))])],
            };
            table = new Table([L["predict_what"], L["tune_now"], L["tune_next"], L["predict_meaning"]], [.. result.Effects.Select(effect => Row(effect, result.New.IsStable))]);
        }

        PidChange? commands = dangerous.Length > 0 ? null : PidChange.Create(flight.Log.Settings, pid => changes.GetValueOrDefault(pid.Axis, pid));
        return new ToolResult { Plots = plots, Columns = 3, Notes = notes, Table = table }.With(commands, flight.Log);
    }

    private GainFactors Factors(int axis)
    {
        double Factor(int term) => Slider(axis * 4 + term) is { Start: > 0 } slider ? slider.Value / slider.Start : 1;
        return new GainFactors(Factor(0), Factor(1), Factor(2), Factor(3));
    }

    private static TableRow Row(Effect effect, bool isStable)
    {
        string Text(double value) => effect.Kind switch
        {
            EffectKind.Bounce => Number(value * 100, "0", "%"),
            EffectKind.Delay => Number(value * 1000, "0.0", "ms"),
            EffectKind.Reserve => value >= 180 ? "> 90 °" : Number(value, "0", "°"),
            EffectKind.MotorNoise => Number(value, "0.0"),
            EffectKind.Wind => Number(value * 100, "0.0", "%"),
            _ => Number(value * 100, "0", "%"),
        };
        string color = effect.Level switch
        {
            EffectLevel.Better => ChartColors.Aqua, EffectLevel.Worse => ChartColors.Yellow, EffectLevel.Danger => "#E5484D", _ => ChartColors.Grey,
        };
        // Without a stable flight, only the warning makes sense.
        bool isKnown = isStable || effect.Kind == EffectKind.Reserve;
        return new TableRow([L[$"effect_{effect.Kind}"], Text(effect.Now), isKnown ? Text(effect.New) : "–", isKnown ? L[$"effect_{effect.Kind}_{effect.Level}"] : "–"],
            isKnown ? color : ChartColors.Grey, effect.Level == EffectLevel.Danger);
    }
}
