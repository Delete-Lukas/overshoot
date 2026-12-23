using System.Globalization;
using System.Numerics;
using System.Text;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Demo;

/// <summary>
/// Makes a demo log by calculation. IT IS NOT A REAL FLIGHT and is marked as synthetic.
/// <para>
/// The quad is a textbook "second-order system": it follows the sticks like a weight on a spring
/// with a damper. We choose its speed and damping ourselves, so we know the right answer and can
/// later check whether our analysis finds it.
/// </para>
/// The result is CSV text, so the demo goes through exactly the same reader as a real file.
/// </summary>
public static class SyntheticLog
{
    public const string FileName = "synthetic-demo.csv";

    /// <summary>What we choose for one synthetic flight.</summary>
    /// <param name="NaturalFrequencyHz">How fast the quad reacts.</param>
    /// <param name="Damping">1 = no overshoot, lower = more overshoot.</param>
    /// <param name="NoiseLevel">Strength of the motor vibration in degrees per second.</param>
    public sealed record Flight(string Name, double NaturalFrequencyHz, double Damping, double NoiseLevel, int Seed);

    public static readonly Flight WellTuned = new("SYNTHETIC well damped", 14, 0.8, 3, 1);
    public static readonly Flight Bouncy = new("SYNTHETIC too much overshoot", 14, 0.3, 7, 2);

    public const int SampleRate = 1000;
    public const double DurationSeconds = 30;

    private const int OneG = 2048, MotorPoles = 14;
    private const double Pgain = 45, Igain = 80, Dgain = 35, Fgain = 100;

    /// <summary>Writes both demo flights into one CSV text, one after the other.</summary>
    public static string CreateCsv()
    {
        var text = new StringBuilder(16_000_000);
        AppendFlight(text, WellTuned);
        AppendFlight(text, Bouncy);
        return text.ToString();
    }

    public static void AppendFlight(StringBuilder text, Flight flight, double durationSeconds = DurationSeconds)
    {
        AppendSettings(text, flight);
        text.Append("\"loopIteration\",\"time\"");
        foreach (string name in (string[])["axisP", "axisI", "axisD", "axisF", "setpoint", "gyroADC", "gyroUnfilt", "motor", "accSmooth", "eRPM"])
        {
            int count = name is "setpoint" or "motor" or "eRPM" ? 4 : 3;
            for (int i = 0; i < count; i++)
                text.Append(CultureInfo.InvariantCulture, $",\"{name}[{i}]\"");
        }
        text.Append(",\"vbatLatest\"\n");

        var random = new Random(flight.Seed);
        double[][] sticks = [.. Enumerable.Range(0, 3).Select(axis => CreateStickMoves(random, axis, durationSeconds))];

        double dt = 1.0 / SampleRate;
        double omega = 2 * Math.PI * flight.NaturalFrequencyHz;
        // How strongly the simple low-pass filter (150 Hz) smooths the gyro.
        double smoothing = 1 - Math.Exp(-2 * Math.PI * 150 * dt);

        var rate = new double[3];          // how fast the quad really turns
        var acceleration = new double[3];
        var filtered = new double[3];
        var integral = new double[3];
        var previousFiltered = new double[3];
        var previousStick = new double[3];
        double motorPhase = 0;
        double volts = 16.8;
        Quaternion attitude = Quaternion.Identity;

        int samples = (int)(durationSeconds * SampleRate);
        for (int n = 0; n < samples; n++)
        {
            double t = n * dt;
            double throttle = Throttle(t, durationSeconds);
            // Motors spin faster with more throttle, so the vibration gets higher too.
            double motorHz = 110 + 260 * throttle;
            motorPhase += 2 * Math.PI * motorHz * dt;

            var p = new double[3];
            var i = new double[3];
            var d = new double[3];
            var f = new double[3];
            var unfiltered = new double[3];
            for (int axis = 0; axis < 3; axis++)
            {
                double stick = sticks[axis][n];
                // The second-order system, calculated in small time steps.
                acceleration[axis] += dt * (omega * omega * (stick - rate[axis]) - 2 * flight.Damping * omega * acceleration[axis]);
                rate[axis] += dt * acceleration[axis];

                double vibration = flight.NoiseLevel * (0.3 + throttle) * Math.Sin(motorPhase + axis);
                unfiltered[axis] = rate[axis] + vibration + (random.NextDouble() - 0.5) * 4;
                filtered[axis] += smoothing * (unfiltered[axis] - filtered[axis]);

                double error = stick - filtered[axis];
                integral[axis] = Math.Clamp(integral[axis] + error * dt * Igain * 0.05, -150, 150);
                p[axis] = error * Pgain * 0.032;
                i[axis] = integral[axis];
                d[axis] = axis == 2 ? 0 : -(filtered[axis] - previousFiltered[axis]) / dt * Dgain * 0.0002;
                f[axis] = (stick - previousStick[axis]) / dt * Fgain * 0.00006;
                previousFiltered[axis] = filtered[axis];
                previousStick[axis] = stick;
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

            double roll = p[0] + i[0] + d[0] + f[0];
            double pitch = p[1] + i[1] + d[1] + f[1];
            double yaw = p[2] + i[2] + d[2] + f[2];
            AppendMotor(text, throttle, -roll + pitch - yaw);
            AppendMotor(text, throttle, -roll - pitch + yaw);
            AppendMotor(text, throttle, roll + pitch + yaw);
            AppendMotor(text, throttle, roll - pitch - yaw);

            // The accelerometer of this simple quad only feels gravity, so it always shows where "up" is.
            var turn = new Vector3((float)rate[0], (float)rate[1], (float)rate[2]) * (float)(Math.PI / 180 * dt);
            if (turn.Length() > 0)
                attitude = Quaternion.Normalize(attitude * Quaternion.CreateFromAxisAngle(Vector3.Normalize(turn), turn.Length()));
            Vector3 up = Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(attitude)) * OneG;
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round(up.X)},{Math.Round(up.Y)},{Math.Round(up.Z)}");

            // Electrical turns per minute, divided by 100, like Betaflight stores it.
            for (int motor = 0; motor < 4; motor++)
                text.Append(CultureInfo.InvariantCulture, $",{Math.Round(motorHz * 60 / 100 * (MotorPoles / 2))}");
            // More throttle drains the battery faster.
            volts -= dt * throttle * 0.08;
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round((volts - throttle * 0.8) * 100)}\n");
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
            ("rollPID", $"{Pgain},{Igain},{Dgain}"),
            ("pitchPID", $"{Pgain},{Igain},{Dgain}"),
            ("yawPID", $"{Pgain},{Igain},0"),
            ("feedforward_weight", $"{Fgain},{Fgain},{Fgain}"),
            ("gyro_lpf1_static_hz", "150"),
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
                target[n] = size;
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

    /// <summary>Throttle from 0 to 1: take-off, slow waves with a few punches, landing.</summary>
    private static double Throttle(double t, double duration)
    {
        double wave = 0.38 + 0.12 * Math.Sin(t * 0.9) + 0.35 * Math.Pow(Math.Max(0, Math.Sin(t * 0.55)), 8);
        double ramp = Math.Clamp(Math.Min(t, duration - t) / 0.8, 0, 1);
        return wave * ramp;
    }

    private static void AppendRounded(StringBuilder text, double[] values)
    {
        foreach (double value in values)
            text.Append(CultureInfo.InvariantCulture, $",{Math.Round(value)}");
    }

    private static void AppendMotor(StringBuilder text, double throttle, double correction) =>
        text.Append(CultureInfo.InvariantCulture, $",{Math.Round(Math.Clamp(48 + throttle * 1999 + correction, 48, 2047))}");
}
