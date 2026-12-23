using System.Numerics;
using MathNet.Numerics.IntegralTransforms;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>Factors for the PIDs of one axis, 1 = as flown.</summary>
public sealed record GainFactors(double P = 1, double I = 1, double D = 1, double F = 1);

/// <summary>What the learned model predicts for one set of PIDs.</summary>
/// <param name="Time">Seconds after the stick jump.</param>
/// <param name="Overshoot">Share above the final value, for example 0.2 = 20 %.</param>
/// <param name="Delay">Seconds until half of the final value.</param>
/// <param name="Reserve">
/// Phase margin in degrees: how much later the quad could react before it starts to swing by itself. Null if the loop never gets that far.
/// </param>
/// <param name="WorstError">How much the loop makes a disturbance bigger at its worst frequency (sensitivity peak). 1 = not at all.</param>
public sealed record LoopPrediction(double[] Time, double[] Step, double Overshoot, double Delay, double? Reserve, double WorstError, bool IsStable);

public enum FitStatus
{
    Ok,
    MissingField,
    NotEnoughData,

    /// <summary>The model does not reproduce what was measured, so its predictions would be worthless.</summary>
    DoesNotFit,
}

/// <summary>
/// A simple model of one axis, learned from normal flying. It predicts how the quad would react with other PIDs.
/// <para>
/// The quad: the PID sum changes the motors with a delay, and the motors change how fast the quad turns. Four numbers
/// describe that: strength, motor time, pure delay and air brake. They are chosen so that the model fits the log best.
/// </para>
/// <para>
/// The gyro also influences the PID sum, so simply dividing gyro by PID sum would give a wrong answer. Both are compared with the
/// setpoint instead, which comes from outside the loop (in textbooks: "indirect closed-loop identification").
/// The effect of P, I, D and F is also measured in the log, so no scale factors of Betaflight are needed.
/// </para>
/// </summary>
public sealed class QuadModelFit
{
    private const double WindowSeconds = 2, HighestHz = 100, FadeOutHz = 90, SmallestStick = 40;
    private const int FewestWindows = 10, FewestPoints = 8, Size = 4096;

    /// <summary>The prediction for the PIDs as flown must be this close to the measured step response.</summary>
    public const double LargestMismatch = 0.07;

    private const double LargestShift = 0.10;

    public required Axis Axis { get; init; }
    public required FitStatus Status { get; init; }
    public string MissingFields { get; init; } = "";
    public int Windows { get; init; }

    /// <summary>Average distance between the predicted and the measured step response, or null if there is none.</summary>
    public double? Mismatch { get; init; }

    /// <summary>Strength of the quad, seconds until the motors react, pure delay in seconds, air brake per second.</summary>
    public double Strength { get; private init; }
    public double MotorTime { get; private init; }
    public double PureDelay { get; private init; }
    public double AirBrake { get; private init; }

    /// <summary>Measured effect of P, I, D and F, and the smoothing of the D-term in seconds.</summary>
    public double GainP { get; private init; }
    public double GainI { get; private init; }

    /// <summary>
    /// Effect of I in calm flight. Betaflight pauses the I-term during quick stick moves ("iterm relax"), and the model is learned from
    /// exactly these moves, so <see cref="GainI"/> is often too small. Wind, propwash and the reserve need the full strength.
    /// It comes from the PIDs in the log, or is the learned value if they are unknown.
    /// </summary>
    public double CalmGainI { get; private init; }

    public double GainD { get; private init; }
    public double GainF { get; private init; }
    public double SmoothingD { get; private init; }

    /// <summary>Betaflight calculates F from the newest stick data, so it acts this many seconds before the setpoint.</summary>
    public double LeadF { get; private init; }

    public static QuadModelFit Calculate(FlightLog log, Axis axis, StepResponseResult measured, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        string[] names = [FlightFields.Setpoint(axis), FlightFields.Gyro(axis), FlightFields.P(axis), FlightFields.I(axis)];
        string[] missing = [.. names.Where(name => log.Get(name) is null)];
        if (missing.Length > 0)
            return new QuadModelFit { Axis = axis, Status = FitStatus.MissingField, MissingFields = string.Join(", ", missing) };

        float[] setpoint = log.Get(names[0])!, gyro = log.Get(names[1])!, p = log.Get(names[2])!, i = log.Get(names[3])!;
        float[] zero = new float[log.SampleCount];
        float[] d = log.Get(FlightFields.D(axis)) ?? zero, f = log.Get(FlightFields.F(axis)) ?? zero;
        var spectra = new CrossSpectra(log.SampleRate);
        (int first, int last) = Signals.Indexes(log, range);
        int length = (int)(WindowSeconds * log.SampleRate);
        for (int start = first; start + length <= last + 1; start += Math.Max(1, length / 4))
        {
            cancel.ThrowIfCancellationRequested();
            if (log.Time[start + length - 1] - log.Time[start] > WindowSeconds * 1.02)
                continue;
            float largest = 0;
            foreach (float value in setpoint.AsSpan(start, length))
                largest = Math.Max(largest, Math.Abs(value));
            if (largest >= SmallestStick)
                spectra.Add(start, length, setpoint, gyro, p, i, d, f);
        }
        if (spectra.Windows < FewestWindows || measured.Status != AnalysisStatus.Ok)
            return new QuadModelFit { Axis = axis, Status = FitStatus.NotEnoughData, Windows = spectra.Windows };

        QuadModelFit fit = spectra.Fit(axis);
        if (fit.Status == FitStatus.NotEnoughData)
            return fit;
        double? mismatch = fit.Compare(measured);
        bool isGood = mismatch < LargestMismatch && fit.Strength > 0 && fit.GainP > 0;
        double calmI = log.Settings.GetNumbers($"{axis}PID") is [var numberP and > 0, var numberI, _]
            ? fit.GainP * numberI * Simulation.PidSimulator.ScaleI / (numberP * Simulation.PidSimulator.ScaleP) : 0;
        return fit.With(isGood ? FitStatus.Ok : FitStatus.DoesNotFit, mismatch, Math.Max(calmI, fit.GainI));
    }

    /// <summary>The model of the whole flight, and if possible models of its two halves. They show how certain the result is.</summary>
    public static IReadOnlyList<QuadModelFit> CalculateWithParts(FlightLog log, Axis axis, StepResponseResult measured, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        QuadModelFit whole = Calculate(log, axis, measured, range, cancel);
        if (whole.Status != FitStatus.Ok)
            return [whole];
        (double start, double end) = range ?? (0, log.Duration);
        double middle = (start + end) / 2;
        return [whole, .. ((double, double)[])[(start, middle), (middle, end)] is var halves
            ? halves.Select(half => Calculate(log, axis, measured, half, cancel)).Where(model => model.Status == FitStatus.Ok) : []];
    }

    private QuadModelFit With(FitStatus status, double? mismatch, double calmGainI) => new()
    {
        Axis = Axis, Status = status, Windows = Windows, Mismatch = mismatch, Strength = Strength, MotorTime = MotorTime, PureDelay = PureDelay,
        AirBrake = AirBrake, GainP = GainP, GainI = GainI, CalmGainI = calmGainI, GainD = GainD, GainF = GainF, SmoothingD = SmoothingD, LeadF = LeadF,
    };

    // ---------- prediction ----------

    /// <summary>What the quad does with a movement of this frequency.</summary>
    private Complex Quad(double w) =>
        Strength * Complex.Exp(new Complex(0, -w * PureDelay)) / (new Complex(AirBrake, w) * new Complex(1, w * MotorTime));

    /// <summary>The part of the PIDs that reacts to the gyro.</summary>
    private Complex Brake(double w, GainFactors k, double gainI)
    {
        Complex s = new(0, w), smooth = 1 + s * SmoothingD;
        return GainP * k.P + gainI * k.I / s + GainD * k.D * s / (smooth * smooth);
    }

    public LoopPrediction Predict(GainFactors k)
    {
        // The reaction to a step is calculated from the reaction to each frequency, with the same fade-out as the measured curve.
        const double rate = 1000;
        const int before = (int)(StepResponse.SecondsBefore * rate);
        int count = before + (int)(StepResponse.ResponseSeconds * rate) + 1;
        var values = new Complex[Size];
        for (int n = 0; n <= Size / 2; n++)
        {
            double hz = Math.Max(n, 0.01) * rate / Size, w = 2 * Math.PI * hz, share = hz / FadeOutHz;
            Complex quad = Quad(w), s = new(0, w);
            Complex forward = GainP * k.P + GainI * k.I / s + GainF * k.F * s * Complex.Exp(s * LeadF);
            Complex value = quad * forward / (1 + quad * Brake(w, k, GainI)) * Math.Pow(2, -share * share / 2);
            values[n] = value;
            if (n is > 0 and < Size / 2)
                values[Size - n] = Complex.Conjugate(value);
        }
        Fourier.Inverse(values, FourierOptions.Matlab);
        double sum = 0;
        var step = new double[count];
        for (int n = 0; n < count; n++)
            step[n] = sum += values[(n - before + Size) % Size].Real;

        double final = step.Skip(count * 6 / 10).Average();
        int half = Array.FindIndex(step, value => value >= final / 2);
        (double? reserve, double worst, bool isStable) = Judge(k);
        return new LoopPrediction([.. Enumerable.Range(0, count).Select(n => (n - before) / rate)], step,
            Math.Max(0, step.Max() / final - 1), (half - before) / rate, reserve, worst, isStable);
    }

    /// <summary>How much of a disturbance (wind, propwash) of this frequency is left. Below 1 the loop calms it, above 1 it makes it worse.</summary>
    public double Disturbance(double hz, GainFactors k)
    {
        double w = 2 * Math.PI * hz;
        return 1 / (1 + Quad(w) * Brake(w, k, CalmGainI)).Magnitude;
    }

    /// <summary>
    /// Follows the open loop from slow to fast. Whoever circles the point -1 swings up by itself (Nyquist).
    /// Close to -1 the quad already wobbles.
    /// </summary>
    public (double? Reserve, double WorstError, bool IsStable) Judge(GainFactors k)
    {
        double? reserve = null;
        double worst = 0, turned = 0;
        Complex previous = 0;
        bool isFirst = true;
        for (double hz = 0.3; hz < 400; hz *= 1.02)
        {
            double w = 2 * Math.PI * hz;
            Complex loop = Quad(w) * Brake(w, k, CalmGainI), distance = 1 + loop;
            worst = Math.Max(worst, 1 / distance.Magnitude);
            if (!isFirst)
            {
                turned += (distance / previous).Phase;
                // Where the loop has exactly the strength 1, a late reaction would be the most dangerous.
                double strengthBefore = (previous - 1).Magnitude;
                if ((strengthBefore >= 1) != (loop.Magnitude >= 1))
                {
                    double margin = 180 - Math.Abs(loop.Phase * 180 / Math.PI);
                    margin = loop.Phase > 0 ? -margin : margin;
                    reserve = reserve is { } r ? Math.Min(r, margin) : margin;
                }
            }
            previous = distance;
            isFirst = false;
        }
        // A stable loop starts at "far down" (-90° to -180°) and ends at 0° without a complete turn around -1.
        return (reserve, worst, turned > 0 && reserve is null or > 0);
    }

    private double? Compare(StepResponseResult measured)
    {
        LoopPrediction now = Predict(new GainFactors());
        if (measured.Time.Length == 0 || now.Step.Any(double.IsNaN))
            return null;
        // Only the first 0.3 s: later, slow stick movements decide more than the PIDs.
        var differences = new List<double>();
        for (int n = 0; n < measured.Time.Length; n++)
        {
            double t = measured.Time[n];
            if (t is < 0 or > 0.3)
                continue;
            double at = (t - now.Time[0]) * 1000;
            int index = Math.Clamp((int)at, 0, now.Step.Length - 2);
            double predicted = now.Step[index] + (at - index) * (now.Step[index + 1] - now.Step[index]);
            differences.Add(predicted - measured.Average[n]);
        }
        // Slow drift moves the whole measured curve up or down. That says nothing about the PIDs, so it only counts if it is large.
        double shift = differences.Average();
        return Math.Max(differences.Average(difference => Math.Abs(difference - shift)), Math.Abs(shift) - LargestShift);
    }

    // ---------- learning ----------

    /// <summary>Collects how strongly pairs of signals move together at each frequency.</summary>
    private sealed class CrossSpectra
    {
        private readonly double _rate;
        private readonly int _size;
        private readonly int _bins;
        private readonly double[] _fade;
        private readonly Complex[][] _buffers;

        // Setpoint (r), gyro (y), PID sum (u), error (e).
        private readonly Complex[] _ry, _ru, _rf, _yd, _ep, _ei;
        private readonly double[] _rr, _yy, _uu, _ee;

        public CrossSpectra(double rate)
        {
            _rate = rate;
            int length = (int)(WindowSeconds * rate);
            _fade = MathNet.Numerics.Window.HannPeriodic(length);
            _size = (int)BitOperations.RoundUpToPowerOf2((uint)length);
            _bins = Math.Min(_size / 2, (int)(HighestHz * _size / rate) + 1);
            _buffers = [.. Enumerable.Range(0, 6).Select(_ => new Complex[_size])];
            (_ry, _ru, _rf, _yd, _ep, _ei) = (new Complex[_bins], new Complex[_bins], new Complex[_bins], new Complex[_bins], new Complex[_bins], new Complex[_bins]);
            (_rr, _yy, _uu, _ee) = (new double[_bins], new double[_bins], new double[_bins], new double[_bins]);
        }

        public int Windows { get; private set; }

        public void Add(int start, int length, params ReadOnlySpan<float[]> signals)
        {
            for (int s = 0; s < 6; s++)
            {
                Complex[] buffer = _buffers[s];
                Array.Clear(buffer);
                double average = 0;
                for (int n = 0; n < length; n++)
                    average += signals[s][start + n];
                average /= length;
                if (double.IsNaN(average))
                    return;
                // Setpoint and gyro keep their average, because it belongs to the movement.
                if (s < 2)
                    average = 0;
                for (int n = 0; n < length; n++)
                    buffer[n] = (signals[s][start + n] - average) * _fade[n];
                Fourier.Forward(buffer, FourierOptions.Matlab);
            }
            Windows++;
            for (int k = 0; k < _bins; k++)
            {
                Complex r = _buffers[0][k], y = _buffers[1][k], p = _buffers[2][k], i = _buffers[3][k], d = _buffers[4][k], f = _buffers[5][k];
                Complex u = p + i + d + f, e = r - y;
                _ry[k] += y * Complex.Conjugate(r);
                _ru[k] += u * Complex.Conjugate(r);
                _rf[k] += f * Complex.Conjugate(r);
                _yd[k] += d * Complex.Conjugate(y);
                _ep[k] += p * Complex.Conjugate(e);
                _ei[k] += i * Complex.Conjugate(e);
                _rr[k] += Power(r);
                _yy[k] += Power(y);
                _uu[k] += Power(u);
                _ee[k] += Power(e);
            }
        }

        private static double Power(Complex c) => c.Real * c.Real + c.Imaginary * c.Imaginary;

        public QuadModelFit Fit(Axis axis)
        {
            // Neighbouring frequencies are combined: a single one contains too much chance.
            var points = new List<(double W, Complex Quad, double Weight)>();
            int half = Math.Max(1, (int)(0.75 * _size / _rate));
            for (int k = Math.Max(half + 1, (int)(1.5 * _size / _rate)); k + half < _bins; k += half)
            {
                Complex ry = 0, ru = 0;
                double rr = 0, yy = 0, uu = 0;
                for (int n = k - half; n <= k + half; n++)
                {
                    ry += _ry[n];
                    ru += _ru[n];
                    rr += _rr[n];
                    yy += _yy[n];
                    uu += _uu[n];
                }
                // How much of the movement really comes from the sticks (coherence), for gyro and PID sum.
                double gyroShare = Power(ry) / (rr * yy), sumShare = Power(ru) / (rr * uu);
                if (!(gyroShare > 0.3 && sumShare > 0.3))
                    continue;
                double doubt = (1 - gyroShare) / gyroShare + (1 - sumShare) / sumShare;
                points.Add((2 * Math.PI * k * _rate / _size, ry / ru, 1 / (0.05 + doubt)));
            }

            (double gainP, _) = Gain(_ep, _ee, _ => 1, 1, 60);
            (double gainI, _) = Gain(_ei, _ee, w => 1 / new Complex(0, w), 1, 10);
            double gainF = 0, leadF = 0, bestError = double.PositiveInfinity;
            for (double lead = -0.01; lead <= 0.02; lead += 0.0005)
            {
                double fixedLead = lead;
                (double gain, double error) = Gain(_rf, _rr, w => new Complex(0, w) * Complex.Exp(new Complex(0, w * fixedLead)), 1, 30);
                if (error < bestError)
                    (gainF, leadF, bestError) = (gain, lead, error);
            }
            double gainD = 0, smoothingD = 0;
            bestError = double.PositiveInfinity;
            for (double smoothing = 0; smoothing <= 0.006; smoothing += 0.00025)
            {
                double fixedSmoothing = smoothing;
                (double gain, double error) = Gain(_yd, _yy, w => -new Complex(0, w) / Complex.Pow(1 + new Complex(0, w * fixedSmoothing), 2), 4, 80);
                if (error < bestError)
                    (gainD, smoothingD, bestError) = (gain, smoothing, error);
            }

            (double strength, double motor, double delay, double brake) = points.Count < FewestPoints ? (0, 0.03, 0, 1) : FitQuad(points);
            return new QuadModelFit
            {
                Axis = axis, Status = points.Count < FewestPoints ? FitStatus.NotEnoughData : FitStatus.DoesNotFit, Windows = Windows, Strength = strength, MotorTime = motor, PureDelay = delay, AirBrake = brake,
                GainP = gainP, GainI = Math.Max(0, gainI), GainD = Math.Max(0, gainD), GainF = Math.Max(0, gainF), SmoothingD = smoothingD, LeadF = leadF,
            };
        }

        /// <summary>The factor with which a known shape fits a measured relation best (least squares).</summary>
        private (double Gain, double Error) Gain(Complex[] common, double[] power, Func<double, Complex> shape, double fromHz, double toHz)
        {
            double top = 0, bottom = 0, all = 0;
            for (int k = Math.Max(1, (int)(fromHz * _size / _rate)); k < _bins && k <= toHz * _size / _rate; k++)
            {
                if (power[k] <= 0)
                    continue;
                Complex s = shape(2 * Math.PI * k * _rate / _size);
                top += (common[k] * Complex.Conjugate(s)).Real;
                bottom += Power(s) * power[k];
                all += Power(common[k]) / power[k];
            }
            return bottom > 0 ? (top / bottom, all - top * top / bottom) : (0, double.PositiveInfinity);
        }

        /// <summary>Tries many combinations and keeps the best, first roughly and then finer around the best one.</summary>
        private static (double Strength, double Motor, double Delay, double Brake) FitQuad(List<(double W, Complex Quad, double Weight)> points)
        {
            (double Strength, double Motor, double Delay, double Brake) best = (0, 0.03, 0.003, 2);
            double bestError = double.PositiveInfinity;
            void Try(double motor, double delay, double brake)
            {
                // Relative errors are compared, otherwise only the slow movements would count.
                double top = 0, bottom = 0, all = 0;
                foreach ((double w, Complex quad, double weight) in points)
                {
                    Complex shape = Complex.Exp(new Complex(0, -w * delay)) / (new Complex(brake, w) * new Complex(1, w * motor));
                    double scale = weight / Power(quad);
                    top += scale * (quad * Complex.Conjugate(shape)).Real;
                    bottom += scale * Power(shape);
                    all += weight;
                }
                double error = all - top * top / bottom;
                if (top > 0 && error < bestError)
                    (best, bestError) = ((top / bottom, motor, delay, brake), error);
            }
            for (double motor = 0.004; motor < 0.15; motor *= 1.25)
            {
                for (double delay = 0; delay <= 0.014; delay += 0.002)
                {
                    foreach (double brake in (double[])[0.1, 1, 2, 4, 8, 16])
                        Try(motor, delay, brake);
                }
            }
            double motorStep = 1.12, delayStep = 0.001, brakeStep = 1.4;
            for (int round = 0; round < 12; round++)
            {
                (_, double motor, double delay, double brake) = best;
                foreach (double m in (double[])[motor / motorStep, motor, motor * motorStep])
                {
                    foreach (double t in (double[])[Math.Max(0, delay - delayStep), delay, delay + delayStep])
                    {
                        foreach (double b in (double[])[brake / brakeStep, brake, brake * brakeStep])
                            Try(m, t, b);
                    }
                }
                (motorStep, delayStep, brakeStep) = (Math.Pow(motorStep, 0.8), delayStep * 0.8, Math.Pow(brakeStep, 0.8));
            }
            return best;
        }
    }
}
