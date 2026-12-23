using System.Numerics;
using MathNet.Numerics.IntegralTransforms;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>How strong each frequency is in a signal.</summary>
/// <param name="Frequency">In hertz (vibrations per second), from 0 to half the sample rate.</param>
/// <param name="Amplitude">In the unit of the signal. A pure sine wave of 10 deg/s shows up as 10.</param>
/// <param name="Windows">Number of windows that were averaged.</param>
public sealed record Spectrum(double[] Frequency, double[] Amplitude, int Windows)
{
    public double Step => Frequency[1];

    /// <summary>Strength in decibel: 0 dB = 1 deg/s, +20 dB = ten times as much.</summary>
    public double[] Decibel => [.. Amplitude.Select(ToDecibel)];

    /// <summary>Total strength of all frequencies in a range (root mean square).</summary>
    public double Rms(double fromHz, double toHz)
    {
        double sum = 0;
        for (int i = 0; i < Frequency.Length; i++)
        {
            if (Frequency[i] >= fromHz && Frequency[i] < toHz)
                sum += Amplitude[i] * Amplitude[i];
        }
        // A sine wave has an rms of amplitude / sqrt(2). The Hann window spreads it over 1.5 frequency steps.
        return Math.Sqrt(sum / 2 / 1.5);
    }

    /// <summary>The strongest frequency in a range, and how many times stronger it is than the typical one there.</summary>
    public (double Frequency, double Amplitude, double Prominence)? StrongestPeak(double fromHz, double toHz)
    {
        int[] inside = [.. Enumerable.Range(0, Frequency.Length).Where(i => Frequency[i] >= fromHz && Frequency[i] < toHz)];
        if (inside.Length < 5)
            return null;
        int top = inside.MaxBy(i => Amplitude[i]);
        double typical = inside.Select(i => Amplitude[i]).Order().ElementAt(inside.Length / 2);
        return (Frequency[top], Amplitude[top], typical > 0 ? Amplitude[top] / typical : 0);
    }

    public static double ToDecibel(double amplitude) => 20 * Math.Log10(Math.Max(amplitude, 1e-3));
}

/// <summary>Noise strength for every combination of throttle and frequency.</summary>
/// <param name="Frequency">Middle of every column in hertz.</param>
/// <param name="Amplitude">[throttle row, frequency column]. NaN where the flight has too little data. Row 0 is the lowest throttle.</param>
/// <param name="WindowsPerRow">How many windows each row is made of.</param>
public sealed record ThrottleMap(double[] Frequency, double[,] Amplitude, int[] WindowsPerRow)
{
    /// <summary>Each row covers this many percent of throttle.</summary>
    public const int PercentPerRow = 5;

    public const int Rows = 100 / PercentPerRow;
}

/// <summary>Noise strength for every combination of time and frequency.</summary>
/// <param name="Amplitude">[frequency row, time column]. NaN where there is no data.</param>
public sealed record TimeMap(double[] Frequency, double[,] Amplitude, double Start, double End);

/// <summary>Finds out which frequencies are in a signal, using the Fourier transform (FFT).</summary>
public static class Noise
{
    private const double SpectrumWindowSeconds = 0.5;
    private const double MapWindowSeconds = 0.25;
    private const int FewestWindowsPerRow = 3;

    /// <returns>Null if there is no complete window of data.</returns>
    public static Spectrum? CalculateSpectrum(
        FlightLog log, float[] values, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        var windows = new WindowReader(log, values, SpectrumWindowSeconds, range, cancel);
        var power = new double[windows.Bins];
        int count = 0;
        while (windows.Next())
        {
            windows.AddPowerTo(power);
            count++;
        }
        if (count == 0)
            return null;
        return new Spectrum(windows.Frequencies, [.. power.Select(p => Math.Sqrt(p / count))], count);
    }

    /// <returns>Null if there is no throttle or not enough data in any row.</returns>
    public static ThrottleMap? CalculateThrottleMap(
        FlightLog log, float[] values, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        if (FlightFields.ThrottlePercent(log) is not { } throttle)
            return null;

        var windows = new WindowReader(log, values, MapWindowSeconds, range, cancel);
        double[][] power = [.. Enumerable.Range(0, ThrottleMap.Rows).Select(_ => new double[windows.Bins])];
        var counts = new int[ThrottleMap.Rows];
        while (windows.Next())
        {
            double average = 0;
            for (int i = windows.Start; i < windows.Start + windows.Length; i++)
                average += throttle[i];
            average /= windows.Length;
            if (double.IsNaN(average))
                continue;
            int row = Math.Clamp((int)(average / ThrottleMap.PercentPerRow), 0, ThrottleMap.Rows - 1);
            windows.AddPowerTo(power[row]);
            counts[row]++;
        }
        if (counts.All(count => count < FewestWindowsPerRow))
            return null;

        var amplitude = new double[ThrottleMap.Rows, windows.Bins];
        for (int row = 0; row < ThrottleMap.Rows; row++)
        {
            for (int bin = 0; bin < windows.Bins; bin++)
                amplitude[row, bin] = counts[row] < FewestWindowsPerRow ? double.NaN : Math.Sqrt(power[row][bin] / counts[row]);
        }
        return new ThrottleMap(windows.Frequencies, amplitude, counts);
    }

    /// <summary>Noise strength for every moment of the flight, with at most the given number of columns.</summary>
    /// <returns>Null if there is no complete window of data.</returns>
    public static TimeMap? CalculateTimeMap(
        FlightLog log, float[] values, int columns, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        (int first, int last) = Signals.Indexes(log, range);
        double start = log.Time[first], end = log.Time[last];
        var windows = new WindowReader(log, values, MapWindowSeconds, range, cancel);
        columns = Math.Clamp((int)((end - start) / (MapWindowSeconds / 2)), 1, columns);
        var power = new double[columns][];
        var counts = new int[columns];
        while (windows.Next())
        {
            double middle = log.Time[windows.Start + windows.Length / 2];
            int column = Math.Clamp((int)((middle - start) / (end - start) * columns), 0, columns - 1);
            windows.AddPowerTo(power[column] ??= new double[windows.Bins]);
            counts[column]++;
        }
        if (counts.All(count => count == 0))
            return null;
        var amplitude = new double[windows.Bins, columns];
        for (int bin = 0; bin < windows.Bins; bin++)
        {
            for (int column = 0; column < columns; column++)
                amplitude[bin, column] = counts[column] == 0 ? double.NaN : Math.Sqrt(power[column][bin] / counts[column]);
        }
        return new TimeMap(windows.Frequencies, amplitude, start, end);
    }

    /// <summary>Cuts a signal into overlapping windows and transforms each one. Skips windows with gaps.</summary>
    private sealed class WindowReader
    {
        private readonly FlightLog _log;
        private readonly float[] _values;
        private readonly CancellationToken _cancel;
        private readonly double[] _fade;
        private readonly Complex[] _buffer;
        private readonly double _scale;
        private readonly int _end;
        private int _next;

        public WindowReader(FlightLog log, float[] values, double seconds, (double Start, double End)? range, CancellationToken cancel)
        {
            _log = log;
            _values = values;
            _cancel = cancel;
            Length = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, log.SampleRate * seconds));
            Bins = Length / 2 + 1;
            Frequencies = [.. Enumerable.Range(0, Bins).Select(i => i * log.SampleRate / Length)];
            _fade = MathNet.Numerics.Window.HannPeriodic(Length);
            _buffer = new Complex[Length];
            // With this factor a sine wave shows its real amplitude.
            _scale = 2 / _fade.Sum();
            _next = range is { } r ? SampleTiming.IndexAt(log.Time, r.Start) : 0;
            _end = range is { } q ? SampleTiming.IndexAt(log.Time, q.End) + 1 : log.SampleCount;
        }

        public int Length { get; }

        public int Bins { get; }

        public double[] Frequencies { get; }

        /// <summary>First sample of the current window.</summary>
        public int Start { get; private set; }

        /// <summary>Moves to the next usable window. Returns false at the end.</summary>
        public bool Next()
        {
            while (_next + Length <= _end)
            {
                _cancel.ThrowIfCancellationRequested();
                Start = _next;
                _next += Length / 2;
                double seconds = _log.Time[Start + Length - 1] - _log.Time[Start];
                if (seconds > Length / _log.SampleRate * 1.02)
                    continue;

                // The average is removed, because it is a steady turn and not a vibration.
                double average = 0;
                for (int i = 0; i < Length; i++)
                    average += _values[Start + i];
                average /= Length;
                if (double.IsNaN(average))
                    continue;

                for (int i = 0; i < Length; i++)
                    _buffer[i] = (_values[Start + i] - average) * _fade[i];
                Fourier.Forward(_buffer, FourierOptions.Matlab);
                return true;
            }
            return false;
        }

        public void AddPowerTo(double[] power)
        {
            for (int i = 0; i < power.Length; i++)
            {
                double size = _buffer[i].Magnitude * _scale;
                power[i] += size * size;
            }
        }
    }
}
