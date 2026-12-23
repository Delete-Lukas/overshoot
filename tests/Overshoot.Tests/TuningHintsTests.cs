using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public class TuningHintsTests
{
    private static StepResponseResult Step(Axis axis, double overshoot = 0.1, double delay = 0.015, double final = 1, int windows = 60) => new()
    {
        Axis = axis, Status = AnalysisStatus.Ok, Overshoot = overshoot, Delay = delay, RiseTime = 0.02, FinalValue = final,
        WindowsUsed = windows, Explained = 0.98, Sections = 8, Average = [0, 1], Low = [0, 0.95], High = [0, 1.05], Time = [0, 1],
    };

    private static Spectrum Flat(double amplitude, double peakAt = 0, double peak = 0)
    {
        double[] frequency = [.. Enumerable.Range(0, 251).Select(i => i * 2.0)];
        return new Spectrum(frequency, [.. frequency.Select(f => f == peakAt && peak > 0 ? peak : amplitude)], 100);
    }

    private static FlightAnalysis Flight(StepResponseResult roll, AxisNoise? noise = null, double? motorLimit = 0, params (string, string)[] settings)
    {
        AxisNoise normal = new(null, Flat(0.3), Flat(0.6));
        return new FlightAnalysis
        {
            Log = TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 }, [("rollPID", "45,80,35"), .. settings]),
            Steps = [roll, Step(Axis.Pitch), Step(Axis.Yaw)],
            Noise = [noise ?? normal, normal, normal],
            MotorLimitShare = motorLimit,
        };
    }

    [Fact]
    public void Much_overshoot_and_little_noise_suggests_a_bit_more_D()
    {
        Hint hint = TuningHints.Find(Flight(Step(Axis.Roll, overshoot: 0.35)))[0];
        Assert.Equal(HintCode.OvershootRaiseD, hint.Code);
        Assert.Equal(Confidence.High, hint.Confidence);
        Assert.Equal([0.35, 0.2, 60, 35, 38], hint.Values);
    }

    [Fact]
    public void Much_overshoot_with_a_noisy_D_term_suggests_a_bit_less_P()
    {
        Hint hint = TuningHints.Find(Flight(Step(Axis.Roll, overshoot: 0.35), new AxisNoise(null, Flat(0.3), Flat(5))))[0];
        Assert.Equal(HintCode.OvershootLowerP, hint.Code);
        Assert.Equal([45, 42], hint.Values[3..]);
    }

    [Fact]
    public void Few_windows_lower_the_confidence() =>
        Assert.Equal(Confidence.Low, TuningHints.Find(Flight(Step(Axis.Roll, overshoot: 0.35, windows: 8)))[0].Confidence);

    [Fact]
    public void Slow_response_suggests_a_bit_more_P() =>
        Assert.Equal(HintCode.SlowRaiseP, TuningHints.Find(Flight(Step(Axis.Roll, overshoot: 0.01, delay: 0.04)))[0].Code);

    [Fact]
    public void Rpm_filter_is_only_suggested_if_the_log_says_that_it_is_off()
    {
        var noisy = new AxisNoise(Flat(0.3, peakAt: 200, peak: 9), Flat(0.3), Flat(0.6));
        Assert.Contains(TuningHints.Find(Flight(Step(Axis.Roll), noisy, 0, ("rpm_filter_harmonics", "0"))), h => h.Code == HintCode.RpmFilterOff);
        Assert.DoesNotContain(TuningHints.Find(Flight(Step(Axis.Roll), noisy, 0, ("rpm_filter_harmonics", "3"))), h => h.Code == HintCode.RpmFilterOff);
        Assert.DoesNotContain(TuningHints.Find(Flight(Step(Axis.Roll), noisy)), h => h.Code == HintCode.RpmFilterOff);
    }

    [Fact]
    public void Motor_limit_comes_first() =>
        Assert.Equal(HintCode.MotorsAtLimit, TuningHints.Find(Flight(Step(Axis.Roll, overshoot: 0.35), motorLimit: 0.1))[0].Code);

    [Fact]
    public void Too_little_data_is_said_and_gives_no_suggestion()
    {
        var none = new StepResponseResult { Axis = Axis.Roll, Status = AnalysisStatus.NotEnoughData, WindowsUsed = 2, WindowsQuiet = 50 };
        IReadOnlyList<Hint> hints = TuningHints.Find(Flight(none));
        Hint hint = Assert.Single(hints, h => h.Axis == Axis.Roll);
        Assert.Equal(HintCode.NotEnoughData, hint.Code);
        Assert.Null(hint.Confidence);
    }

    [Fact]
    public void Unknown_PIDs_are_never_invented()
    {
        FlightAnalysis flight = Flight(Step(Axis.Roll));
        var unknown = new FlightAnalysis
        {
            Log = TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 }), Noise = flight.Noise,
            Steps = [Step(Axis.Roll, overshoot: 0.4), flight.Steps[1], flight.Steps[2]],
        };
        Assert.Equal(["?", "?"], TuningHints.Find(unknown)[0].Values[3..]);
    }

    [Fact]
    public void Demo_flights_get_fitting_hints()
    {
        IReadOnlyList<Hint> bouncy = TuningHints.Find(FlightAnalysis.Calculate(TestLogs.Demo[1], cancel: TestContext.Current.CancellationToken));
        Assert.Contains(bouncy, h => h.Axis == Axis.Roll && h.Code is HintCode.OvershootLowerP or HintCode.OvershootRaiseD);
        IReadOnlyList<Hint> good = TuningHints.Find(FlightAnalysis.Calculate(TestLogs.Demo[0], cancel: TestContext.Current.CancellationToken));
        Assert.DoesNotContain(good, h => h.Code is HintCode.OvershootLowerP or HintCode.OvershootRaiseD);
    }

    [Fact]
    public void Settings_comparison_shows_only_differences_with_PIDs_first()
    {
        var a = new LogSettings();
        var b = new LogSettings();
        foreach ((string key, string first, string? second) in new[] { ("vbatref", "1", "2"), ("looptime", "125", "125"), ("rollPID", "45,80,35", "42,80,35"), ("gyro_lpf1_static_hz", "150", null) })
        {
            a.Set(key, first);
            if (second is not null)
                b.Set(key, second);
        }
        Assert.Equal(
            [new("rollPID", "45,80,35", "42,80,35"), new("gyro_lpf1_static_hz", "150", null), new("vbatref", "1", "2")],
            SettingDifference.Find(a, b));
    }
}
