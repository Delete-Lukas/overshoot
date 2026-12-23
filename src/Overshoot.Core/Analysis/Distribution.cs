using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>How often each value occurs.</summary>
/// <param name="Center">Middle of every step.</param>
/// <param name="Percent">Share of the time in percent. Everything together is 100, minus values outside the shown range.</param>
/// <param name="Mean">Average.</param>
/// <param name="MeanSize">Average without the sign.</param>
/// <param name="Largest">Largest value without the sign.</param>
/// <param name="Percentile95">95 % of the time the value is smaller than this (without the sign).</param>
public sealed record Distribution(double[] Center, double[] Percent, double Mean, double MeanSize, double Largest, double Percentile95)
{
    /// <returns>Null if there are no values in the range.</returns>
    public static Distribution? Calculate(FlightLog log, float[] values, double from, double to, int steps, (double Start, double End)? range = null)
    {
        (int first, int last) = Signals.Indexes(log, range);
        var counts = new int[steps];
        var sizes = new List<float>(last - first + 1);
        double sum = 0;
        double width = (to - from) / steps;
        for (int i = first; i <= last; i++)
        {
            float value = values[i];
            if (float.IsNaN(value))
                continue;
            sizes.Add(Math.Abs(value));
            sum += value;
            // The highest value belongs to the last step.
            double step = value == to ? steps - 1 : Math.Floor((value - from) / width);
            if (step >= 0 && step < steps)
                counts[(int)step]++;
        }
        if (sizes.Count == 0)
            return null;
        sizes.Sort();
        return new Distribution(
            [.. Enumerable.Range(0, steps).Select(i => from + (i + 0.5) * width)],
            [.. counts.Select(count => 100.0 * count / sizes.Count)],
            sum / sizes.Count, sizes.Average(size => (double)size), sizes[^1], sizes[(int)((sizes.Count - 1) * 0.95)]);
    }
}

/// <summary>How far the gyro is away from the setpoint, depending on how fast the quad should turn.</summary>
/// <param name="Setpoint">Middle of every step in deg/s (without the sign).</param>
/// <param name="MeanError">Average error in deg/s, NaN if there was too little data.</param>
/// <param name="StandardError">How exactly the average is known.</param>
public sealed record ErrorBySetpoint(double[] Setpoint, double[] MeanError, double[] StandardError)
{
    private const double SecondsNeeded = 0.2;

    /// <returns>Null if setpoint or gyro is missing.</returns>
    public static ErrorBySetpoint? Calculate(FlightLog log, Axis axis, double highest, int steps, (double Start, double End)? range = null)
    {
        if (log.Get(FlightFields.Setpoint(axis)) is not { } setpoint || Signals.Read(log, Signal.PidError, axis).Values is not { } error)
            return null;
        (int first, int last) = Signals.Indexes(log, range);
        var count = new int[steps];
        var sum = new double[steps];
        var squares = new double[steps];
        for (int i = first; i <= last; i++)
        {
            double size = Math.Abs(error[i]);
            int step = (int)Math.Min(steps * 2.0, Math.Abs(setpoint[i]) / highest * steps);
            if (double.IsNaN(size) || step >= steps)
                continue;
            count[step]++;
            sum[step] += size;
            squares[step] += size * size;
        }
        var mean = new double[steps];
        var standard = new double[steps];
        for (int i = 0; i < steps; i++)
        {
            bool enough = count[i] >= SecondsNeeded * log.SampleRate;
            mean[i] = enough ? sum[i] / count[i] : double.NaN;
            // Neighbouring samples are almost equal. About 50 independent values per second are assumed.
            double independent = Math.Max(1, count[i] / log.SampleRate * 50);
            standard[i] = enough ? Math.Sqrt(Math.Max(0, squares[i] / count[i] - mean[i] * mean[i]) / independent) : double.NaN;
        }
        return new ErrorBySetpoint([.. Enumerable.Range(0, steps).Select(i => (i + 0.5) * highest / steps)], mean, standard);
    }
}
