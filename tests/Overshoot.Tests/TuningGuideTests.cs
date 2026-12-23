using Overshoot.Core.Analysis;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public class TuningGuideTests
{
    private static readonly (string, string)[] Pids = [("rollPID", "45,80,40"), ("pitchPID", "47,84,46"), ("yawPID", "45,80,0"), ("d_min", "30,34,0"), ("simplified_pids_mode", "2")];

    private static StepResponseResult Step(Axis axis, double overshoot = 0.1, double delay = 0.015, int windows = 60, AnalysisStatus status = AnalysisStatus.Ok) => new()
    {
        Axis = axis, Status = status, Overshoot = overshoot, Delay = delay, RiseTime = 0.02, FinalValue = 1,
        WindowsUsed = windows, Explained = 0.98, Sections = 8, Average = [0, 1], Low = [0, 0.95], High = [0, 1.05], Time = [0, 1],
    };

    private static Spectrum Flat(double amplitude)
    {
        double[] frequency = [.. Enumerable.Range(0, 251).Select(i => i * 2.0)];
        return new Spectrum(frequency, [.. frequency.Select(_ => amplitude)], 100);
    }

    private static FlightAnalysis Flight(StepResponseResult roll, double noise = 0.3, double motorLimit = 0, params (string, string)[] settings)
    {
        AxisNoise all = new(null, Flat(noise), Flat(0.6));
        return new FlightAnalysis
        {
            Log = TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 }, settings),
            Steps = [roll, Step(Axis.Pitch), Step(Axis.Yaw)], Noise = [all, all, all], MotorLimitShare = motorLimit,
        };
    }

    private static NextStep Next(FlightAnalysis flight, MotorHeat heat = MotorHeat.Fine, FlightAnalysis? before = null) =>
        TuningGuide.Next(flight, TuningHints.Find(flight), heat, before, before is null ? null : FlightComparison.Create(before, flight));

    // ---------- the next step ----------

    [Fact]
    public void More_D_changes_both_D_values_and_can_be_undone()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.35), settings: Pids));
        Assert.Equal(StepKind.ChangeSetting, next.Kind);
        Assert.Equal("set simplified_pids_mode = OFF\nset d_roll = 43\nset d_min_roll = 32\nsave\n", next.Change!.Commands);
        Assert.Equal("set d_roll = 40\nset d_min_roll = 30\nset simplified_pids_mode = RPY\nsave\n", next.Change.Undo);
    }

    [Fact]
    public void Commands_change_only_the_axis_of_the_hint()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.01, delay: 0.04), settings: [("rollPID", "45,80,40"), ("pitchPID", "47,84,46")]));
        Assert.Equal(HintCode.SlowRaiseP, next.Reason!.Code);
        Assert.Equal("set p_roll = 48\nsave\n", next.Change!.Commands);
        Assert.Equal("set p_roll = 45\nsave\n", next.Change.Undo);
    }

    [Fact]
    public void Steps_that_heat_the_motors_need_an_answer_about_the_motors_first()
    {
        FlightAnalysis flight = Flight(Step(Axis.Roll, overshoot: 0.35), settings: Pids);
        Assert.True(Next(flight, MotorHeat.Unknown).NeedsHeatCheck);
        Assert.False(Next(flight, MotorHeat.Fine).NeedsHeatCheck);
    }

    [Fact]
    public void Hot_motors_come_before_everything_and_never_get_more_D()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.35), settings: Pids), MotorHeat.Hot);
        Assert.Equal(StepKind.CoolMotors, next.Kind);
        Assert.Equal("set simplified_pids_mode = OFF\nset d_roll = 36\nset d_min_roll = 27\nset d_pitch = 41\nset d_min_pitch = 31\nsave\n", next.Change!.Commands);
        Assert.Contains(next.Later, hint => hint.Code == HintCode.OvershootRaiseD);
    }

    [Fact]
    public void An_uncertain_result_is_no_reason_to_change_a_setting()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.35, windows: 8), settings: Pids));
        Assert.Equal(StepKind.RecordAgain, next.Kind);
        Assert.Null(next.Change);
    }

    [Fact]
    public void Without_PIDs_in_the_log_there_are_no_commands()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.35)));
        Assert.Equal(StepKind.ChangeSetting, next.Kind);
        Assert.Null(next.Change);
        Assert.Null(Next(Flight(Step(Axis.Roll)), MotorHeat.Hot).Change);
    }

    [Fact]
    public void Vibration_means_checking_the_quad_before_the_PIDs()
    {
        NextStep next = Next(Flight(Step(Axis.Roll, overshoot: 0.35), noise: 2, settings: Pids));
        Assert.Equal(StepKind.CheckQuad, next.Kind);
        Assert.Null(next.Change);
    }

    [Fact]
    public void A_good_flight_is_left_alone() => Assert.Equal(StepKind.Done, Next(Flight(Step(Axis.Roll), settings: Pids)).Kind);

    [Fact]
    public void Missing_data_asks_for_another_recording() =>
        Assert.Equal(StepKind.RecordAgain, Next(Flight(Step(Axis.Roll, windows: 2, status: AnalysisStatus.NotEnoughData), settings: Pids)).Kind);

    [Fact]
    public void An_uncertain_remark_about_yaw_is_not_worth_another_test_flight()
    {
        FlightAnalysis good = Flight(Step(Axis.Roll), settings: Pids);
        FlightAnalysis flight = new() { Log = good.Log, Noise = good.Noise, MotorLimitShare = 0, Steps = [good.Steps[0], good.Steps[1], Step(Axis.Yaw, overshoot: 0.35, windows: 8)] };
        NextStep next = Next(flight);
        Assert.Equal(StepKind.Done, next.Kind);
        Assert.Single(next.Later);
    }

    [Fact]
    public void Missing_fields_are_given_as_the_reason() =>
        Assert.Equal(HintCode.MissingField, Next(Flight(Step(Axis.Roll, status: AnalysisStatus.MissingField), settings: Pids)).Reason!.Code);

    [Theory]
    [InlineData("0", "set p_roll = 42\nsave\n", "set p_roll = 45\nsave\n")]
    [InlineData("1", "set simplified_pids_mode = OFF\nset p_roll = 42\nsave\n", "set p_roll = 45\nset simplified_pids_mode = RP\nsave\n")]
    [InlineData("9", "set simplified_pids_mode = OFF\nset p_roll = 42\nsave\n", "set p_roll = 45\nsave\n")]
    public void Slider_mode_is_restored_only_if_it_is_known(string mode, string commands, string undo)
    {
        var log = new LogSettings();
        log.Set("rollPID", "45,80,40");
        log.Set("simplified_pids_mode", mode);
        Assert.Equal(new PidChange(commands, undo), PidChange.Create(log, pid => pid with { P = 42 }));
        Assert.Null(PidChange.Create(log, pid => pid));
    }

    // ---------- did it help? ----------

    [Fact]
    public void Less_overshoot_is_better()
    {
        FlightComparison result = FlightComparison.Create(Flight(Step(Axis.Roll, overshoot: 0.35), settings: Pids), Flight(Step(Axis.Roll, overshoot: 0.1), settings: [("rollPID", "42,80,40"), .. Pids[1..]]));
        Assert.Equal(Verdict.Better, result.Verdict);
        Assert.Equal("rollPID", Assert.Single(result.Settings).Key);
        Assert.Equal(1, result.SettingsChanged);
    }

    [Fact]
    public void Small_differences_count_as_same()
    {
        Assert.Equal(Verdict.Same, FlightComparison.Create(Flight(Step(Axis.Roll, overshoot: 0.10)), Flight(Step(Axis.Roll, overshoot: 0.13, delay: 0.016))).Verdict);
        // Both are nearly free of overshoot, so less is not better.
        Assert.Equal(Verdict.Same, FlightComparison.Create(Flight(Step(Axis.Roll, overshoot: 0.05)), Flight(Step(Axis.Roll, overshoot: -0.02))).Verdict);
    }

    [Fact]
    public void A_few_milliseconds_are_a_fair_price_for_less_overshoot() =>
        Assert.Equal(Verdict.Better, FlightComparison.Create(Flight(Step(Axis.Roll, overshoot: 0.35, delay: 0.014)), Flight(Step(Axis.Roll, overshoot: 0.1, delay: 0.02))).Verdict);

    [Fact]
    public void Better_and_worse_together_are_mixed() =>
        Assert.Equal(Verdict.Mixed, FlightComparison.Create(Flight(Step(Axis.Roll, overshoot: 0.35)), Flight(Step(Axis.Roll, overshoot: 0.1, delay: 0.03))).Verdict);

    [Fact]
    public void Too_little_data_gives_no_verdict()
    {
        FlightAnalysis little = new()
        {
            Log = TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 }), Noise = Flight(Step(Axis.Roll)).Noise,
            Steps = [Step(Axis.Roll, windows: 6), Step(Axis.Pitch, windows: 6), Step(Axis.Yaw)],
        };
        Assert.Equal(Verdict.Unclear, FlightComparison.Create(Flight(Step(Axis.Roll)), little).Verdict);
    }

    [Fact]
    public void A_worse_change_is_taken_back_with_the_values_of_the_flight_before()
    {
        FlightAnalysis before = Flight(Step(Axis.Roll, overshoot: 0.1), settings: Pids);
        FlightAnalysis after = Flight(Step(Axis.Roll, overshoot: 0.35), settings: [("rollPID", "55,80,40"), .. Pids[1..^1], ("simplified_pids_mode", "0")]);
        NextStep next = Next(after, before: before);
        Assert.Equal(StepKind.GoBack, next.Kind);
        Assert.Equal("set p_roll = 45\nsave\n", next.Change!.Commands);
    }

    [Fact]
    public void Worse_without_a_changed_setting_does_not_say_go_back() =>
        Assert.NotEqual(StepKind.GoBack, Next(Flight(Step(Axis.Roll, overshoot: 0.35), settings: Pids), before: Flight(Step(Axis.Roll), settings: Pids)).Kind);

    [Fact]
    public void Several_changed_settings_are_counted_but_D_min_belongs_to_D()
    {
        FlightAnalysis before = Flight(Step(Axis.Roll), settings: Pids);
        FlightAnalysis dOnly = Flight(Step(Axis.Roll), settings: [("rollPID", "45,80,43"), Pids[1], Pids[2], ("d_min", "32,34,0"), ("simplified_pids_mode", "0")]);
        Assert.Equal(1, FlightComparison.Create(before, dOnly).SettingsChanged);
        FlightAnalysis more = Flight(Step(Axis.Roll), settings: [("rollPID", "45,80,43"), .. Pids[1..], ("gyro_lpf1_static_hz", "200")]);
        FlightComparison two = FlightComparison.Create(before, more);
        Assert.Equal(2, two.SettingsChanged);
        Assert.False(two.OnlyPidsChanged);
    }

    // ---------- is the log good enough? ----------

    [Fact]
    public void Demo_log_is_good_enough()
    {
        IReadOnlyList<LogCheckResult> checks = LogCheck.Run(FlightAnalysis.Calculate(TestLogs.Demo[0], cancel: TestContext.Current.CancellationToken));
        Assert.Equal(6, checks.Count);
        Assert.All(checks, check => Assert.Equal(CheckState.Good, check.State));
    }

    [Fact]
    public void Short_slow_and_empty_logs_are_reported()
    {
        FlightLog log = TestLogs.Make(250, 5, new() { ["gyroADC[0]"] = t => Math.Sin(t), ["setpoint[3]"] = _ => 300 });
        Dictionary<CheckCode, CheckState> checks = LogCheck.Run(FlightAnalysis.Calculate(log, cancel: TestContext.Current.CancellationToken)).ToDictionary(c => c.Code, c => c.State);
        Assert.Equal(CheckState.Problem, checks[CheckCode.RecordingRate]);
        Assert.Equal(CheckState.Problem, checks[CheckCode.Duration]);
        Assert.Equal(CheckState.Problem, checks[CheckCode.Settings]);
        Assert.Equal(CheckState.CouldBeBetter, checks[CheckCode.ThrottleRange]);
        Assert.Equal(CheckState.CouldBeBetter, checks[CheckCode.UnfilteredGyro]);
        Assert.False(checks.ContainsKey(CheckCode.StickMovement)); // no setpoint, so nobody knows
    }
}
