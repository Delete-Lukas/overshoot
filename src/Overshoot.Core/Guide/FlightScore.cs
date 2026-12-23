using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Guide;

/// <summary>
/// One number for a flight, only to sort flights of the same quad. It starts at 100 and loses points for everything that is worse than
/// the good range. The weights are our choice and not a standard, so the page shows all values next to it.
/// </summary>
/// <param name="Points">0 to 100, or null if roll or pitch could not be measured.</param>
public sealed record FlightScore(int? Points)
{
    public static FlightScore Calculate(FlightAnalysis flight)
    {
        StepResponseResult[] steps = [.. flight.Steps.Take(2)];
        if (steps.Any(step => step.Overshoot is null || step.Delay is null))
            return new FlightScore((int?)null);

        double lost = 0;
        foreach (StepResponseResult step in steps)
        {
            lost += Math.Clamp((step.Overshoot!.Value - FlightComparison.GoodOvershoot) * 100, 0, 25);
            lost += Math.Clamp((step.Delay!.Value - FlightComparison.GoodDelay) * 1000, 0, 15);
        }
        double noise = flight.Noise.Take(2).Max(axis => axis.Filtered?.Rms(TuningHints.NoiseStartsAtHz, double.MaxValue) ?? 0);
        lost += Math.Clamp((noise - FilterFinder.GoodGyroNoise) * 4, 0, 20);
        lost += Math.Clamp((flight.Propwash?.Typical ?? 0) - PropwashReport.Little, 0, 20);
        lost += Math.Clamp((flight.MotorLimitShare ?? 0) * 200, 0, 10);
        if (flight.Motors?.Suspect is not null)
            lost += 15;
        return new FlightScore((int)Math.Round(Math.Max(0, 100 - lost)));
    }
}
