using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>A coloured sign with a title and one sentence. The sign also has its own shape, not only a colour.</summary>
public sealed record GuideSign(Light State, string Title, string Text);

/// <summary>The one thing to do now, ready to be shown. Empty texts are hidden.</summary>
public sealed record GuideStep(string Kind, string Title, string Badge, string Feel, string Why, string Do, string Warning, string Commands, string Undo)
{
    /// <summary>Commands from the demo must never end up on a real quad.</summary>
    public bool CanCopy { get; init; }
}

/// <summary>Answer to "Did it help?".</summary>
public sealed record GuideComparison(Light State, string Title, string Text, string Flights, string Settings, Table Values);

/// <summary>Everything on the page "Tuning guide".</summary>
public sealed record GuideModel(
    IReadOnlyList<GuideSign> Lights, GuideStep Step, string LaterTitle, IReadOnlyList<string> Later, GuideComparison? Comparison, IReadOnlyList<GuideSign> Checks)
{
    public bool HasLater => Later.Count > 0;
    public bool HasComparison => Comparison is not null;
    public bool HasNoComparison => Comparison is null;
}

/// <summary>The first page for beginners: is the log good, what to do next, and did it help?</summary>
public sealed class GuideTool(AppSettings settings) : ToolViewModel("guide", settings,
    new ButtonsOption("heat", "heat_unknown", "heat_unknown", "heat_fine", "heat_hot"))
{
    public ButtonsOption Heat => (ButtonsOption)Options[0];

    /// <summary>The answer belongs to one flight. An old "not hot" must not count for the next flight.</summary>
    protected override void OnMainFlightChanged(FlightLog log) => Heat.Reset();

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        MotorHeat heat = Heat.Value switch { "heat_fine" => MotorHeat.Fine, "heat_hot" => MotorHeat.Hot, _ => MotorHeat.Unknown };
        FlightAnalysis after = AnalysisCache.Get(flights[0], cancel);
        FlightAnalysis? before = flights.Count > 1 ? AnalysisCache.Get(flights[1], cancel) : null;
        FlightComparison? comparison = before is null ? null : FlightComparison.Create(before, after);

        IReadOnlyList<Hint> hints = TuningHints.Find(after);
        IReadOnlyList<LogCheckResult> checks = LogCheck.Run(after);
        NextStep next = TuningGuide.Next(after, hints, heat, before, comparison);
        return new ToolResult
        {
            Guide = new GuideModel(
                [.. TuningGuide.Overview(after, hints, checks).Select(ToSign)],
                ToStep(next, after.Log),
                L[next.Kind is StepKind.Done or StepKind.RecordAgain ? "guide_ideas" : "guide_later"],
                [.. next.Later.Select(hint => HintsTool.ToCard(hint).Title)],
                comparison is null ? null : ToComparison(comparison, flights),
                [.. checks.Select(ToSign)]),
        };
    }

    private static GuideSign ToSign(AreaState area)
    {
        string group = area.Area is Area.Roll or Area.Pitch or Area.Yaw ? "Response" : area.Area.ToString();
        string text = area is { Light: Light.Attention, Reason: { } reason } ? L[$"hint_{reason.Code}"] : L[$"area_{group}_{area.Light}"];
        return new GuideSign(area.Light, group == "Response" ? Name(Enum.Parse<Axis>(area.Area.ToString())) : L[$"area_{area.Area}"], text);
    }

    private static GuideSign ToSign(LogCheckResult check)
    {
        string ending = check.State == CheckState.Good ? "good" : "bad";
        return new GuideSign(check.State == CheckState.Good ? Light.Good : Light.Attention, L[$"check_{check.Code}"], L.Format($"check_{check.Code}_{ending}", check.Values));
    }

    private static GuideStep ToStep(NextStep next, FlightLog log)
    {
        string kind = L[$"step_{next.Kind}"];
        string warning = next switch
        {
            { NeedsHeatCheck: true } => L["guide_heat_first"],
            { Change: not null } when log.IsSynthetic => L["guide_demo_commands"],
            { Kind: StepKind.ChangeSetting or StepKind.CoolMotors, Change: null } => L["guide_no_pids"],
            _ => "",
        };
        // Commands that make motors warmer stay hidden until the pilot has checked the motors.
        PidChange? change = next.NeedsHeatCheck ? null : next.Change;
        (string commands, string undo) = (change?.Commands ?? "", change?.Undo ?? "");
        if (next.Reason is not { } hint || TuningGuide.IsMissing(hint.Code))
        {
            string why = next.Reason is { } missing ? L.Format($"hint_{missing.Code}_evidence", missing.Values) : L[$"step_{next.Kind}_why"];
            // Flying again does not help if this Betaflight version never records the field.
            string action = next.Reason?.Code == HintCode.MissingField ? L["guide_old_log"] : L[$"step_{next.Kind}_do"];
            return new GuideStep(kind, L[$"step_{next.Kind}_title"], "", "", why, action, warning, commands, undo) { CanCopy = !log.IsSynthetic };
        }

        Card card = HintsTool.ToCard(hint);
        // "from ? to ?" helps nobody.
        string what = hint.Values.Contains("?") ? L[$"guide_{hint.Code}_unknown"] : L.Format($"hint_{hint.Code}_change", hint.Values);
        return new GuideStep(kind, card.Title, card.Badge, L[$"feel_{hint.Code}"], L.Format($"hint_{hint.Code}_evidence", hint.Values), what, warning, commands, undo) { CanCopy = !log.IsSynthetic };
    }

    private static GuideComparison ToComparison(FlightComparison comparison, IReadOnlyList<ToolInput> flights)
    {
        TableRow[] rows = [.. comparison.Changes.Select(change =>
        {
            string Value(double value) => change.Measure switch
            {
                Measure.Overshoot => value.ToString("P0", L.Culture),
                Measure.Delay => Number(value * 1000, "0", "ms"),
                _ => Number(value, "0.0", "deg/s"),
            };
            return new TableRow([$"{Name(change.Axis)} · {L[$"measure_{change.Measure}"]}", Value(change.Before), Value(change.After), L[$"change_{change.Change}"]], null, change.Change != Change.Same);
        })];
        string changed = string.Join(", ", comparison.Settings.Take(8).Select(setting => $"{setting.Key} ({setting.First ?? "–"} → {setting.Second ?? "–"})"));
        if (comparison.Settings.Count > 8)
            changed += " …";
        bool areKnown = flights.Take(2).All(flight => flight.Log.Settings.Get("rollPID") is not null);
        string settings = !areKnown ? L["compare_settings_unknown"]
            : comparison.Settings.Count == 0 ? L["compare_settings_same"]
            : L.Format(comparison.SettingsChanged > 1 ? "compare_settings_many" : "compare_settings_one", changed);
        Light light = comparison.Verdict switch { Verdict.Better => Light.Good, Verdict.Worse or Verdict.Mixed => Light.Attention, _ => Light.Unknown };
        // "Keep the change" makes no sense if nothing was changed.
        bool nothingToKeep = areKnown && comparison.Settings.Count == 0 && comparison.Verdict == Verdict.Better;
        return new GuideComparison(light, L[$"verdict_{comparison.Verdict}"], nothingToKeep ? L["verdict_no_change"] : L[$"verdict_{comparison.Verdict}_text"],
            L.Format("compare_flights", flights[1].Name, flights[0].Name), settings,
            new Table(["", L["compare_before"], L["compare_after"], ""], rows));
    }
}
