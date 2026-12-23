using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Guide;

public enum Measure { Overshoot, Delay, Noise }

/// <summary>"Same" also means that both values are good, so the difference does not matter.</summary>
public enum Change { Better, Same, Worse }

/// <summary>One value before and after. Overshoot is a share, delay is in seconds, noise in degrees per second.</summary>
public sealed record MeasureChange(Axis Axis, Measure Measure, double Before, double After, Change Change);

public enum Verdict
{
    Better,
    Same,
    Worse,

    /// <summary>Some values are better, others are worse.</summary>
    Mixed,

    /// <summary>At least one flight does not have enough data for an answer.</summary>
    Unclear,
}

/// <summary>Answers the question "Did my change help?" for two flights.</summary>
/// <param name="Settings">PID and filter settings that are different.</param>
public sealed record FlightComparison(Verdict Verdict, IReadOnlyList<MeasureChange> Changes, IReadOnlyList<SettingDifference> Settings)
{
    /// <summary>
    /// Two flights are never exactly the same. Smaller differences than these count as "same".
    /// They are rules of thumb like the limits of the hints.
    /// </summary>
    public const double OvershootStep = 0.05, DelayStep = 0.003, NoiseStep = 0.5, NoiseShare = 0.25;

    /// <summary>
    /// Less overshoot almost always costs a little time. As long as both values stay in the good range,
    /// such a trade is not a reason to call a change worse.
    /// </summary>
    public const double GoodOvershoot = 0.10, GoodDelay = TuningHints.SlowDelayLimit;

    public static FlightComparison Create(FlightAnalysis before, FlightAnalysis after)
    {
        var changes = new List<MeasureChange>();
        foreach (Axis axis in Enum.GetValues<Axis>())
        {
            StepResponseResult first = before.Steps[(int)axis], second = after.Steps[(int)axis];
            if (IsReliable(first) && IsReliable(second))
            {
                Add(axis, Measure.Overshoot, first.Overshoot, second.Overshoot, OvershootStep, GoodOvershoot);
                Add(axis, Measure.Delay, first.Delay, second.Delay, DelayStep, GoodDelay);
            }
            double? noiseBefore = NoiseOf(before, axis), noiseAfter = NoiseOf(after, axis);
            if (noiseBefore is { } noise)
                Add(axis, Measure.Noise, noiseBefore, noiseAfter, Math.Max(NoiseStep, noise * NoiseShare), 0);
        }

        // Noise alone does not say whether the quad flies better.
        bool isAnswered = changes.Any(change => change.Measure != Measure.Noise && change.Axis != Axis.Yaw);
        bool better = changes.Any(change => change.Change == Change.Better), worse = changes.Any(change => change.Change == Change.Worse);
        Verdict verdict = !isAnswered ? Verdict.Unclear
            : better && worse ? Verdict.Mixed
            : better ? Verdict.Better
            : worse ? Verdict.Worse : Verdict.Same;
        return new FlightComparison(verdict, changes, FindSettings(before.Log.Settings, after.Log.Settings));

        void Add(Axis axis, Measure measure, double? from, double? to, double step, double goodEnough)
        {
            if (from is not { } a || to is not { } b)
                return;
            double difference = Math.Max(b, goodEnough) - Math.Max(a, goodEnough);
            changes.Add(new MeasureChange(axis, measure, a, b, Math.Abs(difference) < step ? Change.Same : difference < 0 ? Change.Better : Change.Worse));
        }
    }

    /// <summary>How many different things were changed. Values that always change together count once.</summary>
    public int SettingsChanged
    {
        get
        {
            bool hasPids = Settings.Any(setting => IsPid(setting.Key));
            return Settings.Count(setting => !IsHelper(setting.Key) || (!hasPids && !setting.Key.StartsWith("simplified_", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>True if going back is possible by restoring only P, I, D and F.</summary>
    public bool OnlyPidsChanged => Settings.Count > 0 && Settings.All(setting => IsPid(setting.Key) || IsHelper(setting.Key));

    private static bool IsPid(string key) => key.ToLowerInvariant() is "rollpid" or "pitchpid" or "yawpid" or "ff_weight" or "feedforward_weight";

    private static bool IsHelper(string key) =>
        key.StartsWith("simplified_", StringComparison.OrdinalIgnoreCase) || key.ToLowerInvariant() is "d_min" or "d_max";

    private static IReadOnlyList<SettingDifference> FindSettings(LogSettings before, LogSettings after) =>
        // If one log has no settings at all, everything would look different.
        before.Get("rollPID") is null || after.Get("rollPID") is null
            ? []
            : [.. SettingDifference.Find(before, after).Where(difference => LogSettings.GroupOf(difference.Key) is SettingGroup.Pid or SettingGroup.Filter)];

    private static bool IsReliable(StepResponseResult step) =>
        step.Status == AnalysisStatus.Ok && step.WindowsUsed >= LogCheck.GoodWindows && step.Explained > 0.75;

    private static double? NoiseOf(FlightAnalysis flight, Axis axis) =>
        flight.Noise[(int)axis].Filtered is { Windows: >= 10 } spectrum ? spectrum.Rms(TuningHints.NoiseStartsAtHz, double.MaxValue) : null;
}
