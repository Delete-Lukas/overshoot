using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Guide;

public enum CheckCode
{
    /// <summary>{0} values per second.</summary>
    RecordingRate,

    /// <summary>{0} seconds.</summary>
    Duration,

    /// <summary>{0} usable windows on roll, {1} on pitch.</summary>
    StickMovement,

    /// <summary>The throttle went up to {0}.</summary>
    ThrottleRange,

    /// <summary>The gyro before the filters is in the log or not.</summary>
    UnfilteredGyro,

    /// <summary>PIDs and filters are in the log or not.</summary>
    Settings,

    /// <summary>{0} seconds are missing.</summary>
    Gaps,
}

public enum CheckState
{
    Good,

    /// <summary>Usable, but another recording would give a better answer.</summary>
    CouldBeBetter,

    /// <summary>Some questions cannot be answered with this log.</summary>
    Problem,
}

public sealed record LogCheckResult(CheckCode Code, CheckState State, params object[] Values);

/// <summary>Checks whether a log is good enough for tuning, before anyone trusts a result.</summary>
public static class LogCheck
{
    /// <summary>Vibrations are visible up to half of the recording rate. Motors reach about 500 Hz.</summary>
    public const double GoodRate = 1000, LowestRate = 500;
    public const double GoodDuration = 30, ShortestDuration = 10;

    /// <summary>The same number of windows that a hint needs for medium confidence.</summary>
    public const int GoodWindows = 15;

    /// <summary>In percent. Vibrations change with the throttle, so a high one is needed too.</summary>
    public const double GoodThrottle = 70;

    public static IReadOnlyList<LogCheckResult> Run(FlightAnalysis flight)
    {
        FlightLog log = flight.Log;
        double duration = flight.Range is { } range ? range.End - range.Start : log.Duration;
        var results = new List<LogCheckResult>
        {
            new(CheckCode.RecordingRate, Grade(log.SampleRate, GoodRate * 0.95, LowestRate * 0.95), log.SampleRate),
            new(CheckCode.Duration, Grade(duration, GoodDuration * 0.95, ShortestDuration), duration),
        };

        StepResponseResult roll = flight.Steps[(int)Axis.Roll], pitch = flight.Steps[(int)Axis.Pitch];
        // Without the setpoint nobody knows how much the sticks moved.
        if (roll.Status != AnalysisStatus.MissingField && pitch.Status != AnalysisStatus.MissingField)
        {
            results.Add(new(CheckCode.StickMovement, Grade(Math.Min(roll.WindowsUsed, pitch.WindowsUsed), GoodWindows, StepResponse.FewestWindows),
                roll.WindowsUsed, pitch.WindowsUsed));
        }
        if (HighestThrottle(flight) is { } throttle)
            results.Add(new(CheckCode.ThrottleRange, throttle >= GoodThrottle - 0.5 ? CheckState.Good : CheckState.CouldBeBetter, throttle / 100));

        results.Add(new(CheckCode.UnfilteredGyro, flight.Noise.Any(noise => noise.Unfiltered is not null) ? CheckState.Good : CheckState.CouldBeBetter));
        results.Add(new(CheckCode.Settings, log.Settings.Get("rollPID") is not null ? CheckState.Good : CheckState.Problem));
        if (log.Notices.FirstOrDefault(notice => notice.Code == NoticeCode.TimeGaps) is { } gaps)
            results.Add(new(CheckCode.Gaps, CheckState.CouldBeBetter, gaps.Values[1]));
        return results;
    }

    private static CheckState Grade(double value, double good, double lowest) =>
        value >= good ? CheckState.Good : value >= lowest ? CheckState.CouldBeBetter : CheckState.Problem;

    /// <summary>The throttle that was exceeded for 1 % of the time. A single wrong value does not count.</summary>
    private static double? HighestThrottle(FlightAnalysis flight)
    {
        if (FlightFields.ThrottlePercent(flight.Log) is not { } all)
            return null;
        double[] time = flight.Log.Time;
        (int first, int last) = flight.Range is { } r ? (SampleTiming.IndexAt(time, r.Start), SampleTiming.IndexAt(time, r.End)) : (0, all.Length - 1);
        float[] sorted = [.. all[first..(last + 1)].Where(float.IsFinite).Order()];
        return sorted.Length == 0 ? null : sorted[(int)((sorted.Length - 1) * 0.99)];
    }
}
