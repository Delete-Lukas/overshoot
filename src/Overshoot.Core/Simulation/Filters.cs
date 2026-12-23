using System.Numerics;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Simulation;

/// <summary>Low-pass filters let slow movements through and remove fast vibrations.</summary>
public enum LowPassType { Off, Pt1, Pt2, Pt3, Biquad }

/// <summary>
/// One digital filter as a formula: y[n] = b0 x[n] + b1 x[n-1] + b2 x[n-2] - a1 y[n-1] - a2 y[n-2].
/// The coefficients follow from standard textbook formulas.
/// </summary>
/// <param name="Weight">1 = full effect, 0 = none. Betaflight uses this for the harmonics of the RPM filter.</param>
public readonly record struct FilterStage(double B0, double B1, double B2, double A1, double A2, double Weight = 1)
{
    /// <summary>The simplest low-pass: every step moves a fixed share towards the new value.</summary>
    public static FilterStage FirstOrder(double cutoffHz, double rate)
    {
        double omega = 2 * Math.PI * cutoffHz / rate;
        double share = omega / (omega + 1);
        return new(share, 0, 0, share - 1, 0);
    }

    public static FilterStage BiquadLowPass(double cutoffHz, double rate)
    {
        double omega = 2 * Math.PI * cutoffHz / rate;
        double cos = Math.Cos(omega), alpha = Math.Sin(omega) / Math.Sqrt(2), a0 = 1 + alpha;
        return new((1 - cos) / 2 / a0, (1 - cos) / a0, (1 - cos) / 2 / a0, -2 * cos / a0, (1 - alpha) / a0);
    }

    /// <summary>Removes one frequency. A higher q makes the notch narrower.</summary>
    public static FilterStage Notch(double centerHz, double q, double rate, double weight = 1)
    {
        double omega = 2 * Math.PI * centerHz / rate;
        double cos = Math.Cos(omega), alpha = Math.Sin(omega) / 2 / q, a0 = 1 + alpha;
        return new(1 / a0, -2 * cos / a0, 1 / a0, -2 * cos / a0, (1 - alpha) / a0, weight);
    }

    /// <summary>What the filter does with a sine wave: the size is the strength, the angle is the shift.</summary>
    public Complex Response(double hz, double rate)
    {
        Complex z = Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / rate);
        Complex full = (B0 + z * (B1 + z * B2)) / (1 + z * (A1 + z * A2));
        return Weight * full + (1 - Weight);
    }
}

/// <summary>What the user (or the log) chooses for one chain of filters. Frequencies of 0 switch a filter off.</summary>
public sealed record FilterSettings
{
    /// <summary>How often per second the filters run.</summary>
    public required double Rate { get; init; }
    public LowPassType LowPass1 { get; init; }
    public double LowPass1Hz { get; init; }
    public LowPassType LowPass2 { get; init; }
    public double LowPass2Hz { get; init; }
    public double NotchHz { get; init; }
    public double NotchQ { get; init; } = 5;

    /// <summary>Speed of the motors in turns per second.</summary>
    public double MotorHz { get; init; }
    public int RpmHarmonics { get; init; }
    public double RpmQ { get; init; } = 5;
    public double RpmMinHz { get; init; } = 100;

    /// <summary>Strength for each harmonic from 0 to 1.</summary>
    public double[] RpmWeights { get; init; } = [1, 1, 1];

    /// <summary>Reads the gyro filters from a log. Dynamic low-passes are used with their lowest frequency, where the delay is largest.</summary>
    public static FilterSettings FromLog(LogSettings log)
    {
        double loop = (log.GetNumber("looptime") ?? 125) * (log.GetNumber("pid_process_denom") ?? 1);
        return new FilterSettings
        {
            Rate = loop > 0 ? 1e6 / loop : 8000,
            LowPass1 = TypeOf(log, "gyro_lpf1_type", "gyro_lowpass_type"),
            LowPass1Hz = FirstPositive(log, "gyro_lpf1_dyn_hz", "gyro_lpf1_static_hz", "gyro_lowpass_dyn_hz", "gyro_lowpass_hz"),
            LowPass2 = TypeOf(log, "gyro_lpf2_type", "gyro_lowpass2_type"),
            LowPass2Hz = FirstPositive(log, "gyro_lpf2_static_hz", "gyro_lowpass2_hz"),
            RpmHarmonics = (int)FirstPositive(log, "rpm_filter_harmonics", "gyro_rpm_notch_harmonics"),
            RpmQ = FirstPositive(log, "rpm_filter_q", "gyro_rpm_notch_q") is > 0 and var q ? q / 100 : 5,
            RpmMinHz = FirstPositive(log, "rpm_filter_min_hz", "gyro_rpm_notch_min") is > 0 and var min ? min : 100,
            RpmWeights = log.GetNumbers("rpm_filter_weights") is { Length: 3 } weights ? [.. weights.Select(w => w / 100)] : [1, 1, 1],
            MotorHz = 200,
        };
    }

    /// <summary>Reads the low-passes of the D-term, which run after the gyro filters.</summary>
    public static FilterSettings DTermFromLog(LogSettings log) => FromLog(log) with
    {
        LowPass1 = TypeOf(log, "dterm_lpf1_type", "dterm_filter_type", "dterm_lowpass_type"),
        LowPass1Hz = FirstPositive(log, "dterm_lpf1_dyn_hz", "dterm_lpf1_static_hz", "dterm_lowpass_dyn_hz", "dterm_lowpass_hz", "dterm_lpf_hz"),
        LowPass2 = TypeOf(log, "dterm_lpf2_type", "dterm_lowpass2_type", "dterm_filter2_type"),
        LowPass2Hz = FirstPositive(log, "dterm_lpf2_static_hz", "dterm_lowpass2_hz"),
        RpmHarmonics = 0,
        NotchHz = 0,
    };

    private static LowPassType TypeOf(LogSettings log, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (log.GetNumber(key) is { } number)
                return number switch { 1 => LowPassType.Biquad, 2 => LowPassType.Pt2, 3 => LowPassType.Pt3, _ => LowPassType.Pt1 };
        }
        return LowPassType.Pt1;
    }

    private static double FirstPositive(LogSettings log, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (log.GetNumbers(key) is [> 0 and var number, ..])
                return number;
        }
        return 0;
    }
}

/// <summary>Several filters one after the other.</summary>
public sealed class FilterChain
{
    private readonly FilterStage[] _stages;
    private readonly double _rate;

    public FilterChain(FilterSettings settings)
    {
        _rate = settings.Rate;
        var stages = new List<FilterStage>();
        // Betaflight runs one notch per motor and harmonic. All four motors are assumed to turn equally fast.
        for (int harmonic = 1; harmonic <= Math.Min(settings.RpmHarmonics, 3); harmonic++)
        {
            double hz = Math.Max(settings.MotorHz * harmonic, settings.RpmMinHz);
            if (settings.MotorHz > 0 && hz < _rate / 2 && settings.RpmQ > 0)
                stages.AddRange(Enumerable.Repeat(FilterStage.Notch(hz, settings.RpmQ, _rate, settings.RpmWeights[harmonic - 1]), 4));
        }
        if (settings.NotchHz > 0 && settings.NotchHz < _rate / 2 && settings.NotchQ > 0)
            stages.Add(FilterStage.Notch(settings.NotchHz, settings.NotchQ, _rate));
        AddLowPass(stages, settings.LowPass1, settings.LowPass1Hz);
        AddLowPass(stages, settings.LowPass2, settings.LowPass2Hz);
        _stages = [.. stages];
    }

    private void AddLowPass(List<FilterStage> stages, LowPassType type, double hz)
    {
        if (hz <= 0 || hz >= _rate / 2)
            return;
        // Several first-order filters in a row would be too strong, so each one gets a higher frequency.
        int order = type switch { LowPassType.Pt1 => 1, LowPassType.Pt2 => 2, LowPassType.Pt3 => 3, _ => 0 };
        if (order > 0)
            stages.AddRange(Enumerable.Repeat(FilterStage.FirstOrder(hz / Math.Sqrt(Math.Pow(2, 1.0 / order) - 1), _rate), order));
        else if (type == LowPassType.Biquad)
            stages.Add(FilterStage.BiquadLowPass(hz, _rate));
    }

    /// <summary>What is left of a sine wave: 1 = everything, 0 = nothing.</summary>
    public double Gain(double hz) => Response(hz).Magnitude;

    /// <summary>Delay of a sine wave's envelope in seconds (group delay).</summary>
    public double Delay(double hz)
    {
        const double step = 0.05;
        Complex ratio = Response(hz + step) / Response(Math.Max(0, hz - step));
        return -ratio.Phase / (2 * Math.PI * (hz >= step ? 2 * step : hz + step));
    }

    /// <summary>Shift in degrees, negative = later.</summary>
    public double[] Phase(double[] frequencies)
    {
        var result = new double[frequencies.Length];
        double turns = 0, previous = 0;
        for (int i = 0; i < result.Length; i++)
        {
            double phase = Response(frequencies[i]).Phase;
            if (i > 0 && phase - previous > Math.PI)
                turns -= 2 * Math.PI;
            else if (i > 0 && phase - previous < -Math.PI)
                turns += 2 * Math.PI;
            previous = phase;
            result[i] = (phase + turns) * 180 / Math.PI;
        }
        return result;
    }

    public double[] Run(ReadOnlySpan<double> input)
    {
        double[] values = input.ToArray();
        foreach (FilterStage f in _stages)
        {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double x = values[i];
                double y = f.B0 * x + f.B1 * x1 + f.B2 * x2 - f.A1 * y1 - f.A2 * y2;
                (x2, x1, y2, y1) = (x1, x, y1, y);
                values[i] = f.Weight * y + (1 - f.Weight) * x;
            }
        }
        return values;
    }

    private Complex Response(double hz)
    {
        Complex result = Complex.One;
        foreach (FilterStage stage in _stages)
            result *= stage.Response(hz, _rate);
        return result;
    }
}
