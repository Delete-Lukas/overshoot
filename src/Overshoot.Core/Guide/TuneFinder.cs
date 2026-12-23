using Overshoot.Core.Analysis;

namespace Overshoot.Core.Guide;

/// <summary>What the pilot wants. Sharp reacts faster, calm forgives more.</summary>
public enum TuneGoal { Calm, Balanced, Sharp }

/// <param name="Reserve">Smallest phase margin in degrees.</param>
/// <param name="WorstError">Largest amplification of a disturbance.</param>
public sealed record TuneLimits(double Reserve, double WorstError, double Overshoot)
{
    /// <summary>
    /// Rules of thumb. Textbooks recommend 30° to 60° and an error peak below 2. Betaflight's standard PIDs
    /// reached about 50° in the public log that was used for checking.
    /// </summary>
    public static TuneLimits For(TuneGoal goal) => goal switch
    {
        TuneGoal.Calm => new(60, 1.7, 0.08),
        TuneGoal.Sharp => new(42, 2.2, 0.18),
        _ => new(50, 1.9, 0.12),
    };
}

/// <summary>Better PIDs for one axis, according to the learned model.</summary>
/// <param name="Target">Where the PIDs should end up.</param>
/// <param name="Step">What to change now: at most 15 %, because a model is never exactly right.</param>
/// <param name="ReachesLimits">False if no combination keeps all limits. Then the target is only the best compromise.</param>
public sealed record TuneSuggestion(GainFactors Target, GainFactors Step, bool ReachesLimits)
{
    public bool IsChange => Step != new GainFactors();

    public bool NeedsMoreSteps => Target != Step;
}

/// <summary>
/// Searches the PIDs with the learned model of the quad: as much P as possible (that keeps the quad steady in wind and propwash),
/// as long as enough reserve is left, and with as little extra D as possible (D makes motors warm).
/// </summary>
public static class TuneFinder
{
    public const double LargestStep = 0.15;

    /// <summary>Smaller changes than this are not worth a test flight.</summary>
    private const double SmallestChange = 0.06;

    /// <summary>As much as about 5 degrees of missing reserve.</summary>
    private const double NearlyGood = 0.08;

    /// <param name="models">First the model of the whole flight, then models of its parts. They show how uncertain the model is.</param>
    /// <param name="noiseD">Noise in the D-term now, or null if unknown. With much noise, more D is not suggested.</param>
    public static TuneSuggestion Find(IReadOnlyList<QuadModelFit> models, TuneGoal goal, double? noiseD, double noiseLimitD)
    {
        TuneLimits limits = TuneLimits.For(goal);
        QuadModelFit main = models[0];
        double mostD = main.GainD <= 0 ? 1 : noiseD is { } noise && noise > 0 ? Math.Clamp(noiseLimitD / noise, 1, 1.6) : 1;
        double leastD = main.GainD <= 0 ? 1 : 0.7;

        double[] now = [.. models.Select((model, i) => Violation(model, new GainFactors(), limits, i == 0 ? 0 : PartTolerance))];
        GainFactors best = new();
        double bestValue = double.NegativeInfinity;
        bool reaches = false;
        for (int p = 14; p <= 27; p++)
        {
            for (double d = leastD; d <= mostD + 1e-9; d += 0.05)
            {
                foreach (double f in main.GainF > 0 ? (double[])[1, 0.85, 0.7] : [1])
                {
                    // P and I change together, so their balance stays the same.
                    var factors = new GainFactors(p * 0.05, p * 0.05, Math.Round(d, 2), f);
                    double broken = Violation(models, now, factors, limits);
                    double value = factors.P - 0.4 * Math.Max(0, factors.D - 1) - 0.3 * (1 - f) - 0.05 * Math.Abs(factors.D - 1) - 10 * broken;
                    if (value > bestValue)
                        (best, bestValue, reaches) = (factors, value, broken == 0);
                }
            }
        }

        // A tune that is already good should not be changed again and again. The model is not exact enough for tiny improvements.
        double brokenNow = Violation(models, now, new GainFactors(), limits);
        if (brokenNow <= NearlyGood && best.P < 1 + SmallestChange)
            return new TuneSuggestion(new GainFactors(), new GainFactors(), true);
        bool isGoodNow = brokenNow == 0;
        double largest = new[] { best.P, best.D, best.F }.Max(factor => Math.Abs(factor - 1));
        if (isGoodNow && largest < SmallestChange)
            return new TuneSuggestion(new GainFactors(), new GainFactors(), true);
        return new TuneSuggestion(best, Shorten(best), reaches);
    }

    /// <summary>All factors move the same share of the way, so P and D keep fitting together.</summary>
    private static GainFactors Shorten(GainFactors target)
    {
        double largest = new[] { target.P, target.D, target.F }.Max(factor => Math.Abs(factor - 1));
        if (largest <= LargestStep)
            return target;
        double share = LargestStep / largest;
        double Part(double factor) => 1 + (factor - 1) * share;
        return new GainFactors(Part(target.P), Part(target.I), Part(target.D), Part(target.F));
    }

    /// <summary>A part of the flight contains less data, so a few degrees less reserve are accepted there.</summary>
    private const double PartTolerance = 8;

    /// <summary>0 if all limits are kept, otherwise how far they are missed.</summary>
    /// <param name="now">The same for the PIDs as flown, for each model.</param>
    private static double Violation(IReadOnlyList<QuadModelFit> models, double[] now, GainFactors factors, TuneLimits limits)
    {
        double worst = Violation(models[0], factors, limits, 0);
        // An uncertain part of the flight is no reason to change something, but a change must not make it worse.
        for (int i = 1; i < models.Count; i++)
            worst = Math.Max(worst, Violation(models[i], factors, limits, PartTolerance) - now[i]);
        // The step is only calculated if it can still matter, because it takes the most time.
        return worst > 0 ? worst : Math.Max(0, models[0].Predict(factors).Overshoot - limits.Overshoot);
    }

    private static double Violation(QuadModelFit model, GainFactors factors, TuneLimits limits, double tolerance)
    {
        (double? reserve, double error, bool isStable) = model.Judge(factors);
        return (isStable ? 0 : 1) + Math.Max(0, limits.Reserve - tolerance - (reserve ?? 180)) / 60 + Math.Max(0, error - limits.WorstError - tolerance / 20) / 2;
    }
}
