using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;

namespace Overshoot.Core.Guide;

public enum EffectKind { Bounce, Delay, Wind, Propwash, Reserve, MotorNoise }

public enum EffectLevel { Same, Better, Worse, Danger }

/// <summary>One thing the pilot would notice.</summary>
/// <param name="Now">Bounce is a share, delay is in seconds, wind and propwash are "how much is left", reserve is in degrees.</param>
public sealed record Effect(EffectKind Kind, double Now, double New, EffectLevel Level);

/// <summary>What could happen on one axis with other PIDs.</summary>
/// <param name="IsDangerous">The quad could start to shake by itself. Nobody should fly this.</param>
/// <param name="IsRisky">It would probably fly, but something gets clearly worse or the prediction is uncertain.</param>
/// <param name="IsFar">The values are far away from the flight, where the model learned nothing.</param>
public sealed record WhatIf(LoopPrediction Now, LoopPrediction New, IReadOnlyList<Effect> Effects, bool IsDangerous, bool IsRisky, bool IsFar)
{
    /// <summary>Not worse than now, but the quad is still closer to shaking by itself than it should be.</summary>
    public bool IsStillLow => Effects.First(effect => effect.Kind == EffectKind.Reserve).New < GoodReserve;

    /// <summary>Usual limits from control engineering: 45 degrees are comfortable, below 30 a loop swings for a long time.</summary>
    public const double GoodReserve = 45, DangerousReserve = 30;

    /// <summary>
    /// A part of the flight contains less data, so its model is less exact. Only a very small reserve counts as dangerous there,
    /// everything else makes the change risky.
    /// </summary>
    private const double DangerousReserveInPart = 15;

    /// <summary>Wind and drift are slow, propwash is faster. In hertz.</summary>
    private static readonly double[] WindHz = [0.2, 0.3, 0.5, 0.8, 1.2], PropwashHz = [10, 15, 20, 25, 30, 35, 40];

    /// <summary>A change of more than 30 % is far away from the flight.</summary>
    public const double FarChange = 0.3;

    /// <param name="models">The model of the whole flight first, then models of its parts. They show how certain the result is.</param>
    /// <param name="noiseD">Noise in the D-term now, or null if unknown.</param>
    public static WhatIf Calculate(IReadOnlyList<QuadModelFit> models, GainFactors factors, double? noiseD)
    {
        QuadModelFit main = models[0];
        var flown = new GainFactors();
        LoopPrediction now = main.Predict(flown), next = main.Predict(factors);
        // 180 = the loop is so weak that it never gets into the critical range. 0 = it shakes by itself.
        static double Reserve(QuadModelFit model, GainFactors k) => model.Judge(k) is var (reserve, _, isStable) && isStable ? reserve ?? 180 : 0;
        double reserveNow = Reserve(main, flown), reserveNew = Reserve(main, factors);
        double lowestNow = models.Min(model => Reserve(model, flown)), lowestNew = models.Min(model => Reserve(model, factors));
        bool isDangerous = reserveNew < DangerousReserve && reserveNew < reserveNow - 0.5 || lowestNew < DangerousReserveInPart && lowestNew < lowestNow - 0.5;

        var effects = new List<Effect>
        {
            Compare(EffectKind.Bounce, now.Overshoot, next.Overshoot, 0.02),
            Compare(EffectKind.Delay, now.Delay, next.Delay, 0.0007),
            Compare(EffectKind.Wind, Left(main, flown, WindHz), Left(main, factors, WindHz), 0.05 * Left(main, flown, WindHz)),
            Compare(EffectKind.Propwash, Left(main, flown, PropwashHz), Left(main, factors, PropwashHz), 0.03 * Left(main, flown, PropwashHz)),
            Compare(EffectKind.Reserve, -reserveNow, -reserveNew, 2) with { Now = reserveNow, New = reserveNew },
        };
        if (noiseD is { } noise && main.GainD > 0)
            effects.Add(Compare(EffectKind.MotorNoise, noise, noise * factors.D, 0.05 * noise));
        if (isDangerous)
        {
            int index = effects.FindIndex(effect => effect.Kind == EffectKind.Reserve);
            effects[index] = effects[index] with { Level = EffectLevel.Danger };
        }

        bool isFar = new[] { factors.P, factors.I, factors.D, factors.F }.Any(factor => Math.Abs(factor - 1) > FarChange + 1e-9);
        bool isRisky = isFar || lowestNew < GoodReserve && lowestNew < lowestNow - 2
            || noiseD * factors.D > TuningHints.DTermNoiseLimit && factors.D > 1;
        return new WhatIf(now, next, effects, isDangerous, isRisky, isFar);
    }

    /// <summary>For all these values, less is better.</summary>
    private static Effect Compare(EffectKind kind, double now, double next, double smallest) =>
        new(kind, now, next, Math.Abs(next - now) < smallest ? EffectLevel.Same : next < now ? EffectLevel.Better : EffectLevel.Worse);

    /// <summary>How much of a disturbance is left on average at these frequencies.</summary>
    private static double Left(QuadModelFit model, GainFactors k, double[] frequencies) =>
        Math.Exp(frequencies.Average(hz => Math.Log(model.Disturbance(hz, k)))); // every frequency counts the same, also the quiet ones
}
