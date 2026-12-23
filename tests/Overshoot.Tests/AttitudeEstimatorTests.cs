using Overshoot.Core.Logs;
using Overshoot.Core.Replay;

namespace Overshoot.Tests;

public class AttitudeEstimatorTests
{
    private static Dictionary<string, Func<double, double>> Gyro(Func<double, double> x, Func<double, double> y, Func<double, double> z) =>
        new() { ["gyroADC[0]"] = x, ["gyroADC[1]"] = y, ["gyroADC[2]"] = z };

    [Theory]
    [InlineData(90, 0, 0)]
    [InlineData(0, 60, 0)]
    [InlineData(0, 0, -120)]
    public void Turning_with_a_known_speed_gives_the_known_angle(double roll, double pitch, double yaw)
    {
        FlightLog log = TestLogs.Make(1000, 1.001, Gyro(_ => roll, _ => pitch, _ => yaw));
        Attitude attitude = AttitudeEstimator.Estimate(log)!;
        (double r, double p, double y) = attitude.AnglesAt(log.SampleCount - 1);
        Assert.Equal(roll, r, 0.2);
        Assert.Equal(pitch, p, 0.2);
        Assert.Equal(yaw, y, 0.2);
        Assert.False(attitude.UsesAccelerometer);
    }

    [Fact]
    public void The_order_of_turns_matters()
    {
        // First roll 90 degrees right, then pitch 90 degrees: the nose points to the side, not to the ground.
        FlightLog log = TestLogs.Make(1000, 2.001, Gyro(t => t < 1 ? 90 : 0, t => t < 1 ? 0 : 90, _ => 0));
        Attitude attitude = AttitudeEstimator.Estimate(log)!;
        var nose = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, attitude.Orientation[^1]);
        Assert.Equal(0, nose.Z, 0.02);
        Assert.Equal(1, Math.Abs(nose.Y), 0.02);
    }

    [Fact]
    public void Accelerometer_gives_the_tilt_at_the_start_and_removes_drift()
    {
        // The quad stands with 20 degrees roll. The gyro has an error of 1 degree per second.
        double tilt = 20 * Math.PI / 180;
        var fields = Gyro(_ => 1, _ => 0, _ => 0);
        fields["accSmooth[0]"] = _ => 0;
        fields["accSmooth[1]"] = _ => 2048 * Math.Sin(tilt);
        fields["accSmooth[2]"] = _ => 2048 * Math.Cos(tilt);
        FlightLog log = TestLogs.Make(500, 60, fields, ("acc_1G", "2048"));
        Attitude attitude = AttitudeEstimator.Estimate(log)!;
        Assert.True(attitude.UsesAccelerometer);
        Assert.Equal(20, attitude.AnglesAt(0).Roll, 0.2);
        Assert.Equal(20, attitude.AnglesAt(log.SampleCount - 1).Roll, 4.0); // without correction it would be 80
    }

    [Fact]
    public void Without_gyro_there_is_no_attitude() =>
        Assert.Null(AttitudeEstimator.Estimate(TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 })));
}
