using System.Globalization;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Hints;

public enum HintCode
{
    /// <summary>Overshoot {0} (limit {1}), {2} windows. Try D from {3} to {4}.</summary>
    OvershootRaiseD,

    /// <summary>Overshoot {0} (limit {1}), {2} windows. Try P from {3} to {4}.</summary>
    OvershootLowerP,

    /// <summary>Delay {0} ms (limit {1}) and overshoot only {2}. Try P from {3} to {4}.</summary>
    SlowRaiseP,

    /// <summary>The curve settles at {0} (limit {1}). Try I from {2} to {3}.</summary>
    SettlesTooLowRaiseI,

    /// <summary>Noise after the filters {0} deg/s (limit {1}).</summary>
    NoiseAfterFilters,

    /// <summary>Peak at {0} Hz with {1} deg/s, {2} times the surroundings, and the RPM filter is off.</summary>
    RpmFilterOff,

    /// <summary>Motor {0} shakes the quad with {1} deg/s, {2} times more than the others.</summary>
    MotorVibrates,

    /// <summary>Peak in the D-term at {0} Hz, {1} times the surroundings.</summary>
    PeakInDTerm,

    /// <summary>Filtered noise only {0} deg/s (limit {1}), D-term noise only {2} (limit {3}).</summary>
    FiltersMayBeStrong,

    /// <summary>A motor is at its limit {0} of the time (limit {1}).</summary>
    MotorsAtLimit,

    /// <summary>Only {0} usable windows, {1} are needed. {2} windows had too little stick movement.</summary>
    NotEnoughData,

    /// <summary>The log lacks {0}.</summary>
    MissingField,

    /// <summary>The setpoint explains only {0} of the gyro movement (needed: {1}).</summary>
    GyroDoesNotFollow,

    /// <summary>No rule found a problem.</summary>
    NothingFound,
}

public enum Confidence { Low, Medium, High }

/// <summary>One hint. The app turns the code and the values into text.</summary>
/// <param name="Axis">Null if the hint is about the whole quad.</param>
/// <param name="Confidence">Null if the hint is only information.</param>
/// <param name="Values">The evidence: measured values and the limits they were compared with.</param>
public sealed record Hint(HintCode Code, Axis? Axis, Confidence? Confidence, params object[] Values);

/// <summary>
/// Simple rules that compare measured values with fixed limits. No artificial intelligence.
/// <para>
/// The limits are rules of thumb. They were not derived from test flights, so every hint shows
/// its numbers and suggests only one small change.
/// </para>
/// </summary>
public static class TuningHints
{
    public const double OvershootLimit = 0.20;
    public const double SlowDelayLimit = 0.025;
    public const double SlowOvershootLimit = 0.05;
    public const double FinalValueLimit = 0.85;
    public const double FilteredNoiseLimit = 5;
    public const double DTermNoiseLimit = 10;
    public const double QuietGyroLimit = 1;
    public const double QuietDTermLimit = 3;
    public const double PeakAmplitudeLimit = 2;
    public const double PeakProminenceLimit = 6;
    public const double DTermPeakAmplitudeLimit = 3;
    public const double DTermPeakProminenceLimit = 15;
    public const double MotorLimitShareLimit = 0.02;

    /// <summary>Slower movements come from flying, faster ones count as noise.</summary>
    public const double NoiseStartsAtHz = 80;

    private const double Highest = double.MaxValue;

    /// <summary>The hints, most important first.</summary>
    public static IReadOnlyList<Hint> Find(FlightAnalysis flight)
    {
        var problems = new List<Hint>();
        var missing = new List<Hint>();
        LogSettings settings = flight.Log.Settings;

        if (flight.MotorLimitShare is { } share && share > MotorLimitShareLimit)
            problems.Add(new Hint(HintCode.MotorsAtLimit, null, Confidence.High, share, MotorLimitShareLimit));

        if (flight.Motors?.Suspect is { } motor)
            problems.Add(new Hint(HintCode.MotorVibrates, null, flight.Motors.VibrationWindows >= 40 ? Confidence.Medium : Confidence.Low, motor.Number, motor.Vibration, motor.Vibration / motor.Others));

        foreach (Axis axis in Enum.GetValues<Axis>())
        {
            CheckNoise(axis, flight.Noise[(int)axis], settings, problems);
            CheckStep(flight.Steps[(int)axis], flight.Noise[(int)axis], settings, problems, missing);
        }

        // Only useful if nothing else is wrong: less filtering makes every other problem worse.
        if (problems.Count == 0 && missing.Count == 0)
            CheckQuiet(flight, problems);
        if (problems.Count == 0 && missing.Count < 3)
            problems.Add(new Hint(HintCode.NothingFound, null, null));

        return [.. problems.OrderBy(hint => Order(hint.Code)).ThenByDescending(hint => hint.Confidence), .. missing];
    }

    /// <summary>Noise and motor problems come first, because they also disturb the step response.</summary>
    private static int Order(HintCode code) => code switch
    {
        HintCode.MotorsAtLimit => 0,
        HintCode.MotorVibrates => 1,
        HintCode.RpmFilterOff => 1,
        HintCode.NoiseAfterFilters => 2,
        HintCode.PeakInDTerm => 3,
        HintCode.OvershootLowerP or HintCode.OvershootRaiseD => 4,
        HintCode.SlowRaiseP => 5,
        HintCode.SettlesTooLowRaiseI => 6,
        _ => 7,
    };

    private static void CheckNoise(Axis axis, AxisNoise noise, LogSettings settings, List<Hint> hints)
    {
        // Few windows mean that one bad moment can decide the result.
        Confidence ConfidenceOf(Spectrum spectrum) => spectrum.Windows >= 40 ? Confidence.Medium : Confidence.Low;

        if (noise.Unfiltered is { } unfiltered
            && (settings.GetNumber("rpm_filter_harmonics") ?? settings.GetNumber("gyro_rpm_notch_harmonics")) == 0
            && unfiltered.StrongestPeak(NoiseStartsAtHz, Highest) is { } motor
            && motor.Amplitude > PeakAmplitudeLimit && motor.Prominence > PeakProminenceLimit)
        {
            hints.Add(new Hint(HintCode.RpmFilterOff, axis, ConfidenceOf(unfiltered), motor.Frequency, motor.Amplitude, motor.Prominence));
        }

        if (noise.Filtered is { } filtered && filtered.Rms(NoiseStartsAtHz, Highest) is var rms && rms > FilteredNoiseLimit)
            hints.Add(new Hint(HintCode.NoiseAfterFilters, axis, ConfidenceOf(filtered), rms, FilteredNoiseLimit));

        if (noise.DTerm is { } dTerm
            && dTerm.StrongestPeak(NoiseStartsAtHz, Highest) is { } peak
            && peak.Amplitude > DTermPeakAmplitudeLimit && peak.Prominence > DTermPeakProminenceLimit)
        {
            hints.Add(new Hint(HintCode.PeakInDTerm, axis, Confidence.Low, peak.Frequency, peak.Prominence));
        }
    }

    private static void CheckStep(StepResponseResult step, AxisNoise noise, LogSettings settings, List<Hint> problems, List<Hint> missing)
    {
        switch (step.Status)
        {
            case AnalysisStatus.MissingField:
                missing.Add(new Hint(HintCode.MissingField, step.Axis, null, step.MissingFields));
                return;
            case AnalysisStatus.NotEnoughData:
                missing.Add(new Hint(HintCode.NotEnoughData, step.Axis, null, step.WindowsUsed, StepResponse.FewestWindows, step.WindowsQuiet));
                return;
            case AnalysisStatus.NotFollowing:
                missing.Add(new Hint(HintCode.GyroDoesNotFollow, step.Axis, null, step.Explained, StepResponse.SmallestExplained));
                return;
        }

        Confidence confidence = ConfidenceOf(step);
        (int P, int I, int D)? pid = ReadPid(settings, step.Axis);

        if (step.Overshoot > OvershootLimit)
        {
            // More D brakes the movement, but it also makes noise and motor heat stronger.
            bool roomForD = pid is { D: > 0 } && noise.DTerm is { } dTerm && dTerm.Rms(NoiseStartsAtHz, Highest) < DTermNoiseLimit;
            problems.Add(roomForD
                ? new Hint(HintCode.OvershootRaiseD, step.Axis, confidence, step.Overshoot, OvershootLimit, step.WindowsUsed, pid!.Value.D, Change(pid.Value.D, 1.08))
                : new Hint(HintCode.OvershootLowerP, step.Axis, confidence, step.Overshoot, OvershootLimit, step.WindowsUsed, Known(pid?.P), Known(pid?.P, 0.94)));
        }
        else if (step.Axis != Axis.Yaw && step.Delay > SlowDelayLimit && step.Overshoot < SlowOvershootLimit)
        {
            problems.Add(new Hint(HintCode.SlowRaiseP, step.Axis, confidence,
                step.Delay * 1000, SlowDelayLimit * 1000, step.Overshoot, Known(pid?.P), Known(pid?.P, 1.06)));
        }

        if (step.FinalValue < FinalValueLimit)
        {
            problems.Add(new Hint(HintCode.SettlesTooLowRaiseI, step.Axis, Confidence.Low,
                step.FinalValue, FinalValueLimit, Known(pid?.I), Known(pid?.I, 1.1)));
        }
    }

    private static void CheckQuiet(FlightAnalysis flight, List<Hint> hints)
    {
        double[] gyro = [.. flight.Noise.Take(2).Select(noise => noise.Filtered?.Rms(NoiseStartsAtHz, Highest) ?? double.NaN)];
        double[] dTerm = [.. flight.Noise.Take(2).Select(noise => noise.DTerm?.Rms(NoiseStartsAtHz, Highest) ?? double.NaN)];
        // Comparisons with NaN are false, so missing data never leads to this hint.
        if (gyro.All(rms => rms < QuietGyroLimit) && dTerm.All(rms => rms < QuietDTermLimit))
            hints.Add(new Hint(HintCode.FiltersMayBeStrong, null, Confidence.Low, gyro.Max(), QuietGyroLimit, dTerm.Max(), QuietDTermLimit));
    }

    private static Confidence ConfidenceOf(StepResponseResult step)
    {
        // Distance between the lowest and highest flight section, averaged over the curve.
        double spread = step.Sections >= 2 ? step.High.Zip(step.Low, (high, low) => high - low).Average() : double.PositiveInfinity;
        if (step.WindowsUsed >= 40 && step.Explained > 0.9 && spread < 0.25)
            return Confidence.High;
        return step.WindowsUsed >= 15 && step.Explained > 0.75 && spread < 0.5 ? Confidence.Medium : Confidence.Low;
    }

    /// <summary>Reads "rollPID" = "45,80,35" as P, I and D.</summary>
    private static (int P, int I, int D)? ReadPid(LogSettings settings, Axis axis)
    {
        string[] parts = (settings.Get($"{axis}PID") ?? "").Split(',');
        if (parts.Length != 3)
            return null;
        var numbers = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }
        return (numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>A small change, but at least one step.</summary>
    private static int Change(int value, double factor)
    {
        int changed = (int)Math.Round(value * factor);
        return changed != value ? changed : value + Math.Sign(factor - 1);
    }

    /// <summary>The value, or "?" if the log does not contain it.</summary>
    private static object Known(int? value, double? factor = null) =>
        value is not { } number ? "?" : factor is { } f ? Change(number, f) : number;
}
