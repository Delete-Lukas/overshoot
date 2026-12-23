using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>
/// Takes the quickest stick move of a flight and calculates how the quad would have followed it with other PIDs.
/// Every small change of the setpoint starts its own step response, and the sum of them is the predicted gyro.
/// </summary>
public sealed record FlickReplay(double Start, double[] Time, double[] Setpoint, double[] Gyro)
{
    private const double Rate = 1000, SecondsBefore = 0.1, SecondsAfter = 0.4;

    /// <summary>A stick move takes about this long.</summary>
    private const double MoveSeconds = 0.05;

    /// <summary>Slower moves than this say nothing, in degrees per second.</summary>
    private const double SmallestMove = 60;

    /// <summary>Setpoint before the shown part. It still influences the quad.</summary>
    private double[] History { get; init; } = [];

    /// <returns>Null if the values are missing or the sticks never moved quickly.</returns>
    public static FlickReplay? Find(FlightLog log, Axis axis, (double Start, double End)? range = null)
    {
        if (log.Get(FlightFields.Setpoint(axis)) is not { } setpoint || log.Get(FlightFields.Gyro(axis)) is not { } gyro)
            return null;
        double history = StepResponse.ResponseSeconds + SecondsBefore;
        (int first, int last) = Signals.Indexes(log, range);
        int move = Math.Max(1, (int)(MoveSeconds * log.SampleRate));
        double largest = SmallestMove;
        int best = -1;
        for (int i = first; i + move <= last; i++)
        {
            double change = Math.Abs(setpoint[i + move] - setpoint[i]);
            if (change <= largest || log.Time[i] - log.Time[first] < history || log.Time[last] - log.Time[i] < SecondsAfter)
                continue;
            // Lost data around the move would look like a jump.
            int from = SampleTiming.IndexAt(log.Time, log.Time[i] - history), to = SampleTiming.IndexAt(log.Time, log.Time[i] + SecondsAfter);
            if (to - from < 0.98 * (history + SecondsAfter) * log.SampleRate)
                continue;
            (largest, best) = (change, i);
        }
        if (best < 0)
            return null;

        double start = log.Time[best];
        double[] Read(float[] values, double from, double to) =>
            [.. Enumerable.Range(0, (int)Math.Round((to - from) * Rate) + 1).Select(n => At(log.Time, values, start + from + n / Rate))];
        double[] time = [.. Enumerable.Range(0, (int)Math.Round((SecondsBefore + SecondsAfter) * Rate) + 1).Select(n => n / Rate - SecondsBefore)];
        return new FlickReplay(start, time, Read(setpoint, -SecondsBefore, SecondsAfter), Read(gyro, -SecondsBefore, SecondsAfter))
        {
            History = Read(setpoint, -history, SecondsAfter),
        };
    }

    public double[] Predict(LoopPrediction loop)
    {
        int zero = Array.FindIndex(loop.Time, t => t >= -1e-9), shown = History.Length - Time.Length;
        var result = new double[Time.Length];
        for (int n = 0; n < result.Length; n++)
        {
            int now = shown + n;
            // Older moves are finished, so only their final value counts.
            double sum = History[0] * loop.Step[^1];
            for (int k = 1; k < History.Length; k++)
            {
                int age = now - k + zero;
                if (age >= 0)
                    sum += (History[k] - History[k - 1]) * loop.Step[Math.Min(age, loop.Step.Length - 1)];
            }
            result[n] = sum;
        }
        return result;
    }

    private static double At(double[] time, float[] values, double seconds)
    {
        int i = SampleTiming.IndexAt(time, seconds);
        if (time[i] > seconds && i > 0)
            i--;
        if (i + 1 >= time.Length || time[i + 1] <= time[i])
            return values[i];
        double share = Math.Clamp((seconds - time[i]) / (time[i + 1] - time[i]), 0, 1);
        return values[i] + share * (values[i + 1] - values[i]);
    }
}
