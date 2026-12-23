using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Core.Guide;

/// <summary>How hot the motors were after landing. The log does not contain it, so only the pilot knows.</summary>
public enum MotorHeat { Unknown, Fine, Hot }

public enum StepKind
{
    /// <summary>The log cannot answer enough. Record a better one.</summary>
    RecordAgain,

    /// <summary>The last change made it worse. Go back.</summary>
    GoBack,

    /// <summary>Hot motors come before everything else.</summary>
    CoolMotors,

    /// <summary>Look at the quad before changing settings.</summary>
    CheckQuad,

    /// <summary>Change one setting.</summary>
    ChangeSetting,

    /// <summary>No rule finds anything important.</summary>
    Done,
}

/// <summary>The one thing to do now.</summary>
/// <param name="Reason">The hint this step is based on, or null.</param>
/// <param name="Change">Commands, or null if this step needs none or the log contains no PIDs.</param>
/// <param name="NeedsHeatCheck">True if this step makes the motors warmer and the pilot has not said how warm they are.</param>
/// <param name="Later">Other hints. They wait, because only one change at a time shows what helped.</param>
public sealed record NextStep(StepKind Kind, Hint? Reason, PidChange? Change, bool NeedsHeatCheck, IReadOnlyList<Hint> Later);

public enum Area { Recording, Motors, Vibration, Roll, Pitch, Yaw }

public enum Light { Good, Attention, Unknown }

/// <param name="Reason">The hint behind the light, or null.</param>
public sealed record AreaState(Area Area, Light Light, Hint? Reason);

/// <summary>Turns all measured values into a few lights and one next step. Fixed rules, no artificial intelligence.</summary>
public static class TuningGuide
{
    public static IReadOnlyList<AreaState> Overview(FlightAnalysis flight, IReadOnlyList<Hint> hints, IReadOnlyList<LogCheckResult> checks)
    {
        AreaState Response(Area area, Axis axis)
        {
            Hint? hint = hints.FirstOrDefault(h => h.Axis == axis && !IsNoise(h.Code));
            return new AreaState(area, hint is null ? Light.Good : IsMissing(hint.Code) ? Light.Unknown : Light.Attention, hint);
        }

        Hint? motors = hints.FirstOrDefault(hint => hint.Code == HintCode.MotorsAtLimit);
        Hint? noise = hints.FirstOrDefault(hint => IsNoise(hint.Code));
        bool noiseIsKnown = flight.Noise.Any(axis => axis.Filtered is not null);
        return
        [
            new(Area.Recording, checks.All(check => check.State == CheckState.Good) ? Light.Good : Light.Attention, null),
            new(Area.Motors, motors is not null ? Light.Attention : flight.MotorLimitShare is null ? Light.Unknown : Light.Good, motors),
            new(Area.Vibration, noise is not null ? Light.Attention : noiseIsKnown ? Light.Good : Light.Unknown, noise),
            Response(Area.Roll, Axis.Roll), Response(Area.Pitch, Axis.Pitch), Response(Area.Yaw, Axis.Yaw),
        ];
    }

    /// <param name="before">The flight before the last change, if it is open.</param>
    public static NextStep Next(FlightAnalysis flight, IReadOnlyList<Hint> hints, MotorHeat heat, FlightAnalysis? before = null, FlightComparison? comparison = null)
    {
        LogSettings settings = flight.Log.Settings;
        Hint[] problems = [.. hints.Where(hint => !IsMissing(hint.Code) && hint.Code != HintCode.NothingFound)];

        if (heat == MotorHeat.Hot)
        {
            PidChange? lessD = PidChange.Create(settings, pid => pid.Axis == Axis.Yaw ? pid : PidSliders.Apply(pid, new PidFactors(D: 0.9)));
            return new NextStep(StepKind.CoolMotors, null, lessD, false, problems);
        }

        if (before is not null && comparison is { Verdict: Verdict.Worse, Settings.Count: > 0 })
        {
            IReadOnlyList<AxisPid> old = PidSliders.FromLog(before.Log.Settings);
            PidChange? back = comparison.OnlyPidsChanged
                ? PidChange.Create(settings, pid => old.FirstOrDefault(other => other.Axis == pid.Axis) ?? pid)
                : null;
            return new NextStep(StepKind.GoBack, null, back, false, problems);
        }

        // A guess is not a reason to change a setting. Looking at the quad never hurts.
        Hint? next = problems.FirstOrDefault(hint => hint.Confidence > Confidence.Low || KindOf(hint.Code) == StepKind.CheckQuad);
        Hint[] later = [.. problems.Where(hint => hint != next)];
        if (next is not null)
        {
            PidChange? change = ChangeFor(next, settings);
            bool heats = next.Code is HintCode.OvershootRaiseD or HintCode.SlowRaiseP;
            return new NextStep(KindOf(next.Code), next, change, heats && heat == MotorHeat.Unknown, later);
        }

        // Roll and pitch decide how a quad feels. Yaw alone is not worth another test flight.
        Hint? blind = hints.FirstOrDefault(hint => IsMissing(hint.Code) && hint.Axis is Axis.Roll or Axis.Pitch);
        // These hints get more certain with more data. The others are only ideas and would stay uncertain.
        bool isUnsure = later.Any(hint => hint.Axis is Axis.Roll or Axis.Pitch
            && hint.Code is HintCode.OvershootRaiseD or HintCode.OvershootLowerP or HintCode.SlowRaiseP);
        return new NextStep(blind is not null || isUnsure ? StepKind.RecordAgain : StepKind.Done, blind, null, false, later);
    }

    private static StepKind KindOf(HintCode code) => code switch
    {
        HintCode.MotorsAtLimit => StepKind.RecordAgain,
        HintCode.MotorVibrates or HintCode.RpmFilterOff or HintCode.NoiseAfterFilters or HintCode.PeakInDTerm => StepKind.CheckQuad,
        _ => StepKind.ChangeSetting,
    };

    private static PidChange? ChangeFor(Hint hint, LogSettings settings)
    {
        // The hint already contains the old and the new value as its last two values.
        if (hint.Axis is not { } axis || hint.Values is not [.., int from, int to] || from <= 0)
            return null;
        return PidChange.Create(settings, pid => pid.Axis != axis ? pid : hint.Code switch
        {
            HintCode.OvershootLowerP or HintCode.SlowRaiseP => pid with { P = to },
            HintCode.SettlesTooLowRaiseI => pid with { I = to },
            // Some Betaflight versions have two D values. They must stay in proportion.
            HintCode.OvershootRaiseD => pid with { D = to, D2 = pid.D2 is { } second ? Math.Round(second * to / from) : null },
            _ => pid,
        });
    }

    public static bool IsMissing(HintCode code) => code is HintCode.NotEnoughData or HintCode.MissingField or HintCode.GyroDoesNotFollow;

    private static bool IsNoise(HintCode code) => code is HintCode.MotorVibrates or HintCode.NoiseAfterFilters or HintCode.RpmFilterOff or HintCode.PeakInDTerm;
}
