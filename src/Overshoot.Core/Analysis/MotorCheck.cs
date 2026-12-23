using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>What the log says about one motor.</summary>
/// <param name="Vibration">Typical shaking of the quad in time with this motor, deg/s. Null without motor speeds or if no moment allowed a clear answer.</param>
/// <param name="Output">Average power in percent during calm flight, or null.</param>
/// <param name="Speed">Average turns per second, or null.</param>
/// <param name="Stalls">Moments when the motor almost stopped although it got much power, in seconds since the start.</param>
public sealed record MotorState(int Number, double? Vibration, double? Output, double? Speed, IReadOnlyList<double> Stalls);

/// <summary>Differences between motor pairs in percent of power, during calm flight. Positive: the back, the right, or motors 1 and 4 work harder.</summary>
public sealed record MotorBalance(double Back, double Right, double Diagonal);

/// <param name="VibrationWindows">How many moments were used for the vibration.</param>
/// <param name="ByThrottle">Vibration of each motor [motor, throttle step of 10 %]. NaN = no data.</param>
public sealed record MotorReport(IReadOnlyList<MotorState> Motors, MotorBalance? Balance, int VibrationWindows, double[,] ByThrottle)
{
    /// <summary>One motor shakes this many times more than the others.</summary>
    public const double SuspiciousFactor = 2;

    /// <summary>Below this many deg/s a vibration does not matter.</summary>
    public const double SmallestVibration = 1;

    public const double UnevenBalance = 5;

    /// <summary>The motor that shakes clearly more than all others: number, its vibration, typical vibration of the others. Null if there is none.</summary>
    public (int Number, double Vibration, double Others)? Suspect
    {
        get
        {
            MotorState[] known = [.. Motors.Where(motor => motor.Vibration is not null).OrderByDescending(motor => motor.Vibration)];
            if (known.Length < 4 || VibrationWindows < MotorCheck.FewestWindows)
                return null;
            double top = known[0].Vibration!.Value, second = known[1].Vibration!.Value, others = known.Skip(1).Average(motor => motor.Vibration!.Value);
            return top > SmallestVibration && top > SuspiciousFactor * others && top > 1.5 * second ? (known[0].Number, top, others) : null;
        }
    }
}

/// <summary>
/// Finds the motor or propeller that shakes the quad.
/// <para>
/// A damaged propeller shakes exactly once per turn. The log knows how fast each motor turns, so for every short moment we can ask:
/// how much of the gyro movement happens in time with motor 1, 2, 3 and 4? All four answers are calculated together (least squares), otherwise
/// a motor would get the blame for its neighbour. Moments in which two motors turn almost equally fast cannot be separated and are skipped.
/// </para>
/// </summary>
public static class MotorCheck
{
    public const int FewestWindows = 12;

    private const double WindowSeconds = 0.25;
    private const int Unknowns = 10; // sine and cosine for four motors, plus average and slope

    /// <returns>Null if the log has no motor values.</returns>
    public static MotorReport? Calculate(FlightLog log, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        float[]?[] outputs = [.. Enumerable.Range(0, 4).Select(i => log.Get(FlightFields.Motor(i)))];
        float[]?[] speeds = [.. Enumerable.Range(0, 4).Select(i => Signals.MotorHz(log, i))];
        // Motors 5 to 8 would need other names for the positions, and their vibration would be blamed on the first four.
        if (outputs.Any(output => output is null) || log.Get(FlightFields.Motor(4)) is not null)
            return null;

        (int first, int last) = Signals.Indexes(log, range);
        double[] limits = log.Settings.GetNumbers("motorOutput");
        bool hasLimits = limits.Length == 2 && limits[1] > limits[0];
        double Percent(int motor, int i) => (outputs[motor]![i] - limits[0]) / (limits[1] - limits[0]) * 100;

        double?[] power = new double?[4];
        if (hasLimits)
            power = CalmPower(log, first, last, Percent);
        MotorBalance? balance = power.All(value => value is not null)
            ? new((power[0]!.Value + power[2]!.Value - power[1]!.Value - power[3]!.Value) / 2,
                (power[0]!.Value + power[1]!.Value - power[2]!.Value - power[3]!.Value) / 2,
                (power[0]!.Value + power[3]!.Value - power[1]!.Value - power[2]!.Value) / 2)
            : null;

        var byThrottle = new double[4, 10];
        for (int motor = 0; motor < 4; motor++)
        {
            for (int step = 0; step < 10; step++)
                byThrottle[motor, step] = double.NaN;
        }
        double?[] vibration = new double?[4];
        int windows = 0;
        bool hasSpeeds = speeds.All(speed => speed is not null);
        if (hasSpeeds)
            windows = FindVibration(log, first, last, [.. speeds.Select(speed => speed!)], vibration, byThrottle, cancel);

        MotorState[] motors = [.. Enumerable.Range(0, 4).Select(motor => new MotorState(motor + 1, vibration[motor], power[motor],
            speeds[motor] is { } speed ? Average(speed, first, last) : null,
            hasSpeeds && hasLimits ? FindStalls(log, first, last, i => Percent(motor, i), speeds!, motor) : []))];
        return new MotorReport(motors, balance, windows, byThrottle);
    }

    private static double? Average(float[] values, int first, int last)
    {
        double sum = 0;
        int count = 0;
        for (int i = first; i <= last; i++)
        {
            if (float.IsFinite(values[i]))
            {
                sum += values[i];
                count++;
            }
        }
        return count > 0 ? sum / count : null;
    }

    /// <summary>The power each motor needs when the sticks are quiet and the quad flies.</summary>
    private static double?[] CalmPower(FlightLog log, int first, int last, Func<int, int, double> percent)
    {
        const double largestTurn = 40, leastPower = 8, leastSeconds = 2;
        float[]?[] turns = [.. Enum.GetValues<Axis>().Select(axis => log.Get(FlightFields.Setpoint(axis)) ?? log.Get(FlightFields.Gyro(axis)))];
        double[] sums = new double[4];
        int count = 0;
        for (int i = first; i <= last; i++)
        {
            if (turns.Any(turn => turn is not null && !(Math.Abs(turn[i]) < largestTurn)))
                continue;
            double[] values = [percent(0, i), percent(1, i), percent(2, i), percent(3, i)];
            double average = values.Average();
            if (!(average > leastPower) || values.Max() > 98)
                continue;
            for (int motor = 0; motor < 4; motor++)
                sums[motor] += values[motor];
            count++;
        }
        return count < leastSeconds * log.SampleRate ? new double?[4] : [.. sums.Select(sum => (double?)(sum / count))];
    }

    private static int FindVibration(FlightLog log, int first, int last, float[][] speeds, double?[] result, double[,] byThrottle, CancellationToken cancel)
    {
        float[]?[] gyros = [FlightFields.GyroUnfilteredValues(log, Axis.Roll) ?? log.Get(FlightFields.Gyro(Axis.Roll)), FlightFields.GyroUnfilteredValues(log, Axis.Pitch) ?? log.Get(FlightFields.Gyro(Axis.Pitch))];
        if (gyros.Any(gyro => gyro is null))
            return 0;
        float[]? throttle = FlightFields.ThrottlePercent(log);
        int length = (int)(WindowSeconds * log.SampleRate);
        if (length < 4 * Unknowns)
            return 0;
        // The phase of each motor: its speed added up over time.
        double dt = 1 / log.SampleRate;
        List<double>[] found = [[], [], [], []];
        var steps = new Dictionary<(int Motor, int Step), List<double>>();
        var shapes = new double[length * Unknowns];
        for (int start = first; start + length <= last + 1; start += length)
        {
            cancel.ThrowIfCancellationRequested();
            if (log.Time[start + length - 1] - log.Time[start] > WindowSeconds * 1.05)
                continue;
            double[] average = [.. speeds.Select(speed => Average(speed, start, start + length - 1) ?? 0)];
            // Two motors must differ by at least one turn within the window, and slow motors do not carry the quad.
            bool isClear = average.Min() > 40;
            for (int a = 0; a < 4; a++)
            {
                for (int b = a + 1; b < 4; b++)
                    isClear &= Math.Abs(average[a] - average[b]) > 1.2 / WindowSeconds;
            }
            if (!isClear)
                continue;

            for (int motor = 0; motor < 4; motor++)
            {
                double phase = 0;
                for (int i = 0; i < length; i++)
                {
                    phase += 2 * Math.PI * speeds[motor][start + i] * dt;
                    shapes[i * Unknowns + 2 * motor] = Math.Sin(phase);
                    shapes[i * Unknowns + 2 * motor + 1] = Math.Cos(phase);
                }
            }
            for (int i = 0; i < length; i++)
            {
                shapes[i * Unknowns + 8] = 1;
                shapes[i * Unknowns + 9] = (double)i / length - 0.5;
            }
            double[]? roll = Solve(shapes, gyros[0]!, start, length), pitch = Solve(shapes, gyros[1]!, start, length);
            if (roll is null || pitch is null)
                continue;
            int step = throttle is null ? -1 : Math.Clamp((int)((Average(throttle, start, start + length - 1) ?? 0) / 10), 0, 9);
            for (int motor = 0; motor < 4; motor++)
            {
                double size = Math.Sqrt(roll[2 * motor] * roll[2 * motor] + roll[2 * motor + 1] * roll[2 * motor + 1]
                    + pitch[2 * motor] * pitch[2 * motor] + pitch[2 * motor + 1] * pitch[2 * motor + 1]);
                found[motor].Add(size);
                if (step >= 0)
                {
                    if (!steps.TryGetValue((motor, step), out List<double>? list))
                        steps[(motor, step)] = list = [];
                    list.Add(size);
                }
            }
        }
        if (found[0].Count == 0)
            return 0;
        // The middle value: a single bad moment does not decide.
        static double Middle(List<double> values) => values.Order().ElementAt(values.Count / 2);
        for (int motor = 0; motor < 4; motor++)
            result[motor] = Middle(found[motor]);
        foreach (((int motor, int step), List<double> values) in steps)
        {
            if (values.Count >= 3)
                byThrottle[motor, step] = Middle(values);
        }
        return found[0].Count;
    }

    /// <summary>Which mix of the shapes comes closest to the gyro? Solves the ten equations with Gauss elimination.</summary>
    private static double[]? Solve(double[] shapes, float[] gyro, int start, int length)
    {
        var m = new double[Unknowns, Unknowns + 1];
        for (int i = 0; i < length; i++)
        {
            double value = gyro[start + i];
            if (!double.IsFinite(value))
                return null;
            for (int row = 0; row < Unknowns; row++)
            {
                double factor = shapes[i * Unknowns + row];
                for (int column = row; column < Unknowns; column++)
                    m[row, column] += factor * shapes[i * Unknowns + column];
                m[row, Unknowns] += factor * value;
            }
        }
        for (int row = 1; row < Unknowns; row++)
        {
            for (int column = 0; column < row; column++)
                m[row, column] = m[column, row];
        }
        for (int step = 0; step < Unknowns; step++)
        {
            int best = step;
            for (int row = step + 1; row < Unknowns; row++)
                best = Math.Abs(m[row, step]) > Math.Abs(m[best, step]) ? row : best;
            // Almost zero means that two motors cannot be told apart in this window.
            if (Math.Abs(m[best, step]) < length * 0.005)
                return null;
            for (int column = 0; column <= Unknowns; column++)
                (m[step, column], m[best, column]) = (m[best, column], m[step, column]);
            for (int row = 0; row < Unknowns; row++)
            {
                double factor = row == step ? 0 : m[row, step] / m[step, step];
                for (int column = step; factor != 0 && column <= Unknowns; column++)
                    m[row, column] -= factor * m[step, column];
            }
        }
        return [.. Enumerable.Range(0, Unknowns).Select(row => m[row, Unknowns] / m[row, row])];
    }

    /// <summary>A motor that gets a lot of power but turns much slower than the others has lost its rhythm (desync) or is blocked.</summary>
    private static double[] FindStalls(FlightLog log, int first, int last, Func<int, double> percent, float[]?[] speeds, int motor)
    {
        const double muchPower = 40, slow = 0.35, shortestSeconds = 0.02;
        var found = new List<double>();
        double since = -1;
        for (int i = first; i <= last; i++)
        {
            double others = Enumerable.Range(0, 4).Where(other => other != motor).Average(other => speeds[other]![i]);
            if (percent(i) > muchPower && others > 60 && speeds[motor]![i] < slow * others)
            {
                since = since < 0 ? log.Time[i] : since;
                if (log.Time[i] - since >= shortestSeconds && (found.Count == 0 || since - found[^1] > 0.5))
                    found.Add(since);
            }
            else
            {
                since = -1;
            }
        }
        return [.. found];
    }
}
