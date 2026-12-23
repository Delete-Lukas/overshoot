using System.Text;
using Overshoot.Core.Analysis;
using Overshoot.Core.Demo;
using Overshoot.Core.Guide;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Tests;

/// <summary>Motors, propwash, filters and the units of different Betaflight versions.</summary>
public class QuadCheckTests
{
    [Fact]
    public void Damaged_propeller_is_found()
    {
        MotorReport good = MotorCheck.Calculate(TestLogs.Demo[0])!, damaged = MotorCheck.Calculate(TestLogs.Demo[2])!;
        Assert.Null(good.Suspect);
        Assert.Null(MotorCheck.Calculate(TestLogs.Demo[1])!.Suspect);
        Assert.Equal(3, damaged.Suspect!.Value.Number);
        // Vibration x (0.5 + throttle), and roll and pitch together make it 1.41 times larger.
        Assert.InRange(damaged.Motors[2].Vibration!.Value, 5 * 0.7 * 1.41, 5 * 1.1 * 1.41);
        Assert.InRange(damaged.Motors[1].Vibration!.Value, 0.5, 1.8);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void The_right_motor_is_blamed(int number)
    {
        double[] vibration = [1, 1, 1, 1];
        vibration[number - 1] = 5;
        Assert.Equal(number, MotorCheck.Calculate(TuneFinderTests.Fly(SyntheticLog.WellTuned with { Vibration = vibration }))!.Suspect!.Value.Number);
    }

    [Fact]
    public void Battery_too_far_back_makes_the_back_motors_work_harder()
    {
        MotorBalance balance = MotorCheck.Calculate(TestLogs.Demo[0])!.Balance!;
        Assert.Equal((60 + 110 + 20 + 70) / 2 / 19.99, balance.Back, 0.7);
        Assert.Equal(0, balance.Right, 0.4);
        Assert.Equal((60 - 70 + 20 - 110) / 2 / 19.99, balance.Diagonal, 0.4);
    }

    [Fact]
    public void Stalled_motor_is_found_and_a_missing_telemetry_is_not_a_stall()
    {
        FlightLog Make(double stalledSpeed) => TestLogs.Make(1000, 20, new()
        {
            ["motor[0]"] = _ => 1200, ["motor[1]"] = _ => 1200, ["motor[2]"] = _ => 1200, ["motor[3]"] = _ => 1200, ["gyroADC[0]"] = _ => 0, ["gyroADC[1]"] = _ => 0,
            ["eRPM[0]"] = _ => 800, ["eRPM[1]"] = t => t is > 7 and < 7.1 ? stalledSpeed : 800, ["eRPM[2]"] = _ => 800, ["eRPM[3]"] = _ => 800,
        }, ("motorOutput", "48,2047"), ("motor_poles", "14"));
        MotorReport report = MotorCheck.Calculate(Make(50))!;
        Assert.Equal(7, Assert.Single(report.Motors[1].Stalls), 0.01);
        Assert.Empty(report.Motors[0].Stalls);
        Assert.All(MotorCheck.Calculate(Make(700))!.Motors, motor => Assert.Empty(motor.Stalls));
        Assert.Equal(0, report.VibrationWindows); // all motors equally fast: nobody can tell which one shakes
        Assert.Null(report.Suspect);
    }

    [Fact]
    public void Propwash_is_measured_at_the_right_moments()
    {
        PropwashReport weak = Propwash.Calculate(TestLogs.Demo[0]), strong = Propwash.Calculate(TestLogs.Demo[1]);
        Assert.Equal(5, weak.Events.Count);
        Assert.All(weak.Events.Zip((double[])[4.5, 9.2, 14.1, 18.8, 23.6]), pair => Assert.InRange(pair.First.Time - pair.Second, 0.35, 0.8));
        Assert.True(strong.Typical > weak.Typical);
        Assert.True(weak.Typical > 2 * weak.Calm);
        Assert.InRange(Propwash.Calculate(TuneFinderTests.Fly(SyntheticLog.WellTuned with { Propwash = 0 })).Typical!.Value, 0, 1.5);
    }

    [Fact]
    public void Propwash_names_missing_fields() =>
        Assert.Contains("setpoint[3]", Propwash.Calculate(TestLogs.Make(1000, 5, new() { ["gyroADC[0]"] = _ => 0 })).Missing);

    [Fact]
    public void Noise_with_other_filters_is_predicted_correctly()
    {
        // The same random vibration through the old and the new filter.
        var random = new Random(4);
        double[] raw = [.. Enumerable.Range(0, 40000).Select(_ => (random.NextDouble() - 0.5) * 30)];
        FilterSettings Settings(double hz) => new() { Rate = 2000, LowPass1 = LowPassType.Pt1, LowPass1Hz = hz };
        double[] old = new FilterChain(Settings(200)).Run(raw), next = new FilterChain(Settings(240)).Run(raw);
        FlightLog Log(double[] gyro) => TestLogs.Make(2000, 20, new()
        {
            ["gyroADC[0]"] = t => gyro[(int)Math.Round(t * 2000)], ["gyroADC[1]"] = t => gyro[(int)Math.Round(t * 2000)],
        }, ("looptime", "500"), ("pid_process_denom", "1"), ("gyro_lpf1_type", "0"), ("gyro_lpf1_static_hz", "200"));
        FilterFinder finder = FilterFinder.Create(FlightAnalysis.Calculate(Log(old)))!;
        double real = FilterFinder.Create(FlightAnalysis.Calculate(Log(next)))!.Predict(1, 1).GyroNoise;
        Assert.Equal(real, finder.Predict(1.2, 1).GyroNoise, real * 0.02);
        Assert.True(finder.Predict(1.2, 1).GyroDelay < finder.Predict(1, 1).GyroDelay);
        Assert.Null(FilterFinder.Create(FlightAnalysis.Calculate(TestLogs.Make(1000, 5, new() { ["gyroADC[0]"] = _ => 1 }))));
    }

    [Fact]
    public void Filter_commands_can_be_undone_and_leave_switched_off_filters_alone()
    {
        var log = new LogSettings();
        foreach ((string key, string value) in ((string, string)[])[("gyro_lpf1_static_hz", "0"), ("gyro_lpf1_dyn_hz", "0,500"), ("gyro_lpf2_static_hz", "500"),
            ("simplified_gyro_filter", "1"), ("dterm_lpf1_dyn_hz", "75,150"), ("dterm_lpf1_static_hz", "75"), ("simplified_dterm_filter", "0")])
        {
            log.Set(key, value);
        }
        PidChange change = FilterFinder.Commands(log, 1.1, 0.8)!;
        Assert.Equal("set simplified_gyro_filter = OFF\nset gyro_lpf2_static_hz = 550\nset dterm_lpf1_static_hz = 60\nset dterm_lpf1_dyn_min_hz = 60\nset dterm_lpf1_dyn_max_hz = 120\nsave\n", change.Commands);
        Assert.Equal("set gyro_lpf2_static_hz = 500\nset simplified_gyro_filter = ON\nset dterm_lpf1_static_hz = 75\nset dterm_lpf1_dyn_min_hz = 75\nset dterm_lpf1_dyn_max_hz = 150\nsave\n", change.Undo);
        Assert.Null(FilterFinder.Commands(log, 1, 1));
        Assert.Null(FilterFinder.Commands(new LogSettings(), 1.2, 1.2));
    }

    private static FlightLog ReadCsv(string settings, string names, params string[] rows) =>
        CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes($"{settings}loopIteration,time,{names}\n{string.Concat(rows.Select((row, i) => $"{i},{i * 1000},{row}\n"))}")), "units.csv")[0];

    [Fact]
    public void High_resolution_logs_have_the_same_units_as_others()
    {
        FlightLog log = ReadCsv("blackbox_high_resolution,1\n", "gyroADC[0],setpoint[0],setpoint[3],rcCommand[0],rcCommand[3],axisP[0]", "1234,-2000,500,2500,15000,77", "0,0,500,0,10000,77");
        Assert.Equal(123.4f, log.Get("gyroADC[0]")![0], 3);
        Assert.Equal(-200, log.Get("setpoint[0]")![0], 3);
        Assert.Equal(500, log.Get("setpoint[3]")![0]); // the throttle is never stored larger
        Assert.Equal(250, log.Get("rcCommand[0]")![0], 3);
        Assert.Equal(1500, log.Get("rcCommand[3]")![0], 3);
        Assert.Equal(77, log.Get("axisP[0]")![0]);
    }

    [Fact]
    public void Stick_values_of_Betaflight_2026_12_are_converted()
    {
        FlightLog log = ReadCsv("rc_command_scale,1000\n", "rcCommand[0],rcCommand[3]", "1000,250", "-500,1000");
        Assert.Equal([500, -250], log.Get("rcCommand[0]")!);
        Assert.Equal([25, 100], FlightFields.ThrottlePercent(log)!);
    }
}
