using System.Globalization;
using System.Numerics;
using System.Text;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Core.Demo;

/// <summary>
/// Makes a demo log by calculation. IT IS NOT A REAL FLIGHT and is marked as synthetic.
/// <para>
/// A simulated quad is flown by a simulated PID controller, 4000 times per second. We choose its strength, its motor delay
/// and which propeller is damaged. So we know the right answers and can check whether the analysis finds them.
/// </para>
/// The result is CSV text, so the demo goes through exactly the same reader as a real file.
/// </summary>
public static class SyntheticLog
{
    public const string FileName = "synthetic-demo.csv";

    /// <summary>What we choose for one synthetic flight.</summary>
    /// <param name="Vibration">Strength of the vibration of each motor in degrees per second. A damaged propeller vibrates more.</param>
    /// <param name="Propwash">Strength of the shaking after the throttle was closed.</param>
    public sealed record Flight(string Name, int Seed)
    {
        public double P { get; init; } = 45;
        public double I { get; init; } = 80;
        public double D { get; init; } = 40;
        public double F { get; init; } = 60;
        public double[] Vibration { get; init; } = [1.2, 1.0, 1.3, 1.1];
        public double Propwash { get; init; } = 900;
    }

    public static readonly Flight WellTuned = new("SYNTHETIC well damped", 1);
    public static readonly Flight Bouncy = new("SYNTHETIC too much overshoot", 2) { P = 60, D = 10, Propwash = 1500 };
    public static readonly Flight BadPropeller = new("SYNTHETIC damaged propeller on motor 3", 3) { Vibration = [1.2, 1.0, 5, 1.1] };

    public const int SampleRate = 1000;
    public const double DurationSeconds = 30;

    /// <summary>The simulated quad: strength, seconds until the motors react, pure delay in seconds and air brake.</summary>
    public const double Strength = 70, MotorTime = 0.02, PureDelay = 0.002, AirBrake = 2;

    public const double GyroFilterHz = 250, DFilter1Hz = 100, DFilter2Hz = 150;

    /// <summary>The battery sits a little too far back, so the motors do not work equally hard. In motor steps (0 to 1999).</summary>
    private static readonly double[] Trim = [60, -20, 110, -70];

    private const int OneG = 2048, MotorPoles = 14, LoopsPerSample = 4;

    /// <summary>When the throttle is closed for a moment. The quad then falls into its own turbulent air.</summary>
    private static readonly double[] ThrottleCuts = [4.5, 9.2, 14.1, 18.8, 23.6];

    /// <summary>Writes all demo flights into one CSV text, one after the other.</summary>
    public static string CreateCsv()
    {
        var text = new StringBuilder(24_000_000);
        AppendFlight(text, WellTuned);
        AppendFlight(text, Bouncy);
        AppendFlight(text, BadPropeller);
        return text.ToString();
    }

    public static void AppendFlight(StringBuilder text, Flight flight, double durationSeconds = DurationSeconds)
    {
        AppendSettings(text, flight);
        text.Append("\"loopIteration\",\"time\"");
        foreach (string name in (string[])["axisP", "axisI", "axisD", "axisF", "setpoint", "gyroADC", "gyroUnfilt", "motor", "accSmooth", "eRPM"])
        {
            int count = name is "setpoint" or "motor" or "eRPM" ? 4 : 3;
            for (int number = 0; number < count; number++)
                text.Append(CultureInfo.InvariantCulture, $",\"{name}[{number}]\"");
        }
        text.Append(",\"vbatLatest\"\n");

        var random = new Random(flight.Seed);
        double[][] sticks = [.. Enumerable.Range(0, 3).Select(axis => CreateStickMoves(random, axis, durationSeconds))];

        const double dt = 1.0 / SampleRate / LoopsPerSample;
        static double Share(double hz) => 1 - Math.Exp(-2 * Math.PI * hz * dt);
        double gyroShare = Share(GyroFilterHz), d1Share = Share(DFilter1Hz), d2Share = Share(DFilter2Hz), washShare = Share(35), washLow = Share(12), relaxShare = Share(15);
        double motorShare = 1 - Math.Exp(-dt / MotorTime);

        var quad = new AxisState[3];
        for (int axis = 0; axis < 3; axis++)
            quad[axis] = new AxisState((int)(PureDelay / dt));
        double[] p = new double[3], i = new double[3], d = new double[3], f = new double[3], unfiltered = new double[3], filtered = new double[3], rates = new double[3];
        double[] motorPhase = [0, 1, 2, 3], motorHz = new double[4], outputs = new double[4];
        double volts = 16.8;
        Quaternion attitude = Quaternion.Identity;

        int samples = (int)(durationSeconds * SampleRate);
        for (int n = 0; n < samples; n++)
        {
            double t = (double)n / SampleRate;
            double throttle = Throttle(t, durationSeconds);
            double wash = flight.Propwash * PropwashStrength(t);
            for (int loop = 0; loop < LoopsPerSample; loop++)
            {
                for (int motor = 0; motor < 4; motor++)
                {
                    // Motors spin faster with more power, so the vibration gets higher too.
                    motorHz[motor] = 110 + 260 * Math.Clamp((outputs[motor] - 48) / 1999, 0, 1);
                    motorPhase[motor] += 2 * Math.PI * motorHz[motor] * dt;
                }
                for (int axis = 0; axis < 3; axis++)
                {
                    AxisState q = quad[axis];
                    double next = n + 1 < samples ? sticks[axis][n + 1] : sticks[axis][n];
                    double stick = sticks[axis][n] + (next - sticks[axis][n]) * loop / LoopsPerSample;

                    double vibration = 0;
                    for (int motor = 0; motor < 4; motor++)
                        vibration += flight.Vibration[motor] * (0.5 + throttle) * Math.Sin(motorPhase[motor] + axis);
                    double raw = q.Rate + vibration + (random.NextDouble() - 0.5) * 2;
                    double before = q.Filtered;
                    q.Filtered += gyroShare * (raw - q.Filtered);

                    double error = stick - q.Filtered;
                    q.D1 += d1Share * (-(q.Filtered - before) / dt * (axis == 2 ? 0 : flight.D) * PidSimulator.ScaleD - q.D1);
                    q.D2 += d2Share * (q.D1 - q.D2);
                    // During fast stick moves the I-term pauses, like Betaflight's "iterm relax".
                    q.SlowStick += relaxShare * (stick - q.SlowStick);
                    double relax = Math.Max(0, 1 - Math.Abs(stick - q.SlowStick) / 40);
                    q.Integral = Math.Clamp(q.Integral + relax * error * dt * flight.I * PidSimulator.ScaleI, -400, 400);
                    p[axis] = error * flight.P * PidSimulator.ScaleP;
                    i[axis] = q.Integral;
                    d[axis] = q.D2;
                    f[axis] = (stick - q.PreviousStick) / dt * flight.F * PidSimulator.ScaleF;
                    q.PreviousStick = stick;

                    // Random pushes, limited to the slow shaking that turbulent air causes.
                    q.Wash1 += washShare * ((random.NextDouble() - 0.5) * wash * 60 - q.Wash1);
                    q.Wash2 += washLow * (q.Wash1 - q.Wash2);
                    double sum = p[axis] + i[axis] + d[axis] + f[axis];
                    // Yaw is different: the motors turn the quad directly by their torque, which is quick but weak.
                    q.Motor += (axis == 2 ? 4 * motorShare : motorShare) * (q.Delayed(sum) - q.Motor);
                    q.Rate += dt * (q.Motor * (axis == 2 ? Strength / 4 : Strength) + (q.Wash1 - q.Wash2) - q.Rate * (axis == 2 ? 5 * AirBrake : AirBrake));
                    (unfiltered[axis], filtered[axis], rates[axis]) = (raw, q.Filtered, q.Rate);
                }
                double roll = p[0] + i[0] + d[0] + f[0], pitch = p[1] + i[1] + d[1] + f[1], yaw = p[2] + i[2] + d[2] + f[2];
                outputs = [Output(0, -roll + pitch - yaw), Output(1, -roll - pitch + yaw), Output(2, roll + pitch + yaw), Output(3, roll - pitch - yaw)];
                double Output(int motor, double correction) => Math.Clamp(48 + throttle * 1999 + Math.Min(1, throttle * 4) * Trim[motor] + correction, 48, 2047);
            }

            text.Append(CultureInfo.InvariantCulture, $"{n},{(long)n * 1_000_000 / SampleRate}");
            AppendRounded(text, p);
            AppendRounded(text, i);
            AppendRounded(text, d);
            AppendRounded(text, f);
            for (int axis = 0; axis < 3; axis++)
                text.Append(CultureInfo.InvariantCulture, $",{Math.Round(sticks[axis][n])}");
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round(throttle * 1000)}");
            AppendRounded(text, filtered);
            AppendRounded(text, unfiltered);
            AppendRounded(text, outputs);

            // The accelerometer of this simple quad only feels gravity, so it always shows where "up" is.
            var turn = new Vector3((float)rates[0], (float)rates[1], (float)rates[2]) * (float)(Math.PI / 180 / SampleRate);
            if (turn.Length() > 0)
                attitude = Quaternion.Normalize(attitude * Quaternion.CreateFromAxisAngle(Vector3.Normalize(turn), turn.Length()));
            Vector3 up = Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(attitude)) * OneG;
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round(up.X)},{Math.Round(up.Y)},{Math.Round(up.Z)}");

            // Electrical turns per minute, divided by 100, like Betaflight stores it.
            for (int motor = 0; motor < 4; motor++)
                text.Append(CultureInfo.InvariantCulture, $",{Math.Round(motorHz[motor] * 60 / 100 * (MotorPoles / 2))}");
            // More throttle drains the battery faster.
            volts -= throttle * 0.08 / SampleRate;
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round((volts - throttle * 0.8) * 100)}\n");
        }
    }

    /// <summary>Everything one axis of the simulated quad has to remember until the next step.</summary>
    private sealed class AxisState(int delay)
    {
        private readonly double[] _waiting = new double[Math.Max(1, delay)];
        private int _next;

        public double Rate, Motor, Filtered, D1, D2, Integral, PreviousStick, SlowStick, Wash1, Wash2;

        /// <summary>Gives back the value from a few steps ago.</summary>
        public double Delayed(double value)
        {
            double old = _waiting[_next];
            _waiting[_next] = value;
            _next = (_next + 1) % _waiting.Length;
            return old;
        }
    }

    private static void AppendSettings(StringBuilder text, Flight flight)
    {
        (string Key, string Value)[] settings =
        [
            (LogSettings.SyntheticKey, "1"),
            ("Product", "SYNTHETIC DEMO DATA made by Overshoot - not a real flight"),
            ("Craft name", flight.Name),
            ("looptime", "125"),
            ("pid_process_denom", "2"),
            ("P interval", "4"),
            ("gyro_scale", "0x3f800000"),
            ("rollPID", $"{flight.P},{flight.I},{flight.D}"),
            ("pitchPID", $"{flight.P},{flight.I},{flight.D}"),
            ("yawPID", $"{flight.P},{flight.I},0"),
            ("feedforward_weight", $"{flight.F},{flight.F},{flight.F}"),
            ("gyro_lpf1_static_hz", $"{GyroFilterHz}"),
            ("dterm_lpf1_static_hz", $"{DFilter1Hz}"),
            ("dterm_lpf2_static_hz", $"{DFilter2Hz}"),
            ("motorOutput", "48,2047"),
            ("motor_poles", $"{MotorPoles}"),
            ("acc_1G", $"{OneG}"),
            ("vbatcellvoltage", "330,350,430"),
            ("vbatref", "1680"),
        ];
        foreach ((string key, string value) in settings)
            text.Append(CultureInfo.InvariantCulture, $"\"{key}\",\"{value}\"\n");
    }

    /// <summary>Stick moves: quick flicks and holds with pauses between them. Yaw moves less.</summary>
    private static double[] CreateStickMoves(Random random, int axis, double durationSeconds)
    {
        var target = new double[(int)(durationSeconds * SampleRate)];
        double largest = axis == 2 ? 200 : 500;
        int n = SampleRate; // one quiet second at the start
        while (n < target.Length - SampleRate)
        {
            double size = (0.2 + 0.8 * random.NextDouble()) * largest * (random.Next(2) == 0 ? -1 : 1);
            int hold = random.Next(150, 500);
            for (int k = 0; k < hold && n < target.Length; k++, n++)
                target[n] = IsQuietTime(n) ? 0 : size;
            n += random.Next(200, 900);
        }

        // A thumb cannot jump, so every flick is smoothed a little.
        double first = 0, second = 0;
        for (int k = 0; k < target.Length; k++)
        {
            first += 0.15 * (target[k] - first);
            second += 0.15 * (first - second);
            target[k] = second;
        }
        return target;
    }

    /// <summary>During propwash the pilot holds the sticks still.</summary>
    private static bool IsQuietTime(int sample) => ThrottleCuts.Any(cut => sample > (cut - 0.3) * SampleRate && sample < (cut + 1.5) * SampleRate);

    /// <summary>Throttle from 0 to 1: take-off, slow waves with a few punches and quick cuts, landing.</summary>
    private static double Throttle(double t, double duration)
    {
        double wave = 0.38 + 0.12 * Math.Sin(t * 0.9) + 0.35 * Math.Pow(Math.Max(0, Math.Sin(t * 0.55)), 8);
        double ramp = Math.Clamp(Math.Min(t, duration - t) / 0.8, 0, 1);
        foreach (double cut in ThrottleCuts)
        {
            // Up for 0.4 s, almost closed for 0.35 s, then back.
            double since = t - cut;
            if (since is >= 0 and < 0.4)
                wave = 0.7;
            else if (since is >= 0.4 and < 0.75)
                wave = 0.12;
        }
        return wave * ramp;
    }

    /// <summary>1 right after the throttle was closed and opened again, then it fades away.</summary>
    private static double PropwashStrength(double t)
    {
        foreach (double cut in ThrottleCuts)
        {
            double since = t - cut - 0.5;
            if (since is >= 0 and < 0.8)
                return 1 - since / 0.8;
        }
        return 0;
    }

    private static void AppendRounded(StringBuilder text, double[] values)
    {
        foreach (double value in values)
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round(value)}");
    }
}
