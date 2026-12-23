namespace Overshoot.Core.Logs;

/// <summary>Measures the sample rate and finds gaps, using only the time column.</summary>
public static class SampleTiming
{
    /// <summary>A pause longer than this many normal steps counts as a gap.</summary>
    private const double GapFactor = 5;

    public readonly record struct Result(double SampleRate, int GapCount, double GapSeconds);

    /// <param name="time">Seconds, always increasing, at least two values.</param>
    public static Result Measure(double[] time)
    {
        var steps = new double[time.Length - 1];
        for (int i = 0; i < steps.Length; i++)
            steps[i] = time[i + 1] - time[i];

        // The median (the middle value) is not disturbed by a few long gaps.
        double[] sorted = (double[])steps.Clone();
        Array.Sort(sorted);
        double median = sorted[sorted.Length / 2];

        // Times are rounded to whole microseconds, so one step alone is not exact.
        // The average of all normal steps is.
        double normalSum = 0;
        int normalCount = 0;
        int gapCount = 0;
        double gapSeconds = 0;
        foreach (double step in steps)
        {
            if (step > median * GapFactor)
            {
                gapCount++;
                gapSeconds += step - median;
            }
            else if (step > median * 0.5 && step < median * 1.5)
            {
                normalSum += step;
                normalCount++;
            }
        }

        return new Result(normalCount / normalSum, gapCount, gapSeconds);
    }

    /// <summary>Index of the last sample at or before the given time (0 if the time is before the start).</summary>
    public static int IndexAt(double[] time, double seconds)
    {
        int index = Array.BinarySearch(time, seconds);
        if (index < 0)
            index = ~index - 1;
        return Math.Clamp(index, 0, time.Length - 1);
    }
}
