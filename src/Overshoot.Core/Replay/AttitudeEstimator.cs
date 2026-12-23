using System.Numerics;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Replay;

/// <summary>The estimated orientation of the quad for every sample.</summary>
/// <param name="Orientation">Turns directions of the quad into directions of the world.</param>
/// <param name="UsesAccelerometer">False if tilt drifts too, because the log has no accelerometer.</param>
public sealed record Attitude(Quaternion[] Orientation, bool UsesAccelerometer)
{
    /// <summary>Angles in degrees: roll right, nose down and turn left are positive.</summary>
    public (double Roll, double Pitch, double Yaw) AnglesAt(int index)
    {
        Quaternion q = Orientation[index];
        double roll = Math.Atan2(2 * (q.W * q.X + q.Y * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        double pitch = Math.Asin(Math.Clamp(2 * (q.W * q.Y - q.Z * q.X), -1, 1));
        double yaw = Math.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z));
        return (roll * 180 / Math.PI, pitch * 180 / Math.PI, yaw * 180 / Math.PI);
    }
}

/// <summary>
/// Estimates the orientation from gyro and accelerometer.
/// <para>
/// The gyro says how fast the quad turns. Adding that up gives the orientation, but small errors add up
/// too. When the quad flies calmly, the accelerometer shows where "up" is, which slowly corrects the
/// tilt. Nothing corrects the heading, so it drifts. Position cannot be calculated from this at all.
/// </para>
/// Axes: x = forward, y = left, z = up, the same as in Betaflight.
/// </summary>
public static class AttitudeEstimator
{
    /// <summary>How fast the accelerometer corrects the tilt (per second).</summary>
    private const float Correction = 0.3f;

    /// <summary>The accelerometer is only trusted if it shows about 1 g and the quad turns slowly.</summary>
    private const float LargestGError = 0.15f;
    private const float FastestTurn = 60 * MathF.PI / 180;

    /// <returns>Null if the log has no gyro.</returns>
    public static Attitude? Estimate(FlightLog log, CancellationToken cancel = default)
    {
        float[]? gx = log.Get(FlightFields.Gyro(Axis.Roll)), gy = log.Get(FlightFields.Gyro(Axis.Pitch)), gz = log.Get(FlightFields.Gyro(Axis.Yaw));
        if (gx is null || gy is null || gz is null)
            return null;

        float[]? ax = log.Get("accSmooth[0]"), ay = log.Get("accSmooth[1]"), az = log.Get("accSmooth[2]");
        double? oneG = log.Settings.GetNumber("acc_1G");
        bool hasAccelerometer = ax is not null && ay is not null && az is not null && oneG > 0;

        // gyro_scale is 1 in Betaflight. Other values convert to radians per microsecond, so they are not usable here.
        const float toRadians = MathF.PI / 180;
        var result = new Quaternion[log.SampleCount];
        Quaternion q = Quaternion.Identity;
        if (hasAccelerometer)
            q = StartFrom(new Vector3(ax![0], ay![0], az![0]) / (float)oneG!.Value);

        for (int i = 0; i < result.Length; i++)
        {
            if (i % 65536 == 0)
                cancel.ThrowIfCancellationRequested();

            // During a recording gap nobody knows what happened, so the quad stays as it was.
            float dt = i == 0 ? 0 : (float)(log.Time[i] - log.Time[i - 1]);
            if (dt < 0.1f)
            {
                var turn = new Vector3(gx[i], gy[i], gz[i]) * toRadians;
                if (float.IsNaN(turn.LengthSquared()))
                    turn = Vector3.Zero;

                if (hasAccelerometer)
                {
                    Vector3 force = new Vector3(ax![i], ay![i], az![i]) / (float)oneG!.Value;
                    if (MathF.Abs(force.Length() - 1) < LargestGError && turn.Length() < FastestTurn)
                    {
                        // The direction "up" as the quad sees it: measured, and according to our estimate.
                        Vector3 estimated = Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(q));
                        turn += Vector3.Cross(Vector3.Normalize(force), estimated) * Correction;
                    }
                }

                float angle = turn.Length() * dt;
                if (angle > 0)
                    q = Quaternion.Normalize(q * Quaternion.CreateFromAxisAngle(Vector3.Normalize(turn), angle));
            }
            result[i] = q;
        }
        return new Attitude(result, hasAccelerometer);
    }

    /// <summary>The tilt at the start, assuming that the quad stands still.</summary>
    private static Quaternion StartFrom(Vector3 force)
    {
        if (!(MathF.Abs(force.Length() - 1) < LargestGError))
            return Quaternion.Identity;
        Vector3 up = Vector3.Normalize(force);
        Vector3 axis = Vector3.Cross(up, Vector3.UnitZ);
        float angle = MathF.Acos(Math.Clamp(up.Z, -1, 1));
        return axis.Length() < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
    }
}
