using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Try out filters without flying: how much noise do they remove, and how much delay do they cost?</summary>
public sealed class FilterTool(AppSettings settings) : ToolViewModel("filters", settings,
    new ChoiceOption("lpf1_type", "Off", Types), new NumberOption("lpf1_hz", 250, 20, 1000, 5, "Hz"),
    new ChoiceOption("lpf2_type", "Pt1", Types), new NumberOption("lpf2_hz", 500, 20, 1000, 5, "Hz"),
    new NumberOption("rpm_harmonics", 0, 0, 3, 1), new NumberOption("motor_hz", 200, 50, 600, 5, "Hz"), new NumberOption("rpm_q", 5, 1, 20, 0.5),
    new NumberOption("notch_hz", 0, 0, 1000, 5, "Hz"), new NumberOption("notch_q", 5, 0.5, 20, 0.5))
{
    private static readonly string[] Types = Enum.GetNames<LowPassType>();

    private double Number(int option) => ((NumberOption)Options[option]).Value;

    /// <summary>Starts with the filters of the flight.</summary>
    protected override void OnMainFlightChanged(FlightLog log)
    {
        FilterSettings f = FilterSettings.FromLog(log.Settings);
        ((ChoiceOption)Options[0]).Saved = (f.LowPass1Hz > 0 ? f.LowPass1 : LowPassType.Off).ToString();
        ((ChoiceOption)Options[2]).Saved = (f.LowPass2Hz > 0 ? f.LowPass2 : LowPassType.Off).ToString();
        void Set(int option, double value) => ((NumberOption)Options[option]).Value = value;
        if (f.LowPass1Hz > 0)
            Set(1, f.LowPass1Hz);
        if (f.LowPass2Hz > 0)
            Set(3, f.LowPass2Hz);
        Set(4, f.RpmHarmonics);
        float[][] motors = [.. Enumerable.Range(0, 4).Select(i => Signals.MotorHz(log, i)).OfType<float[]>()];
        if (motors.Length > 0)
            Set(5, Math.Clamp(Math.Round(motors.Average(motor => motor.Average())), 50, 600));
        Set(6, f.RpmQ);
        Set(7, 0);
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        ToolInput flight = flights[0];
        FilterSettings fromLog = FilterSettings.FromLog(flight.Log.Settings) with { MotorHz = Number(5) };
        FilterSettings mine = fromLog with
        {
            LowPass1 = Enum.Parse<LowPassType>(((ChoiceOption)Options[0]).Value), LowPass1Hz = Number(1),
            LowPass2 = Enum.Parse<LowPassType>(((ChoiceOption)Options[2]).Value), LowPass2Hz = Number(3),
            RpmHarmonics = (int)Number(4), RpmQ = Number(6), NotchHz = Number(7), NotchQ = Number(8),
        };
        (string Name, string Color, bool Dashed, FilterChain Chain)[] chains =
        [
            (L["filter_from_log"], ChartColors.Grey, false, new FilterChain(fromLog)), (L["filter_mine"], ChartColors.Blue, false, new FilterChain(mine)),
        ];

        double highest = Math.Min(1000, fromLog.Rate / 2);
        double[] hz = [.. Enumerable.Range(1, 1000).Select(i => i * highest / 1000)];
        PlotModel Chart(string title, string unit, Func<FilterChain, double[]> calculate) =>
            new(title, "Hz", unit) { Lines = [.. chains.Select(c => new PlotLine(c.Name, c.Color, hz, calculate(c.Chain)))], XRange = (0, highest) };

        // A jump from 0 to 1, as the filter would see it.
        double[] jump = [.. Enumerable.Range(0, (int)(fromLog.Rate * 0.03)).Select(i => i < fromLog.Rate * 0.005 ? 0.0 : 1.0)];
        double[] ms = [.. Enumerable.Range(0, jump.Length).Select(i => i / fromLog.Rate * 1000 - 5)];

        var plots = new List<PlotModel>
        {
            Chart(L["filter_gain"], "dB", chain => [.. hz.Select(f => Math.Max(-60, Spectrum.ToDecibel(chain.Gain(f))))]) with { YRange = (-60, 5) },
            Chart(L["filter_delay"], "ms", chain => [.. hz.Select(f => Math.Clamp(chain.Delay(f) * 1000, -5, 20))]) with { XRange = (0, Math.Min(highest, 300)) },
            Chart(L["filter_phase"], "°", chain => chain.Phase(hz)) with { XRange = (0, Math.Min(highest, 300)) },
            new(L["filter_step"], "ms", "") { Lines = [.. chains.Select(c => new PlotLine(c.Name, c.Color, ms, c.Chain.Run(jump)))] },
        };
        // The recorded, unfiltered gyro of this flight, as if it had been flown with the new filters.
        foreach (Axis axis in Axes.Take(2))
        {
            SignalData data = Signals.Read(flight.Log, Signal.GyroUnfiltered, axis);
            var empty = new PlotModel($"{Name(axis)} · {L["filter_prediction"]}", "Hz", "dB");
            if (data.Values is null || Noise.CalculateSpectrum(flight.Log, data.Values, flight.Range, cancel) is not { } spectrum)
            {
                plots.Add(empty with { Message = data.Values is null ? Missing(data.Missing) : L["noise_too_short"] });
                continue;
            }
            plots.Add(empty with
            {
                Lines =
                [
                    new PlotLine(L["choice_GyroUnfiltered"], ChartColors.Orange, spectrum.Frequency, spectrum.Decibel),
                    .. chains.Select(c => new PlotLine(c.Name, c.Color, spectrum.Frequency,
                        [.. spectrum.Frequency.Zip(spectrum.Amplitude, (f, a) => Spectrum.ToDecibel(a * c.Chain.Gain(f)))])),
                ],
            });
        }

        TableRow Row(string name, string color, FilterChain chain) => new(
            [name, ToolTexts.Number(chain.Delay(10) * 1000, "0.00", "ms"), ToolTexts.Number(chain.Delay(50) * 1000, "0.00", "ms"),
             .. new[] { 100.0, 200, 400 }.Select(f => ToolTexts.Number(chain.Gain(f) * 100, "0", "%"))], color);
        return new ToolResult
        {
            Plots = plots, Notes = [L["filter_note"]],
            Table = new Table(["", L.Format("filter_delay_at", 10), L.Format("filter_delay_at", 50), .. new[] { 100, 200, 400 }.Select(f => L.Format("filter_left_at", f))],
                [.. chains.Select(c => Row(c.Name, c.Color, c.Chain))]),
        };
    }
}

/// <summary>A simulated quad to learn what P, I, D and F do.</summary>
public sealed class PidTool(AppSettings settings) : ToolViewModel("pid", settings,
    new ChoiceOption("quad", "quad5", "quad3", "quad5", "quad7"),
    new NumberOption("p", 45, 0, 200, 1), new NumberOption("i", 80, 0, 200, 1), new NumberOption("d", 40, 0, 200, 1), new NumberOption("f", 0, 0, 300, 5),
    new NumberOption("filter_hz", 150, 40, 500, 10, "Hz"), new NumberOption("stick_jump", 300, 0, 800, 50, "deg/s"), new NumberOption("push", 0, 0, 10000, 500, "deg/s²"))
{
    /// <summary>Takes over the roll PIDs of the flight.</summary>
    protected override void OnMainFlightChanged(FlightLog log)
    {
        if (PidSliders.FromLog(log.Settings).FirstOrDefault(pid => pid.Axis == Axis.Roll) is not { } roll)
            return;
        double[] values = [roll.P, roll.I, roll.D];
        for (int i = 0; i < 3; i++)
            ((NumberOption)Options[i + 1]).Value = Math.Clamp(values[i], 0, 200);
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        double N(int option) => ((NumberOption)Options[option]).Value;
        // Rough example values: small quads turn more easily and have faster motors.
        QuadModel quad = ((ChoiceOption)Options[0]).Value switch { "quad3" => new(90, 0.02), "quad7" => new(35, 0.05), _ => new(60, 0.03) };
        var gains = new PidGains(N(1), N(2), N(3), N(4));
        SimulationResult s = PidSimulator.Run(quad, gains, N(6), N(7), N(5));
        double[] ms = [.. s.Time.Select(t => t * 1000)];
        double top = s.Gyro.Max(), target = N(6);
        return new ToolResult
        {
            Columns = 1,
            Plots =
            [
                new PlotModel(L["pid_movement"], "ms", "deg/s")
                {
                    Lines = [new(L["series_setpoint"], ChartColors.Orange, ms, s.Setpoint), new(L["series_gyro"], ChartColors.Blue, ms, s.Gyro)],
                },
                new PlotModel(L["pid_terms"], "ms", "")
                {
                    Lines = [new("P", ChartColors.Blue, ms, s.P), new("I", ChartColors.Orange, ms, s.I), new("D", ChartColors.Aqua, ms, s.D), new("F", ChartColors.Yellow, ms, s.F)],
                },
            ],
            Table = new Table([L["step_overshoot"], L["pid_largest_error"], L["pid_last_error"]],
                [new TableRow([target > 0 ? Number(Math.Max(0, top / target - 1) * 100, "0", "%") : "–",
                    Number(s.Setpoint.Zip(s.Gyro, (a, b) => Math.Abs(a - b)).Max(), "0", "deg/s"), Number(Math.Abs(s.Setpoint[^1] - s.Gyro[^1]), "0.0", "deg/s")])]),
            Notes = [L["pid_note"]],
        };
    }
}

/// <summary>Changes all PIDs together and writes the commands for Betaflight.</summary>
public sealed class SlidersTool(AppSettings settings) : ToolViewModel("sliders", settings,
    Factor("master"), Factor("pi_gain"), Factor("i_gain"), Factor("d_gain"), Factor("f_gain"), Factor("pitch_gain"))
{
    private static NumberOption Factor(string key) => new(key, 1, 0.5, 1.5, 0.05, "×");

    /// <summary>The factors belong to the PIDs of one flight, so another flight starts at 1 again.</summary>
    protected override void OnMainFlightChanged(FlightLog log)
    {
        foreach (ToolOption option in Options)
            option.Reset();
    }

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        LogSettings log = flights[0].Log.Settings;
        IReadOnlyList<AxisPid> before = PidSliders.FromLog(log);
        if (before.Count == 0)
            return new ToolResult { Notes = [Missing("rollPID, pitchPID, yawPID")] };
        double[] f = [.. Options.Select(option => ((NumberOption)option).Value)];
        AxisPid[] after = [.. before.Select(pid => PidSliders.Apply(pid, new PidFactors(f[0], f[1], f[2], f[3], f[4], f[5])))];
        static string Pair(double? old, double? now) => old is null ? "–" : old == now ? Number(old, "0") : $"{Number(old, "0")} → {Number(now, "0")}";
        return new ToolResult
        {
            Table = new Table([L["info_axis"], "P", "I", "D", log.Get("d_max") is not null && log.Get("d_min") is null ? "D max" : "D min", "F"],
                [.. before.Zip(after, (b, a) => new TableRow([Name(b.Axis), Pair(b.P, a.P), Pair(b.I, a.I), Pair(b.D, a.D), Pair(b.D2, a.D2), Pair(b.F, a.F)], null, a != b))]),
            Commands = PidSliders.ToCommands(after, log),
            CanCopy = !flights[0].Log.IsSynthetic,
            Notes = [L["sliders_note"], L["hints_motor_temperature"]],
        };
    }
}
