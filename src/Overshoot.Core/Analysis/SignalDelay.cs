using System.Numerics;
using MathNet.Numerics.IntegralTransforms;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>
/// Measures how much later one signal is than another, for example the filtered gyro after the unfiltered one.
/// The second signal is shifted until both fit best (called cross-correlation). Only slow movements up
/// to 80 Hz are compared: that is what the quad has to react to, and vibrations would hide the delay.
/// </summary>
public static class SignalDelay
{
    /// <summary>If the signals are less similar than this (1 = identical shape), no delay is reported.</summary>
    public const double SmallestSimilarity = 0.6;

    private const double WindowSeconds = 2;
    private const double LargestDelay = 0.1;
    private const double LargestLead = 0.02;
    private const double HighestHz = 80;

    /// <returns>Seconds (negative if the second signal comes first), or null if there is no clear answer.</returns>
    public static double? Measure(
        FlightLog log, float[]? first, float[]? second, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        if (first is null || second is null)
            return null;

        int length = (int)(WindowSeconds * log.SampleRate);
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)length * 2);
        int most = (int)(LargestDelay * log.SampleRate);
        var total = new Complex[size];
        double firstPower = 0, secondPower = 0;
        (int start, int last) = Signals.Indexes(log, range);
        for (; start + length <= last + 1; start += length)
        {
            cancel.ThrowIfCancellationRequested();
            if (log.Time[start + length - 1] - log.Time[start] > WindowSeconds * 1.02)
                continue;
            Complex[] a = Prepare(first.AsSpan(start, length), size), b = Prepare(second.AsSpan(start, length), size);
            Fourier.Forward(a, FourierOptions.Matlab);
            Fourier.Forward(b, FourierOptions.Matlab);
            for (int i = 0; i < size; i++)
            {
                double hz = Math.Min(i, size - i) * log.SampleRate / size;
                if (hz > HighestHz)
                    continue;
                total[i] += b[i] * Complex.Conjugate(a[i]);
                firstPower += a[i].Real * a[i].Real + a[i].Imaginary * a[i].Imaginary;
                secondPower += b[i].Real * b[i].Real + b[i].Imaginary * b[i].Imaginary;
            }
        }
        if (!(firstPower > 0 && secondPower > 0))
            return null;
        Fourier.Inverse(total, FourierOptions.Matlab);

        // The transform treats time as a loop, so negative delays are at the end.
        double At(int delay) => total[(delay + size) % size].Real * size;
        int least = -(int)(LargestLead * log.SampleRate);
        int best = Enumerable.Range(least, most - least).MaxBy(At);
        double top = At(best);
        if (top / Math.Sqrt(firstPower * secondPower) < SmallestSimilarity || best == most - 1 || best == least)
            return null;

        // A curve through the best value and its neighbours finds the maximum between two samples.
        double before = At(best - 1), after = At(best + 1);
        double curve = before - 2 * top + after;
        double fraction = curve < 0 ? (before - after) / 2 / curve : 0;
        return (best + fraction) / log.SampleRate;
    }

    private static Complex[] Prepare(ReadOnlySpan<float> values, int size)
    {
        double average = 0;
        foreach (float value in values)
            average += float.IsNaN(value) ? 0 : value;
        average /= values.Length;
        double[] fade = MathNet.Numerics.Window.HannPeriodic(values.Length);
        var result = new Complex[size];
        for (int i = 0; i < values.Length; i++)
            result[i] = float.IsNaN(values[i]) ? 0 : (values[i] - average) * fade[i];
        return result;
    }
}
