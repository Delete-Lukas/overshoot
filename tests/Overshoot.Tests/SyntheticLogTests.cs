using System.Text;
using Overshoot.Core.Demo;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public class SyntheticLogTests
{
    private static readonly IReadOnlyList<FlightLog> Flights =
        CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticLog.CreateCsv())), SyntheticLog.FileName);

    [Fact]
    public void Demo_has_three_flights_that_are_marked_as_synthetic()
    {
        Assert.Equal(3, Flights.Count);
        Assert.All(Flights, flight =>
        {
            Assert.True(flight.IsSynthetic);
            Assert.StartsWith("SYNTHETIC", flight.Settings.Get("Craft name"));
            Assert.StartsWith("SYNTHETIC", flight.Settings.Get("Product"));
            Assert.Empty(flight.Notices);
        });
    }

    [Fact]
    public void Demo_has_the_sample_rate_and_length_we_chose() => Assert.All(Flights, flight =>
    {
        Assert.Equal(SyntheticLog.SampleRate, flight.SampleRate, 6);
        Assert.Equal(SyntheticLog.DurationSeconds, flight.Duration + 1.0 / SyntheticLog.SampleRate, 6);
    });

    [Fact]
    public void Demo_contains_every_field_the_viewer_shows() => Assert.All(Flights, flight =>
    {
        foreach (Axis axis in Enum.GetValues<Axis>())
        {
            Assert.NotNull(flight.Get(FlightFields.Setpoint(axis)));
            Assert.NotNull(flight.Get(FlightFields.Gyro(axis)));
            Assert.NotNull(flight.Get(FlightFields.GyroUnfiltered(axis)));
            Assert.NotNull(flight.Get(FlightFields.P(axis)));
            Assert.NotNull(flight.Get(FlightFields.I(axis)));
            Assert.NotNull(flight.Get(FlightFields.D(axis)));
            Assert.NotNull(flight.Get(FlightFields.F(axis)));
        }
        for (int i = 0; i < 4; i++)
            Assert.All(flight.Get(FlightFields.Motor(i))!, value => Assert.InRange(value, 48, 2047));
        Assert.All(FlightFields.ThrottlePercent(flight)!, value => Assert.InRange(value, 0, 100));
        Assert.All(Overshoot.Core.Analysis.Signals.MotorHz(flight, 0)!, value => Assert.InRange(value, 109, 371));
        Assert.All(Overshoot.Core.Analysis.Signals.BatteryPercent(flight)!, value => Assert.InRange(value, 0, 101));
        Assert.True(Overshoot.Core.Replay.AttitudeEstimator.Estimate(flight)!.UsesAccelerometer);
    });

    [Fact]
    public void Demo_is_the_same_every_time() => Assert.Equal(SyntheticLog.CreateCsv(), SyntheticLog.CreateCsv());

    [Fact]
    public void Older_logs_use_the_throttle_command_instead()
    {
        const string csv = "loopIteration,time,rcCommand[3]\n0,0,1000\n1,1000,1500\n2,2000,2000\n";
        FlightLog log = CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(csv)), "old.csv")[0];
        Assert.Equal([0, 50, 100], FlightFields.ThrottlePercent(log)!);
    }
}
