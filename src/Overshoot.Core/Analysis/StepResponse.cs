using System.Numerics;
using MathNet.Numerics.IntegralTransforms;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

public enum AnalysisStatus
{
    Ok,

    /// <summary>The log does not contain a field that is needed.</summary>
    MissingField,

    /// <summary>There is not enough usable data for a result.</summary>
    NotEnoughData,

    /// <summary>The gyro does not follow the setpoint, so there is no response to measure.</summary>
    NotFollowing,
}

/// <summary>Shows how the quad would react if the stick jumped from 0 to 1.</summary>
public sealed class StepResponseResult
{
    public required Axis Axis { get; init; }

    public required AnalysisStatus Status { get; init; }

    /// <summary>Names of the missing fields, if there are any.</summary>
    public string MissingFields { get; init; } = "";

    /// <summary>Seconds after the jump. Starts slightly before zero, because the method blurs the curve by a few milliseconds.</summary>
    public double[] Time { get; init; } = [];

    /// <summary>1 means the quad turns exactly as fast as the setpoint asks for.</summary>
    public double[] Average { get; init; } = [];

    /// <summary>Lowest curve of all flight sections. Empty if there are fewer than two usable sections.</summary>
    public double[] Low { get; init; } = [];

    /// <summary>Highest curve of all flight sections.</summary>
    public double[] High { get; init; } = [];

    /// <summary>How many sections of the flight were compared for <see cref="Low"/> and <see cref="High"/>.</summary>
    public int Sections { get; init; }

    /// <summary>Windows that went into the average.</summary>
    public int WindowsUsed { get; init; }

    /// <summary>Windows skipped because the sticks hardly moved.</summary>
    public int WindowsQuiet { get; init; }

    /// <summary>Windows skipped because of recording gaps or because their result makes no sense.</summary>
    public int WindowsRejected { get; init; }

    /// <summary>Seconds from 10 % to 90 % of the final value.</summary>
    public double? RiseTime { get; init; }

    /// <summary>Seconds until half of the final value is reached.</summary>
    public double? Delay { get; init; }

    /// <summary>How far the highest point is above the final value, for example 0.2 = 20 %.</summary>
    public double? Overshoot { get; init; }

    /// <summary>
    /// How much of the gyro movement can be explained by the setpoint, from 0 to 1.
    /// The rest is noise, wind, propwash and so on.
    /// </summary>
    public double Explained { get; init; }

    /// <summary>Where the curve settles. Should be close to 1.</summary>
    public double? FinalValue { get; init; }

    /// <summary>The same behaviour seen as frequencies. Null if there is no result.</summary>
    public FrequencyResponse? Frequencies { get; init; }
}

/// <summary>
/// How well the gyro follows slow and fast stick movements.
/// Only frequencies are included where the log contains enough stick movement for a reliable answer.
/// </summary>
/// <param name="Hz">Movements per second.</param>
/// <param name="Follow">How much of the movement arrives (closed loop). 1 = everything.</param>
/// <param name="Error">How much error is left compared to the movement (sensitivity). Above 1 the loop makes it worse.</param>
public sealed record FrequencyResponse(double[] Hz, double[] Follow, double[] Error)
{
    /// <summary>The first frequency where only 71 % (-3 dB) arrives, or null if the log does not reach it.</summary>
    public double? Bandwidth
    {
        get
        {
            for (int i = 1; i < Hz.Length; i++)
            {
                if (Follow[i] < Math.Sqrt(0.5) && Follow[i - 1] >= Math.Sqrt(0.5))
                    return Hz[i];
            }
            return null;
        }
    }

    /// <summary>The largest value of <see cref="Error"/> and its frequency.</summary>
    public (double Hz, double Value)? ErrorPeak
    {
        get
        {
            if (Hz.Length == 0)
                return null;
            int top = Enumerable.Range(0, Hz.Length).MaxBy(i => Error[i]);
            // At the edge the real peak may be higher and further away.
            return top == Hz.Length - 1 ? null : (Hz[top], Error[top]);
        }
    }
}

/// <summary>Which windows are used.</summary>
/// <param name="SmallestInput">Windows where the setpoint never reaches this many deg/s are skipped.</param>
/// <param name="LargestInput">Windows with faster stick moves than this are skipped, or null.</param>
public sealed record StepOptions(double SmallestInput = StepResponse.SmallestStickInput, double? LargestInput = null);

/// <summary>
/// Calculates the step response from normal flying.
/// <para>
/// The idea: the gyro signal is the setpoint "smeared" by the behaviour of the quad. Deconvolution
/// calculates this smearing backwards. In the frequency domain that is a simple division,
/// gyro / setpoint. Where the setpoint contains almost nothing, the division would only blow up
/// noise. The Wiener method prevents that by adding a small number below the fraction line.
/// </para>
/// This is done for many overlapping windows of the flight. For the main curve all windows are combined
/// before the division, because then the noise cancels out much better. To show how much the
/// result varies, the same is done for 8 separate sections of the flight.
/// </summary>
public static class StepResponse
{
    /// <summary>Length of one window in seconds.</summary>
    public const double WindowSeconds = 2;

    /// <summary>Length of the shown response in seconds.</summary>
    public const double ResponseSeconds = 0.5;

    /// <summary>How much of the time before the jump is shown.</summary>
    public const double SecondsBefore = 0.025;

    /// <summary>Windows where the setpoint never reaches this many degrees per second are skipped.</summary>
    public const double SmallestStickInput = 40;

    private const int MostSections = 8;
    private const int FewestWindowsPerSection = 3;

    /// <summary>With fewer windows than this, no result is shown.</summary>
    public const int FewestWindows = 5;

    /// <summary>If the setpoint explains less of the gyro than this, the result would be meaningless.</summary>
    public const double SmallestExplained = 0.5;

    /// <summary>The "small number" of the Wiener method, compared to the strongest frequency of the setpoint.</summary>
    /// Chosen by comparing with exact textbook answers: a bigger value makes fast quads look slow, a smaller
    /// one lets more noise through.
    private const double Regularization = 1e-6;

    /// <summary>Sticks contain almost nothing above this frequency, so faster parts are faded out.</summary>
    private const double FadeOutHz = 90;

    /// <param name="range">Only this part of the flight (seconds), or null for the whole flight.</param>
    public static StepResponseResult Calculate(
        FlightLog log, Axis axis, (double Start, double End)? range = null, CancellationToken cancel = default, StepOptions? options = null)
    {
        options ??= new StepOptions();
        float[]? setpoint = log.Get(FlightFields.Setpoint(axis));
        float[]? gyro = log.Get(FlightFields.Gyro(axis));
        if (setpoint is null || gyro is null)
        {
            string[] missing =
            [
                .. setpoint is null ? [FlightFields.Setpoint(axis)] : Array.Empty<string>(),
                .. gyro is null ? [FlightFields.Gyro(axis)] : Array.Empty<string>(),
            ];
            return new StepResponseResult { Axis = axis, Status = AnalysisStatus.MissingField, MissingFields = string.Join(", ", missing) };
        }

        double rate = log.SampleRate;
        int length = (int)(WindowSeconds * rate);
        int before = (int)(SecondsBefore * rate);
        int responseLength = before + (int)(ResponseSeconds * rate) + 1;
        int first = range is { } r ? SampleTiming.IndexAt(log.Time, r.Start) : 0;
        int last = range is { } q ? SampleTiming.IndexAt(log.Time, q.End) : log.SampleCount - 1;

        var windows = new WindowCalculator(length, before, responseLength, rate);
        var windowsPerSection = new int[MostSections];
        int used = 0, quiet = 0, rejected = 0;

        for (int start = first; start + length <= last + 1; start += Math.Max(1, length / 4))
        {
            cancel.ThrowIfCancellationRequested();
            double real = log.Time[start + length - 1] - log.Time[start];
            if (real > WindowSeconds * 1.02)
            {
                rejected++; // samples are missing in this window
                continue;
            }

            float largest = 0;
            bool complete = true;
            for (int i = start; i < start + length; i++)
            {
                largest = Math.Max(largest, Math.Abs(setpoint[i]));
                complete &= !float.IsNaN(setpoint[i]) && !float.IsNaN(gyro[i]);
            }
            if (!complete)
            {
                rejected++;
                continue;
            }
            if (largest < options.SmallestInput || largest > options.LargestInput)
            {
                quiet++;
                continue;
            }

            double[] response = windows.Calculate(setpoint.AsSpan(start, length), gyro.AsSpan(start, length));
            // A quad that flies follows its setpoint roughly. Far away from that, the calculation failed,
            // for example during a crash or on the ground.
            if (FinalValueOf(response) is > 0.5 and < 1.5)
            {
                int section = (int)((long)(start - first) * MostSections / Math.Max(1, last - first + 1));
                windows.AddToTotal(section);
                windowsPerSection[section]++;
                used++;
            }
            else
            {
                rejected++;
            }
        }

        if (used < FewestWindows)
        {
            return new StepResponseResult
            {
                Axis = axis,
                Status = AnalysisStatus.NotEnoughData,
                WindowsUsed = used,
                WindowsQuiet = quiet,
                WindowsRejected = rejected,
            };
        }

        double explained = windows.ExplainedShare();
        if (explained < SmallestExplained)
        {
            return new StepResponseResult
            {
                Axis = axis,
                Status = AnalysisStatus.NotFollowing,
                Explained = explained,
                WindowsUsed = used,
                WindowsQuiet = quiet,
                WindowsRejected = rejected,
            };
        }

        double[] average = windows.CalculateTotal();
        double[][] sections =
        [
            .. Enumerable.Range(0, MostSections)
                .Where(section => windowsPerSection[section] >= FewestWindowsPerSection)
                .Select(windows.CalculateSection)
        ];
        bool canCompare = sections.Length >= 2;

        double final = FinalValueOf(average);
        double? at10 = FirstCrossing(average, 0.1 * final, rate);
        double? at90 = FirstCrossing(average, 0.9 * final, rate);
        return new StepResponseResult
        {
            Axis = axis,
            Status = AnalysisStatus.Ok,
            Time = [.. Enumerable.Range(0, responseLength).Select(i => (i - before) / rate)],
            Average = average,
            Low = canCompare ? [.. average.Select((_, i) => sections.Min(curve => curve[i]))] : [],
            High = canCompare ? [.. average.Select((_, i) => sections.Max(curve => curve[i]))] : [],
            Sections = sections.Length,
            WindowsUsed = used,
            WindowsQuiet = quiet,
            WindowsRejected = rejected,
            RiseTime = at90 - at10,
            Delay = FirstCrossing(average, 0.5 * final, rate) - before / rate,
            Overshoot = Math.Max(0, average.Max() / final - 1),
            FinalValue = final,
            Explained = explained,
            Frequencies = windows.CalculateFrequencies(),
        };
    }

    /// <summary>The average of the last 40 % of the curve, when the quad has settled.</summary>
    private static double FinalValueOf(double[] response) => response.Skip(response.Length * 6 / 10).Average();

    /// <summary>When the curve reaches a value for the first time, exact to a fraction of a sample.</summary>
    private static double? FirstCrossing(double[] curve, double value, double rate)
    {
        for (int i = 1; i < curve.Length; i++)
        {
            if (curve[i - 1] < value && curve[i] >= value)
                return (i - 1 + (value - curve[i - 1]) / (curve[i] - curve[i - 1])) / rate;
        }
        return null;
    }

    /// <summary>Does the calculation for one window. Reuses its memory for the next one.</summary>
    private sealed class WindowCalculator
    {
        private readonly double[] _fade;
        private readonly int _before;
        private readonly int _responseLength;
        private readonly double _rate;
        private readonly Complex[] _input;
        private readonly Complex[] _output;

        // For every frequency: how much setpoint and gyro have in common, and how strong the setpoint is.
        private readonly Complex[] _common;
        private readonly double[] _power;
        private readonly double[] _gyroPower;
        private readonly Complex[] _totalCommon;
        private readonly double[] _totalPower;
        private readonly double[] _totalGyroPower;
        private int _windows;
        private readonly Complex[][] _sectionCommon;
        private readonly double[][] _sectionPower;

        public WindowCalculator(int length, int before, int responseLength, double rate)
        {
            _before = before;
            _responseLength = responseLength;
            _rate = rate;
            // Fading in and out at the edges, so the cut edges do not look like stick moves.
            _fade = MathNet.Numerics.Window.HannPeriodic(length);
            // Twice as long with zeros at the end, because the Fourier transform treats the signal as a loop.
            int size = (int)BitOperations.RoundUpToPowerOf2((uint)length * 2);
            _input = new Complex[size];
            _output = new Complex[size];
            _common = new Complex[size];
            _power = new double[size];
            _gyroPower = new double[size];
            _totalCommon = new Complex[size];
            _totalPower = new double[size];
            _totalGyroPower = new double[size];
            _sectionCommon = [.. Enumerable.Range(0, MostSections).Select(_ => new Complex[size])];
            _sectionPower = [.. Enumerable.Range(0, MostSections).Select(_ => new double[size])];
        }

        public double[] Calculate(ReadOnlySpan<float> setpoint, ReadOnlySpan<float> gyro)
        {
            Array.Clear(_input);
            Array.Clear(_output);
            for (int i = 0; i < setpoint.Length; i++)
            {
                _input[i] = setpoint[i] * _fade[i];
                _output[i] = gyro[i] * _fade[i];
            }
            Fourier.Forward(_input, FourierOptions.Matlab);
            Fourier.Forward(_output, FourierOptions.Matlab);

            for (int i = 0; i < _input.Length; i++)
            {
                _common[i] = _output[i] * Complex.Conjugate(_input[i]);
                _gyroPower[i] = _output[i].Real * _output[i].Real + _output[i].Imaginary * _output[i].Imaginary;
                _power[i] = _input[i].Real * _input[i].Real + _input[i].Imaginary * _input[i].Imaginary;
            }
            return Divide(_common, _power);
        }

        /// <summary>Adds the window that was calculated last to the combined result.</summary>
        public void AddToTotal(int section)
        {
            _windows++;
            for (int i = 0; i < _common.Length; i++)
            {
                _totalCommon[i] += _common[i];
                _totalPower[i] += _power[i];
                _totalGyroPower[i] += _gyroPower[i];
                _sectionCommon[section][i] += _common[i];
                _sectionPower[section][i] += _power[i];
            }
        }

        /// <summary>
        /// The share of the gyro power that repeats in every window in the same relation to the setpoint
        /// (called coherence). Only frequencies that sticks can produce are counted.
        /// </summary>
        public double ExplainedShare()
        {
            double explained = 0, all = 0;
            int highest = Math.Min(_common.Length / 2, (int)(FadeOutHz * _common.Length / _rate));
            for (int i = 0; i <= highest; i++)
            {
                if (_totalPower[i] > 0)
                    explained += (_totalCommon[i] * Complex.Conjugate(_totalCommon[i])).Real / _totalPower[i];
                all += _totalGyroPower[i];
            }
            return all > 0 ? explained / all : 0;
        }

        /// <summary>The response of all added windows together.</summary>
        public double[] CalculateTotal() => Divide(_totalCommon, _totalPower);

        /// <summary>How well the gyro follows at each frequency.</summary>
        public FrequencyResponse CalculateFrequencies()
        {
            const double largestUncertainty = 0.15, stepHz = 1;
            var result = new List<(double Hz, double Follow, double Error)>();
            for (double hz = stepHz; hz <= FadeOutHz; hz += stepHz)
            {
                // Neighbouring frequencies are combined, because a single one contains too much chance.
                int from = (int)((hz - stepHz) * _common.Length / _rate) + 1, to = (int)((hz + stepHz) * _common.Length / _rate);
                Complex common = 0;
                double power = 0, gyroPower = 0;
                for (int i = from; i <= to; i++)
                {
                    common += _totalCommon[i];
                    power += _totalPower[i];
                    gyroPower += _totalGyroPower[i];
                }
                double belongsTogether = power > 0 && gyroPower > 0 ? common.Magnitude * common.Magnitude / power / gyroPower : 0;
                // The textbook formula for the uncertainty of such an average. Windows overlap and neighbouring
                // frequencies are similar, so together they count only about 1.3 times per window.
                double uncertainty = Math.Sqrt((1 - belongsTogether) / (2 * belongsTogether * _windows * 1.3));
                if (!(uncertainty < largestUncertainty))
                    break;
                Complex follow = common / power;
                result.Add((hz, follow.Magnitude, (1 - follow).Magnitude));
            }
            return new FrequencyResponse([.. result.Select(r => r.Hz)], [.. result.Select(r => r.Follow)], [.. result.Select(r => r.Error)]);
        }

        /// <summary>The response of one part of the flight.</summary>
        public double[] CalculateSection(int section) => Divide(_sectionCommon[section], _sectionPower[section]);

        private double[] Divide(Complex[] common, double[] power)
        {
            double small = power.Max() * Regularization;
            int size = common.Length;
            for (int i = 0; i < size; i++)
            {
                double share = Math.Min(i, size - i) * _rate / size / FadeOutHz;
                _output[i] = common[i] / (power[i] + small) * Math.Pow(2, -share * share / 2);
            }
            Fourier.Inverse(_output, FourierOptions.Matlab);

            // The result so far is the reaction to a very short kick. Adding it up gives the reaction to a step.
            // The Fourier transform treats time as a loop, so the time before zero is at the end.
            double sum = 0;
            var response = new double[_responseLength];
            for (int i = 0; i < _responseLength; i++)
                response[i] = sum += _output[(i - _before + size) % size].Real;
            return response;
        }
    }
}
