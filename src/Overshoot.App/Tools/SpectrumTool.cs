using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Shows how strong each vibration frequency is, before and after the filters.</summary>
public sealed class SpectrumTool(AppSettings settings) : ToolViewModel("spectrum", settings,
    new ChoiceOption("signal1", nameof(Signal.GyroUnfiltered), SignalIds),
    new ChoiceOption("signal2", nameof(Signal.Gyro), ["off", .. SignalIds]),
    new ChoiceOption("frequencies", "allhz", "allhz", "to100hz"),
    new ToggleOption("rpm_lines", true))
{
    public static readonly string[] SignalIds = Enum.GetNames<Signal>();

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string[] chosen = [((ChoiceOption)Options[0]).Value, ((ChoiceOption)Options[1]).Value];
        Signal[] signals = [.. chosen.Where(id => id != "off").Distinct().Select(Enum.Parse<Signal>)];
        bool onlyLow = ((ChoiceOption)Options[2]).Value == "to100hz";
        bool showRpm = ((ToggleOption)Options[3]).Value;

        var plots = new List<PlotModel>();
        var rows = new List<TableRow>();
        PlotMarker[] markers = showRpm ? MotorMarkers(flights) : [];
        foreach (Axis axis in Axes)
        {
            var lines = new List<PlotLine>();
            var missing = new List<string>();
            foreach (ToolInput flight in flights)
            {
                double? delay = Delay(flight, axis, Signal.GyroUnfiltered, Signal.Gyro, cancel);
                double? response = Delay(flight, axis, Signal.Setpoint, Signal.Gyro, cancel);
                double? smoothing = SignalDelay.Measure(flight.Log, Signals.StickRate(flight.Log, axis), flight.Log.Get(FlightFields.Setpoint(axis)), flight.Range, cancel);
                foreach (Signal signal in signals)
                {
                    SignalData data = Signals.Read(flight.Log, signal, axis);
                    string name = flights.Count > 1 ? $"{flight.Name} · {Name(signal)}" : Name(signal);
                    if (data.Values is null)
                    {
                        missing.Add(Missing(data.Missing));
                        continue;
                    }
                    if (Noise.CalculateSpectrum(flight.Log, data.Values, flight.Range, cancel) is not { } spectrum)
                    {
                        missing.Add(L["noise_too_short"]);
                        continue;
                    }
                    string color = flights.Count > 1 ? flight.Color : ColorOf(signal);
                    lines.Add(new PlotLine(name, color, spectrum.Frequency, spectrum.Decibel, flights.Count > 1 && signal != signals[^1]));
                    var peak = spectrum.StrongestPeak(80, double.MaxValue);
                    rows.Add(new TableRow(
                    [
                        $"{Name(axis)} · {name}", Number(spectrum.Rms(80, double.MaxValue), "0.00"),
                        peak is { } p ? $"{Number(p.Frequency, "0", "Hz")} · {Number(p.Amplitude, "0.00")}" : "–",
                        Number(delay * 1000, "0.00", "ms"), Number(smoothing * 1000, "0.0", "ms"), Number(response * 1000, "0.0", "ms"),
                    ], color));
                }
            }
            double highest = flights.Max(flight => flight.Log.SampleRate) / 2;
            plots.Add(new PlotModel(Name(axis), "Hz", "dB")
            {
                Lines = lines, Markers = markers, Message = string.Join(Environment.NewLine, missing.Distinct()),
                XRange = (0, onlyLow ? 100 : highest),
            });
        }
        return new ToolResult
        {
            Plots = plots,
            Table = new Table([L["info_axis"], L["noise_rms"], L["noise_peak"], L["delay_filter"], L["delay_smoothing"], L["delay_response"]], rows),
        };
    }

    private static double? Delay(ToolInput flight, Axis axis, Signal first, Signal second, CancellationToken cancel) =>
        SignalDelay.Measure(flight.Log, Signals.Read(flight.Log, first, axis).Values, Signals.Read(flight.Log, second, axis).Values, flight.Range, cancel);

    /// <summary>The average speed of the motors and its multiples. Only for one flight, otherwise nobody knows which line belongs to which.</summary>
    private static PlotMarker[] MotorMarkers(IReadOnlyList<ToolInput> flights)
    {
        if (flights.Count != 1)
            return [];
        FlightLog log = flights[0].Log;
        (int first, int last) = Signals.Indexes(log, flights[0].Range);
        double[] speeds = [.. Enumerable.Range(0, 4).Select(i => Signals.MotorHz(log, i)).OfType<float[]>().Select(hz => hz.AsSpan(first..(last + 1)).ToArray().Average(v => (double)v))];
        if (speeds.Length == 0 || speeds.Average() < 10)
            return [];
        return [.. Enumerable.Range(1, 3).Select(n => new PlotMarker(speeds.Average() * n, L.Format("motor_harmonic", n))).Where(m => m.X < log.SampleRate / 2)];
    }
}
