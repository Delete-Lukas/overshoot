using System.Globalization;
using System.Text;
using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Core.Guide;

/// <summary>Noise and delay with one choice of low-pass filters.</summary>
/// <param name="GyroNoise">Louder one of roll and pitch, deg/s.</param>
/// <param name="GyroDelay">Seconds that the gyro low-passes cost.</param>
/// <param name="DDelay">Additional seconds for the D-term.</param>
public sealed record FilterPrediction(double GyroNoise, double? DNoise, double GyroDelay, double DDelay);

public enum FilterAdvice { Good, FilterLess, FilterMore, RpmFilterFirst }

/// <param name="Gyro">Factor for the gyro low-pass frequencies. Above 1 = less filtering.</param>
/// <param name="DTerm">Factor for the D-term low-pass frequencies.</param>
public sealed record FilterSuggestion(FilterAdvice Advice, double Gyro, double DTerm);

/// <summary>
/// Calculates what other low-pass frequencies would do to the vibrations of this flight. It uses the noise that is left behind
/// all filters of the log and corrects it by the difference between the old and the new low-passes. So filters that are not
/// simulated (for example the dynamic notch) are still included as they really worked.
/// </summary>
public sealed class FilterFinder
{
    /// <summary>
    /// Between "quiet" and "too loud" of the tuning hints. Below, filters can be opened a bit, which makes the quad react sooner.
    /// </summary>
    public const double GoodGyroNoise = 2, GoodDNoise = 6;

    /// <summary>Only small steps, because less filtering can make motors hot.</summary>
    public const double MostOpen = 1.2, MostClosed = 0.7;

    private const double DelayHz = 20;

    private readonly FlightAnalysis _flight;
    private readonly FilterSettings _gyro, _dTerm;

    private FilterFinder(FlightAnalysis flight, FilterSettings gyro, FilterSettings dTerm) => (_flight, _gyro, _dTerm) = (flight, gyro, dTerm);

    /// <summary>Null if the log lacks the filter settings or the filtered gyro.</summary>
    public static FilterFinder? Create(FlightAnalysis flight)
    {
        LogSettings log = flight.Log.Settings;
        FilterSettings gyro = FilterSettings.FromLog(log) with { RpmHarmonics = 0, NotchHz = 0 }, dTerm = FilterSettings.DTermFromLog(log);
        bool hasFilters = gyro.LowPass1Hz > 0 || gyro.LowPass2Hz > 0 || dTerm.LowPass1Hz > 0 || dTerm.LowPass2Hz > 0;
        return hasFilters && flight.Noise.Take(2).All(noise => noise.Filtered is not null) ? new FilterFinder(flight, gyro, dTerm) : null;
    }

    public FilterPrediction Predict(double gyroFactor, double dFactor)
    {
        FilterChain oldGyro = new(_gyro), newGyro = new(Scale(_gyro, gyroFactor)), oldD = new(_dTerm), newD = new(Scale(_dTerm, dFactor));
        double GyroRatio(double hz) => newGyro.Gain(hz) / Math.Max(1e-6, oldGyro.Gain(hz));
        double gyro = _flight.Noise.Take(2).Max(noise => Change(noise.Filtered!, GyroRatio).Rms(TuningHints.NoiseStartsAtHz, double.MaxValue));
        double[] d = [.. _flight.Noise.Take(2).Where(noise => noise.DTerm is not null)
            .Select(noise => Change(noise.DTerm!, hz => GyroRatio(hz) * newD.Gain(hz) / Math.Max(1e-6, oldD.Gain(hz))).Rms(TuningHints.NoiseStartsAtHz, double.MaxValue))];
        return new FilterPrediction(gyro, d.Length > 0 ? d.Max() : null, newGyro.Delay(DelayHz), newD.Delay(DelayHz));
    }

    /// <summary>The spectrum of the filtered gyro as it would be with the new filters.</summary>
    public Spectrum? PredictSpectrum(Axis axis, double gyroFactor)
    {
        FilterChain old = new(_gyro), now = new(Scale(_gyro, gyroFactor));
        return _flight.Noise[(int)axis].Filtered is { } filtered ? Change(filtered, hz => now.Gain(hz) / Math.Max(1e-6, old.Gain(hz))) : null;
    }

    private static Spectrum Change(Spectrum spectrum, Func<double, double> factor) =>
        spectrum with { Amplitude = [.. spectrum.Frequency.Zip(spectrum.Amplitude, (hz, amplitude) => amplitude * factor(hz))] };

    private static FilterSettings Scale(FilterSettings f, double factor) => f with { LowPass1Hz = f.LowPass1Hz * factor, LowPass2Hz = f.LowPass2Hz * factor };

    public FilterSuggestion Suggest()
    {
        FilterPrediction now = Predict(1, 1);
        bool isLoud = now.GyroNoise > TuningHints.FilteredNoiseLimit || now.DNoise > TuningHints.DTermNoiseLimit;
        LogSettings log = _flight.Log.Settings;
        bool rpmFilterIsOff = (log.GetNumber("rpm_filter_harmonics") ?? log.GetNumber("gyro_rpm_notch_harmonics")) is not > 0;
        if (isLoud)
        {
            // The D-term is the usual reason for hot motors, so its filter is closed first.
            for (double factor = 0.95; factor >= MostClosed - 1e-9; factor -= 0.05)
            {
                FilterPrediction next = Predict(now.GyroNoise > TuningHints.FilteredNoiseLimit ? factor : 1, factor);
                if (factor - 0.05 < MostClosed || (next.GyroNoise <= TuningHints.FilteredNoiseLimit && !(next.DNoise > TuningHints.DTermNoiseLimit)))
                    return new FilterSuggestion(FilterAdvice.FilterMore, now.GyroNoise > TuningHints.FilteredNoiseLimit ? Math.Round(factor, 2) : 1, Math.Round(factor, 2));
            }
        }
        if (now.GyroNoise >= GoodGyroNoise || now.DNoise is not { } noiseD || noiseD >= GoodDNoise)
            return new FilterSuggestion(FilterAdvice.Good, 1, 1);
        // Without the RPM filter, the low-passes are the main protection against motor vibration.
        if (rpmFilterIsOff)
            return new FilterSuggestion(FilterAdvice.RpmFilterFirst, 1, 1);

        double gyro = 1, dTerm = 1;
        for (double factor = 1.05; factor <= MostOpen + 1e-9; factor += 0.05)
        {
            FilterPrediction next = Predict(factor, dTerm);
            if (next.GyroNoise < GoodGyroNoise && next.DNoise < GoodDNoise)
                gyro = Math.Round(factor, 2);
            next = Predict(gyro, factor);
            if (next.DNoise < GoodDNoise)
                dTerm = Math.Round(factor, 2);
        }
        return gyro > 1 || dTerm > 1 ? new FilterSuggestion(FilterAdvice.FilterLess, gyro, dTerm) : new FilterSuggestion(FilterAdvice.Good, 1, 1);
    }

    /// <summary>Null if nothing changes, or if the log uses the setting names of Betaflight 4.2 and older.</summary>
    public static PidChange? Commands(LogSettings log, double gyroFactor, double dFactor)
    {
        var commands = new StringBuilder();
        var undo = new StringBuilder();
        void Write(string setting, double old, double factor)
        {
            double next = Math.Clamp(Math.Round(old * factor), 0, 1000);
            if (old <= 0 || next == old)
                return;
            commands.Append(CultureInfo.InvariantCulture, $"set {setting} = {next}\n");
            undo.Append(CultureInfo.InvariantCulture, $"set {setting} = {old}\n");
        }
        void WriteAll(string part, double factor)
        {
            Write($"{part}_lpf1_static_hz", log.GetNumber($"{part}_lpf1_static_hz") ?? 0, factor);
            if (log.GetNumbers($"{part}_lpf1_dyn_hz") is [var low, var high])
            {
                Write($"{part}_lpf1_dyn_min_hz", low, factor);
                // With 0 as the lowest value, the dynamic filter is off and the highest value means nothing.
                Write($"{part}_lpf1_dyn_max_hz", low > 0 ? high : 0, factor);
            }
            Write($"{part}_lpf2_static_hz", log.GetNumber($"{part}_lpf2_static_hz") ?? 0, factor);
        }
        void SliderOff(string setting, int linesBefore)
        {
            // While Betaflight's own filter slider is on, it would overwrite single values again.
            if (commands.Length == linesBefore || log.Get(setting) is not { } mode || mode is "0" or "OFF")
                return;
            commands.Insert(linesBefore, $"set {setting} = OFF\n");
            undo.Append($"set {setting} = ON\n");
        }
        WriteAll("gyro", gyroFactor);
        SliderOff("simplified_gyro_filter", 0);
        int afterGyro = commands.Length;
        WriteAll("dterm", dFactor);
        SliderOff("simplified_dterm_filter", afterGyro);
        return commands.Length == 0 ? null : new PidChange(commands.Append("save\n").ToString(), undo.Append("save\n").ToString());
    }
}
