using Overshoot.Core.Analysis;
using Overshoot.Core.Demo;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

/// <summary>
/// Checks the step response with a system whose answer is known from the textbook:
/// overshoot = exp(-pi * z / sqrt(1 - z^2)) for damping z.
/// </summary>
public class StepResponseTests
{
    private static FlightLog Simulate(double frequencyHz, double damping, double rate, double noise, double stick = 400, double seconds = 40, int seed = 3)
    {
        var random = new Random(seed);
        int count = (int)(seconds * rate);
        var time = new double[count];
        var setpoint = new float[count];
        var gyro = new float[count];
        double target = 0, smooth1 = 0, smooth2 = 0, x = 0, v = 0, nextMove = 0.5;
        double omega = 2 * Math.PI * frequencyHz;
        const int steps = 20; // small steps, so the simulation itself is exact
        double dt = 1 / rate / steps;
        for (int n = 0; n < count; n++)
        {
            time[n] = n / rate;
            if (time[n] >= nextMove)
            {
                target = target == 0 ? (random.NextDouble() * 2 - 1) * stick : 0;
                nextMove += 0.1 + 0.4 * random.NextDouble();
            }
            smooth1 += (target - smooth1) * (1 - Math.Exp(-1 / rate / 0.006));
            smooth2 += (smooth1 - smooth2) * (1 - Math.Exp(-1 / rate / 0.006));
            setpoint[n] = (float)smooth2;
            for (int k = 0; k < steps; k++)
            {
                v += dt * (omega * omega * (smooth2 - x) - 2 * damping * omega * v);
                x += dt * v;
            }
            gyro[n] = (float)(x + (random.NextDouble() - 0.5) * 2 * noise);
        }
        return new FlightLog
        {
            SourceName = "test", FlightNumber = 1, Time = time, SampleRate = rate, Settings = new LogSettings(), Notices = [],
            Fields = new Dictionary<string, float[]> { ["setpoint[0]"] = setpoint, ["gyroADC[0]"] = gyro },
        };
    }

    /// <summary>10 % to 90 % rise time of the exact textbook curve.</summary>
    private static double ExactRiseTime(double frequencyHz, double z)
    {
        double w = 2 * Math.PI * frequencyHz, wd = w * Math.Sqrt(1 - z * z);
        double Step(double t) => 1 - Math.Exp(-z * w * t) * (Math.Cos(wd * t) + z / Math.Sqrt(1 - z * z) * Math.Sin(wd * t));
        double Find(double value) { double t = 0; while (Step(t) < value) t += 1e-6; return t; }
        return Find(0.9) - Find(0.1);
    }

    [Theory]
    [InlineData(8, 0.3, 1000, 5)]
    [InlineData(8, 0.5, 1000, 5)]
    [InlineData(12, 0.4, 2000, 5)]
    [InlineData(12, 0.7, 1000, 5)]
    [InlineData(15, 0.5, 4000, 5)]
    [InlineData(15, 0.9, 1000, 5)]
    [InlineData(20, 0.5, 1000, 5)]
    public void Finds_the_known_answer_of_a_second_order_system(double frequency, double damping, double rate, double noise)
    {
        StepResponseResult result = StepResponse.Calculate(Simulate(frequency, damping, rate, noise), Axis.Roll);

        double overshoot = Math.Exp(-Math.PI * damping / Math.Sqrt(1 - damping * damping));
        double rise = ExactRiseTime(frequency, damping);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"overshoot {result.Overshoot:0.000} exact {overshoot:0.000} | rise {result.RiseTime * 1000:0.0} ms exact {rise * 1000:0.0} ms | final {result.FinalValue:0.000} | explained {result.Explained:0.00} | windows {result.WindowsUsed}/{result.WindowsQuiet}/{result.WindowsRejected}");
        Assert.Equal(AnalysisStatus.Ok, result.Status);
        Assert.Equal(overshoot, result.Overshoot!.Value, 0.03);
        Assert.InRange(result.RiseTime!.Value / rise, 0.92, 1.08);
        Assert.Equal(1, result.FinalValue!.Value, 0.03);
    }

    [Fact]
    public void A_quad_faster_than_the_method_can_measure_still_gets_a_plausible_rise_time()
    {
        // The real answer is 4 ms. The method cannot see that exactly, but it must not fail.
        StepResponseResult result = StepResponse.Calculate(Simulate(80, 0.7, 2000, 3), Axis.Roll);
        Assert.InRange(result.RiseTime!.Value, 0.004, 0.008);
    }

    [Fact]
    public void Still_right_with_strong_noise()
    {
        StepResponseResult result = StepResponse.Calculate(Simulate(12, 0.4, 1000, noise: 20), Axis.Roll);
        Assert.Equal(0.254, result.Overshoot!.Value, 0.04);
        Assert.Equal(8, result.Sections);
        Assert.All(result.Time.Index(), point => Assert.True(result.Low[point.Index] <= result.High[point.Index]));
    }

    [Fact]
    public void Quiet_sticks_give_no_result_instead_of_a_wrong_one()
    {
        StepResponseResult result = StepResponse.Calculate(Simulate(12, 0.4, 1000, noise: 5, stick: 20), Axis.Roll);
        Assert.Equal(AnalysisStatus.NotEnoughData, result.Status);
        Assert.Equal(0, result.WindowsUsed);
        Assert.True(result.WindowsQuiet > 50);
        Assert.Null(result.Overshoot);
    }

    [Fact]
    public void A_gyro_that_does_not_follow_the_sticks_gives_no_result()
    {
        FlightLog log = Simulate(12, 0.4, 1000, noise: 5);
        var random = new Random(9);
        float[] unrelated = [.. log.Time.Select(_ => (float)(random.NextDouble() * 400 - 200))];
        var broken = new FlightLog
        {
            SourceName = "test", FlightNumber = 1, Time = log.Time, SampleRate = 1000, Settings = log.Settings, Notices = [],
            Fields = new Dictionary<string, float[]> { ["setpoint[0]"] = log.Get("setpoint[0]")!, ["gyroADC[0]"] = unrelated },
        };
        StepResponseResult result = StepResponse.Calculate(broken, Axis.Roll);
        Assert.NotEqual(AnalysisStatus.Ok, result.Status);
        Assert.Empty(result.Average);
    }

    [Fact]
    public void Missing_fields_are_named()
    {
        StepResponseResult result = StepResponse.Calculate(Simulate(12, 0.4, 1000, 5), Axis.Yaw);
        Assert.Equal(AnalysisStatus.MissingField, result.Status);
        Assert.Equal("setpoint[2], gyroADC[2]", result.MissingFields);
    }

    [Fact]
    public void Only_the_selected_time_range_is_used()
    {
        FlightLog log = Simulate(12, 0.4, 1000, 5);
        StepResponseResult all = StepResponse.Calculate(log, Axis.Roll);
        StepResponseResult part = StepResponse.Calculate(log, Axis.Roll, (10, 20));
        Assert.InRange(part.WindowsUsed, 10, all.WindowsUsed / 2);
    }

    [Fact]
    public void The_two_demo_flights_are_told_apart()
    {
        IReadOnlyList<FlightLog> demo = CsvLogReader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(SyntheticLog.CreateCsv())), "demo");
        StepResponseResult good = StepResponse.Calculate(demo[0], Axis.Roll);
        StepResponseResult bouncy = StepResponse.Calculate(demo[1], Axis.Roll);
        Assert.InRange(good.Overshoot!.Value, 0, 0.08);
        Assert.InRange(bouncy.Overshoot!.Value, 0.3, 0.45);
    }
}
