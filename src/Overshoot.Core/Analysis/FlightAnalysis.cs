using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>Spectra of one axis. A spectrum is null if the log does not contain the field or is too short.</summary>
public sealed record AxisNoise(Spectrum? Unfiltered, Spectrum? Filtered, Spectrum? DTerm);

/// <summary>All results of one flight that do not depend on what the user is looking at.</summary>
public sealed class FlightAnalysis
{
    public required FlightLog Log { get; init; }

    /// <summary>The analysed part of the flight in seconds, or null for all of it.</summary>
    public (double Start, double End)? Range { get; init; }

    /// <summary>Roll, pitch, yaw.</summary>
    public required IReadOnlyList<StepResponseResult> Steps { get; init; }

    /// <summary>Roll, pitch, yaw.</summary>
    public required IReadOnlyList<AxisNoise> Noise { get; init; }

    /// <summary>Share of the time in which at least one motor runs at its limit, or null if unknown.</summary>
    public double? MotorLimitShare { get; init; }

    /// <summary>Null if the log has no motor values.</summary>
    public MotorReport? Motors { get; init; }

    public PropwashReport? Propwash { get; init; }

    public static FlightAnalysis Calculate(FlightLog log, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        Axis[] axes = Enum.GetValues<Axis>();
        var steps = new StepResponseResult[axes.Length];
        var noise = new AxisNoise[axes.Length];

        // The three axes are independent, so they can be calculated at the same time.
        Parallel.ForEach(axes, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 3 }, axis =>
        {
            Spectrum? SpectrumOf(Signal signal) =>
                Signals.Read(log, signal, axis).Values is { } values ? Analysis.Noise.CalculateSpectrum(log, values, range, cancel) : null;

            steps[(int)axis] = StepResponse.Calculate(log, axis, range, cancel);
            noise[(int)axis] = new AxisNoise(
                SpectrumOf(Signal.GyroUnfiltered), SpectrumOf(Signal.Gyro), SpectrumOf(Signal.D));
        });

        return new FlightAnalysis
        {
            Log = log, Range = range, Steps = steps, Noise = noise, MotorLimitShare = MotorLimit(log, range),
            Motors = MotorCheck.Calculate(log, range, cancel), Propwash = Analysis.Propwash.Calculate(log, range, cancel),
        };
    }

    private static double? MotorLimit(FlightLog log, (double Start, double End)? range)
    {
        // "motorOutput" is the smallest and largest motor value, for example "158,2047".
        string[] limits = (log.Settings.Get("motorOutput") ?? "").Split(',');
        if (limits.Length != 2 || !int.TryParse(limits[0], out int low) || !int.TryParse(limits[1], out int high) || high <= low)
            return null;
        float[][] motors = [.. Enumerable.Range(0, 4).Select(i => log.Get(FlightFields.Motor(i))).OfType<float[]>()];
        if (motors.Length == 0)
            return null;

        double limit = high - (high - low) * 0.01;
        int first = range is { } r ? SampleTiming.IndexAt(log.Time, r.Start) : 0;
        int last = range is { } q ? SampleTiming.IndexAt(log.Time, q.End) : log.SampleCount - 1;
        int count = 0;
        for (int i = first; i <= last; i++)
        {
            foreach (float[] motor in motors)
            {
                if (motor[i] >= limit)
                {
                    count++;
                    break;
                }
            }
        }
        return (double)count / (last - first + 1);
    }
}
