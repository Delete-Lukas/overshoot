namespace Overshoot.Core.Simulation;

/// <summary>A very simple quad: how strongly it turns and how slowly its motors react.</summary>
/// <param name="Strength">Acceleration in deg/s² for each unit of the PID sum.</param>
/// <param name="MotorDelay">Seconds until a motor has reached 63 % of a new speed.</param>
public sealed record QuadModel(double Strength, double MotorDelay)
{
    /// <summary>How quickly the air stops the turning (per second).</summary>
    public double AirBrake { get; init; } = 2;
}

/// <param name="P">The numbers from the Betaflight configurator.</param>
public sealed record PidGains(double P, double I, double D, double F);

public sealed record SimulationResult(double[] Time, double[] Setpoint, double[] Gyro, double[] P, double[] I, double[] D, double[] F);

/// <summary>
/// A small simulation to learn what P, I, D and F do. It is a simplified model and not a copy of a real
/// quad: use it to understand directions ("more D brakes"), not to find final numbers.
/// </summary>
public static class PidSimulator
{
    // Betaflight's numbers are scaled so that they are easy to read. These factors turn them into real
    // units. They were checked against the P, I, D and F values in real flight logs.
    public const double ScaleP = 0.032029, ScaleI = 0.244381, ScaleD = 0.000529, ScaleF = 0.00013754;

    private const double Rate = 4000;
    private const double Limit = 500;

    /// <param name="stickSize">Size of the stick jump in deg/s (0 = sticks stay still).</param>
    /// <param name="push">Outside push in deg/s² during the whole time (0 = none).</param>
    /// <param name="filterHz">Low-pass of the gyro. The D-term gets a second one at half that frequency.</param>
    public static SimulationResult Run(QuadModel quad, PidGains gains, double stickSize, double push, double filterHz, double seconds = 0.5)
    {
        int count = (int)(seconds * Rate);
        const double dt = 1 / Rate;
        const double start = 0.05;
        double[] time = new double[count], setpoints = new double[count], gyros = new double[count];
        double[] ps = new double[count], integrals = new double[count], ds = new double[count], fs = new double[count];

        double Share(double hz) => 1 - Math.Exp(-2 * Math.PI * hz * dt);
        double gyroShare = Share(filterHz), dShare = Share(filterHz / 2), stickShare = Share(40), motorShare = 1 - Math.Exp(-dt / quad.MotorDelay);
        double rate = 0, motor = 0, gyro = 0, previousGyro = 0, d = 0, integral = 0, stick1 = 0, stick2 = 0, previousStick = 0;
        for (int n = 0; n < count; n++)
        {
            double t = n * dt;
            // A thumb and the radio link cannot jump, so the step is smoothed.
            stick1 += stickShare * ((t >= start ? stickSize : 0) - stick1);
            stick2 += stickShare * (stick1 - stick2);

            gyro += gyroShare * (rate - gyro);
            double error = stick2 - gyro;
            double p = gains.P * ScaleP * error;
            integral = Math.Clamp(integral + gains.I * ScaleI * error * dt, -Limit, Limit);
            d += dShare * (-(gyro - previousGyro) / dt * gains.D * ScaleD - d);
            double f = gains.F * ScaleF * (stick2 - previousStick) / dt;
            previousGyro = gyro;
            previousStick = stick2;

            motor += motorShare * (Math.Clamp(p + integral + d + f, -Limit, Limit) - motor);
            rate += dt * (motor * quad.Strength + (t >= start ? push : 0) - rate * quad.AirBrake);

            (time[n], setpoints[n], gyros[n], ps[n], integrals[n], ds[n], fs[n]) = (t - start, stick2, rate, p, integral, d, f);
        }
        return new SimulationResult(time, setpoints, gyros, ps, integrals, ds, fs);
    }
}
