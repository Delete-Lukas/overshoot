using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Tests;

/// <summary>Checks the smaller tools with signals whose right answer is known.</summary>
public class ToolsTests
{
    private static double Sine(double t, double hz) => Math.Sin(2 * Math.PI * hz * t);

    [Theory]
    [InlineData(0.003)]
    [InlineData(0.0104)]
    public void Delay_between_two_signals_is_found(double delay)
    {
        double Signal(double t) => 100 * Sine(t, 3.1) + 40 * Sine(t, 11.7) + 20 * Sine(t, 23.3);
        FlightLog log = TestLogs.Make(1000, 20, new() { ["a"] = Signal, ["b"] = t => Signal(t - delay) });
        Assert.Equal(delay, SignalDelay.Measure(log, log.Get("a"), log.Get("b"))!.Value, 0.0003);
    }

    [Fact]
    public void Unrelated_signals_have_no_delay()
    {
        FlightLog log = TestLogs.Make(1000, 20, new() { ["a"] = t => Sine(t, 5), ["b"] = t => Sine(t, 13) });
        Assert.Null(SignalDelay.Measure(log, log.Get("a"), log.Get("b")));
        Assert.Null(SignalDelay.Measure(log, log.Get("a"), null));
    }

    [Fact]
    public void Delay_of_a_filter_is_found_although_the_signal_vibrates()
    {
        var filter = new FilterChain(new FilterSettings { Rate = 2000, LowPass1 = LowPassType.Pt1, LowPass1Hz = 100 });
        var random = new Random(3);
        double[] raw = [.. Enumerable.Range(0, 40000).Select(i => 80 * Sine(i / 2000.0, 4.3) + 30 * Sine(i / 2000.0, 260) + random.NextDouble() * 10)];
        double[] filtered = filter.Run(raw);
        FlightLog log = TestLogs.Make(2000, 20, new() { ["a"] = t => raw[(int)Math.Round(t * 2000)], ["b"] = t => filtered[(int)Math.Round(t * 2000)] });
        Assert.Equal(filter.Delay(4), SignalDelay.Measure(log, log.Get("a"), log.Get("b"))!.Value, 0.0001);
    }

    [Fact]
    public void Distribution_counts_correctly()
    {
        FlightLog log = TestLogs.Make(1000, 10, new() { ["a"] = t => t < 2.5 ? -30 : 10 });
        Distribution d = Distribution.Calculate(log, log.Get("a")!, -40, 40, 4)!;
        Assert.Equal([-30, -10, 10, 30], d.Center);
        Assert.Equal([25, 0, 75, 0], d.Percent);
        Assert.Equal((0, 15, 30, 30), (d.Mean, d.MeanSize, d.Largest, d.Percentile95));
    }

    [Fact]
    public void Error_grows_with_the_setpoint_if_the_gyro_is_ten_percent_too_slow()
    {
        FlightLog log = TestLogs.Make(1000, 40, new() { ["setpoint[0]"] = t => t * 10, ["gyroADC[0]"] = t => t * 9 });
        ErrorBySetpoint result = ErrorBySetpoint.Calculate(log, Axis.Roll, 500, 10)!;
        Assert.Equal(2.5, result.MeanError[0], 0.1);
        Assert.Equal(32.5, result.MeanError[6], 0.2);
        Assert.True(double.IsNaN(result.MeanError[9])); // never that fast: no data instead of 0
    }

    [Fact]
    public void Time_map_shows_when_a_vibration_happened()
    {
        FlightLog log = TestLogs.Make(1000, 10, new() { ["a"] = t => t < 5 ? 10 * Sine(t, 100) : 10 * Sine(t, 300) });
        TimeMap map = Noise.CalculateTimeMap(log, log.Get("a")!, 40)!;
        double Peak(int column) => map.Frequency[Enumerable.Range(0, map.Frequency.Length).MaxBy(row => map.Amplitude[row, column])];
        Assert.Equal(100, Peak(5), 4.0);
        Assert.Equal(300, Peak(35), 4.0);
    }

    [Theory]
    [InlineData(LowPassType.Pt1)]
    [InlineData(LowPassType.Pt2)]
    [InlineData(LowPassType.Pt3)]
    [InlineData(LowPassType.Biquad)]
    public void Low_pass_lets_71_percent_through_at_its_cutoff(LowPassType type)
    {
        var chain = new FilterChain(new FilterSettings { Rate = 8000, LowPass1 = type, LowPass1Hz = 100 });
        Assert.Equal(Math.Sqrt(0.5), chain.Gain(100), 0.04); // the simple digital formula is not perfectly exact
        Assert.Equal(1, chain.Gain(1), 0.01);
        Assert.True(chain.Gain(1000) < 0.12);
    }

    [Fact]
    public void Calculated_gain_and_delay_match_a_filtered_sine_wave()
    {
        var chain = new FilterChain(new FilterSettings
        {
            Rate = 4000, LowPass1 = LowPassType.Pt1, LowPass1Hz = 150, LowPass2 = LowPassType.Biquad, LowPass2Hz = 250,
            NotchHz = 180, NotchQ = 3, MotorHz = 220, RpmHarmonics = 3, RpmWeights = [1, 0.3, 0.8],
        });
        const double hz = 60;
        double[] output = chain.Run([.. Enumerable.Range(0, 8000).Select(i => Sine(i / 4000.0, hz))]);
        Assert.Equal(chain.Gain(hz), output[4000..].Max(), 0.005);
        // First-order low-pass: the delay of very slow signals is 1 / (2 pi f)
        var simple = new FilterChain(new FilterSettings { Rate = 8000, LowPass1 = LowPassType.Pt1, LowPass1Hz = 100 });
        Assert.Equal(1000 / (2 * Math.PI * 100), simple.Delay(1) * 1000, 0.05);
        Assert.Equal(-45, simple.Phase([1, 10, 50, 100])[3], 2.0);
    }

    [Fact]
    public void Notches_remove_the_motor_frequency()
    {
        var chain = new FilterChain(new FilterSettings { Rate = 8000, MotorHz = 200, RpmHarmonics = 2, RpmWeights = [1, 1, 1] });
        Assert.Equal(0, chain.Gain(200), 0.001);
        Assert.Equal(0, chain.Gain(400), 0.001);
        Assert.True(chain.Gain(1000) > 0.95);
    }

    [Fact]
    public void Simulated_quad_follows_the_stick_and_D_reduces_overshoot()
    {
        var quad = new QuadModel(60, 0.03);
        double Overshoot(double d) => PidSimulator.Run(quad, new PidGains(45, 80, d, 0), 300, 0, 200).Gyro.Max() / 300 - 1;
        Assert.True(Overshoot(40) < Overshoot(10));
        double[] gyro = PidSimulator.Run(quad, new PidGains(45, 80, 40, 0), 300, 0, 200, 2).Gyro;
        Assert.Equal(300, gyro[^1], 15.0);
    }

    [Fact]
    public void I_removes_the_error_of_a_steady_push()
    {
        var quad = new QuadModel(60, 0.03);
        Assert.True(Math.Abs(PidSimulator.Run(quad, new PidGains(45, 120, 40, 0), 0, 2000, 200, 3).Gyro[^1]) < 2);
        Assert.True(Math.Abs(PidSimulator.Run(quad, new PidGains(45, 0, 40, 0), 0, 2000, 200, 3).Gyro[^1]) > 10);
    }

    [Fact]
    public void Sliders_keep_the_balance_and_write_commands()
    {
        var log = new LogSettings();
        foreach ((string key, string value) in new[] { ("rollPID", "45,80,40"), ("pitchPID", "47,84,46"), ("d_min", "30,34,0"), ("ff_weight", "120,125,120"), ("simplified_pids_mode", "2") })
            log.Set(key, value);
        IReadOnlyList<AxisPid> pids = PidSliders.FromLog(log);
        Assert.Equal(2, pids.Count); // yaw is not in this log and is not invented
        Assert.Equal(new AxisPid(Axis.Roll, 50, 88, 53, 40, 132), PidSliders.Apply(pids[0], new PidFactors(Master: 1.1, D: 1.2)));
        string commands = PidSliders.ToCommands([pids[0]], log);
        Assert.Equal("set simplified_pids_mode = OFF\nset p_roll = 45\nset i_roll = 80\nset d_roll = 40\nset d_min_roll = 30\nset f_roll = 120\nsave\n", commands);
    }

    [Theory]
    [InlineData("330,350,430", "2262", 2262, 22.62, 6)]
    [InlineData("32,35,43", "163", 163, 16.3, 4)]
    public void Battery_uses_the_unit_of_the_log(string limits, string reference, double raw, double volts, int cells)
    {
        FlightLog log = TestLogs.Make(1000, 1, new() { ["vbatLatest"] = _ => raw }, ("vbatcellvoltage", limits), ("vbatref", reference));
        Assert.Equal(volts, Signals.BatteryVolts(log)![0], 0.01);
        double lowest = limits.StartsWith("33") ? 3.3 : 3.2;
        Assert.Equal((volts / cells - lowest) / (4.2 - lowest) * 100, Signals.BatteryPercent(log)![0], 0.1);
    }

    [Fact]
    public void Motor_speed_uses_the_number_of_magnets()
    {
        FlightLog log = TestLogs.Make(1000, 1, new() { ["eRPM[0]"] = _ => 1400 }, ("motor_poles", "14"));
        Assert.Equal(1400 * 100 / 7.0 / 60, Signals.MotorHz(log, 0)![0], 0.01); // 20000 rpm
        Assert.Null(Signals.MotorHz(TestLogs.Make(1000, 1, new() { ["eRPM[0]"] = _ => 1400 }), 0));
    }

    [Fact]
    public void Bandwidth_of_a_known_system_is_found()
    {
        // The demo quad: 14 Hz, damping 0.8. Textbook: -3 dB at f * sqrt(1-2z^2+sqrt((1-2z^2)^2+1)), then a 150 Hz filter
        const double z = 0.8;
        double exact = 14 * Math.Sqrt(1 - 2 * z * z + Math.Sqrt(Math.Pow(1 - 2 * z * z, 2) + 1));
        FrequencyResponse response = StepResponse.Calculate(TestLogs.Demo[0], Axis.Roll, cancel: TestContext.Current.CancellationToken).Frequencies!;
        Assert.Equal(exact, response.Bandwidth!.Value, 1.5);
        Assert.True(response.ErrorPeak!.Value.Value > 1);
    }

    [Fact]
    public void Stick_speed_limits_choose_the_windows()
    {
        StepResponseResult all = StepResponse.Calculate(TestLogs.Demo[0], Axis.Roll, cancel: TestContext.Current.CancellationToken);
        StepResponseResult fast = StepResponse.Calculate(TestLogs.Demo[0], Axis.Roll, null, TestContext.Current.CancellationToken, new StepOptions(400));
        StepResponseResult slow = StepResponse.Calculate(TestLogs.Demo[0], Axis.Roll, null, TestContext.Current.CancellationToken, new StepOptions(40, 400));
        Assert.Equal(all.WindowsUsed, fast.WindowsUsed + slow.WindowsUsed);
    }
}
