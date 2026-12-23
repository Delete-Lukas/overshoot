using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <param name="Time">When the throttle was closed, seconds since the start.</param>
/// <param name="Shaking">Typical distance from the setpoint between 8 and 60 Hz during the 0.8 s after it, deg/s. The worse one of roll and pitch.</param>
public sealed record PropwashEvent(double Time, Axis Axis, double Shaking);

/// <param name="Typical">Middle value of all events, deg/s, or null without events.</param>
/// <param name="Calm">The same measurement while nothing special happens, or null.</param>
/// <param name="Skipped">Events that were not counted, because the sticks moved too much at the same time.</param>
public sealed record PropwashReport(IReadOnlyList<PropwashEvent> Events, double? Typical, double? Calm, int Skipped, string Missing)
{
    /// <summary>Rules of thumb: below the first value it is hardly visible in a video, above the second one clearly.</summary>
    public const double Little = 8, Much = 20;

    public const int FewestEvents = 3;
}

/// <summary>
/// Measures how much the quad shakes when it falls into its own turbulent air. That happens after the throttle is closed for a moment.
/// </summary>
public static class Propwash
{
    private const double Window = 0.8, SmallestDrop = 20, DropSeconds = 0.35, LargestStickChange = 120;

    public static PropwashReport Calculate(FlightLog log, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        Axis[] axes = [Axis.Roll, Axis.Pitch];
        float[]? throttle = FlightFields.ThrottlePercent(log);
        SignalData[] errors = [.. axes.Select(axis => Signals.Read(log, Signal.PidError, axis))];
        if (throttle is null || errors.Any(error => error.Values is null))
            return new PropwashReport([], null, null, 0, string.Join(", ", (string[])[.. throttle is null ? ["setpoint[3]"] : Array.Empty<string>(), .. errors.Where(e => e.Values is null).Select(e => e.Missing)]));

        // Only the shaking is interesting: slower movements come from the sticks, faster ones from the motors.
        float[][] shaking = [.. errors.Select(error => BandPass(error.Values!, log.SampleRate, 8, 60))];
        float[][] sticks = [.. axes.Select(axis => log.Get(FlightFields.Setpoint(axis))!)];
        (int first, int last) = Signals.Indexes(log, range);
        int window = (int)(Window * log.SampleRate), drop = (int)(DropSeconds * log.SampleRate);
        var events = new List<PropwashEvent>();
        var calm = new List<double>();
        int skipped = 0;
        int i = first + drop, calmStart = first;
        for (; i + window <= last; i++)
        {
            if (i % 65536 == 0)
                cancel.ThrowIfCancellationRequested();
            if (throttle[i - drop] - throttle[i] < SmallestDrop)
            {
                // No throttle change and quiet sticks for a whole window: that is what normal looks like.
                if (i - calmStart >= window)
                {
                    if (IsQuiet(sticks, calmStart, window) && throttle[i] > 10)
                        calm.Add(axes.Max(axis => Rms(shaking[(int)axis], calmStart, window)));
                    calmStart = i;
                }
                continue;
            }

            // The lowest throttle is the moment when the quad falls.
            int lowest = i;
            for (int k = i; k < Math.Min(i + drop, last - window); k++)
                lowest = throttle[k] < throttle[lowest] ? k : lowest;
            // Landing is not propwash: the motors must carry the quad again afterwards.
            bool goesOn = lowest + window <= last && Largest(throttle, lowest, window) > throttle[lowest] + 5 && Largest(throttle, lowest, window) > 15;
            if (goesOn && IsQuiet(sticks, lowest, window))
            {
                double[] sizes = [.. axes.Select(axis => Rms(shaking[(int)axis], lowest, window))];
                int worst = sizes[1] > sizes[0] ? 1 : 0;
                events.Add(new PropwashEvent(log.Time[lowest], axes[worst], sizes[worst]));
            }
            else if (goesOn)
            {
                skipped++;
            }
            i = lowest + window;
            calmStart = i;
        }
        return new PropwashReport(events, Middle([.. events.Select(e => e.Shaking)]), Middle(calm), skipped, "");
    }

    private static double? Middle(List<double> values) => values.Count == 0 ? null : values.Order().ElementAt(values.Count / 2);

    private static float Largest(float[] values, int start, int length)
    {
        float largest = float.NegativeInfinity;
        for (int i = start; i < start + length; i++)
            largest = Math.Max(largest, values[i]);
        return largest;
    }

    /// <summary>During a flick, the distance from the setpoint says nothing about turbulent air.</summary>
    private static bool IsQuiet(float[][] sticks, int start, int length) => sticks.All(stick =>
    {
        float low = float.PositiveInfinity, high = float.NegativeInfinity;
        for (int i = start; i < start + length; i++)
            (low, high) = (Math.Min(low, stick[i]), Math.Max(high, stick[i]));
        return high - low < LargestStickChange;
    });

    private static double Rms(float[] values, int start, int length)
    {
        double sum = 0;
        for (int i = start; i < start + length; i++)
            sum += values[i] * values[i];
        return Math.Sqrt(sum / length);
    }

    /// <summary>Keeps only a range of frequencies. Runs forwards and backwards, so nothing is shifted in time.</summary>
    private static float[] BandPass(float[] values, double rate, double lowHz, double highHz)
    {
        double low = 1 - Math.Exp(-2 * Math.PI * lowHz / rate), high = 1 - Math.Exp(-2 * Math.PI * highHz / rate);
        var result = Array.ConvertAll(values, value => float.IsFinite(value) ? value : 0);
        for (int direction = 0; direction < 2; direction++)
        {
            double slow = result[0], fast = result[0];
            for (int i = 0; i < result.Length; i++)
            {
                fast += high * (result[i] - fast);
                slow += low * (fast - slow);
                result[i] = (float)(fast - slow);
            }
            Array.Reverse(result);
        }
        return result;
    }
}
