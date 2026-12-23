using System.Text;
using Overshoot.Core.Analysis;
using Overshoot.Core.Demo;
using Overshoot.Core.Guide;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

/// <summary>Uses simulated flights, because there we know how the quad really is and can fly it again with other PIDs.</summary>
public class TuneFinderTests
{
    internal static FlightLog Fly(SyntheticLog.Flight flight, double seconds = SyntheticLog.DurationSeconds)
    {
        var text = new StringBuilder();
        SyntheticLog.AppendFlight(text, flight, seconds);
        return CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString())), "test.csv")[0];
    }

    private static QuadModelFit Learn(FlightLog log, Axis axis = Axis.Roll) => QuadModelFit.Calculate(log, axis, StepResponse.Calculate(log, axis));

    [Fact]
    public void The_quad_is_recognised_from_normal_flying()
    {
        foreach (FlightLog log in TestLogs.Demo)
        {
            QuadModelFit fit = Learn(log);
            Assert.Equal(FitStatus.Ok, fit.Status);
            Assert.Equal(SyntheticLog.Strength, fit.Strength, 8.0);
            Assert.Equal(SyntheticLog.MotorTime, fit.MotorTime, 0.003);
            Assert.InRange(fit.PureDelay, SyntheticLog.PureDelay - 0.001, SyntheticLog.PureDelay + 0.002); // recording adds a little
            Assert.InRange(fit.Mismatch!.Value, 0, 0.02);
            // The I-term pauses during flicks, but in calm flight it has its full strength.
            Assert.Equal(80 * Overshoot.Core.Simulation.PidSimulator.ScaleI, fit.CalmGainI, 2.0);
        }
    }

    [Theory]
    [InlineData(45, 14, 45, 40)] // only more D
    [InlineData(45, 14, 38, 14)] // only less P
    [InlineData(45, 40, 55, 40)] // only more P
    [InlineData(35, 30, 50, 45)] // both
    public void Prediction_matches_a_real_flight_with_the_new_PIDs(double p1, double d1, double p2, double d2)
    {
        var first = new SyntheticLog.Flight("SYNTHETIC before", 5) { P = p1, I = p1 * 1.8, D = d1 };
        QuadModelFit fit = Learn(Fly(first));
        LoopPrediction predicted = fit.Predict(new GainFactors(p2 / p1, p2 / p1, d2 / d1));
        StepResponseResult real = StepResponse.Calculate(Fly(first with { Seed = 6, P = p2, I = p2 * 1.8, D = d2 }), Axis.Roll);
        Assert.Equal(real.Overshoot!.Value, predicted.Overshoot, 0.05);
        Assert.Equal(real.Delay!.Value, predicted.Delay, 0.002);
    }

    [Fact]
    public void A_real_flick_is_replayed_with_other_PIDs()
    {
        // Both flights have the same stick moves (same seed), so the prediction can be compared with what really happened.
        var before = new SyntheticLog.Flight("SYNTHETIC before", 5) { P = 60, I = 80, D = 10 };
        FlightLog first = Fly(before), second = Fly(before with { P = 50, I = 67, D = 25 });
        QuadModelFit fit = Learn(first);
        FlickReplay old = FlickReplay.Find(first, Axis.Roll)!, real = FlickReplay.Find(second, Axis.Roll)!;
        Assert.Equal(old.Start, real.Start, 0.002);
        double size = old.Setpoint.Max() - old.Setpoint.Min();
        Assert.True(size > 200);
        double Error(double[] a, double[] b) => Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Average()) / size;
        Assert.InRange(Error(old.Predict(fit.Predict(new GainFactors())), old.Gyro), 0, 0.03);
        double[] predicted = old.Predict(fit.Predict(new GainFactors(50 / 60.0, 67 / 80.0, 2.5)));
        Assert.InRange(Error(predicted, real.Gyro), 0, 0.03);
        Assert.True(Error(old.Gyro, real.Gyro) > 2 * Error(predicted, real.Gyro)); // the prediction is worth more than "nothing changes"
        Assert.Null(FlickReplay.Find(TestLogs.Make(1000, 5, new() { ["setpoint[0]"] = _ => 0, ["gyroADC[0]"] = _ => 0 }), Axis.Roll));
    }

    [Fact]
    public void Consequences_are_named_in_the_right_direction()
    {
        QuadModelFit[] models = [Learn(TestLogs.Demo[1])];
        EffectLevel Level(WhatIf answer, EffectKind kind) => answer.Effects.Single(effect => effect.Kind == kind).Level;
        WhatIf same = WhatIf.Calculate(models, new GainFactors(), 4);
        Assert.All(same.Effects, effect => Assert.Equal(EffectLevel.Same, effect.Level));
        Assert.False(same.IsDangerous || same.IsRisky);

        WhatIf moreD = WhatIf.Calculate(models, new GainFactors(D: 1.3), 4);
        Assert.Equal((EffectLevel.Better, EffectLevel.Better, EffectLevel.Worse), (Level(moreD, EffectKind.Bounce), Level(moreD, EffectKind.Reserve), Level(moreD, EffectKind.MotorNoise)));
        WhatIf lessI = WhatIf.Calculate(models, new GainFactors(I: 0.7), 4);
        Assert.Equal(EffectLevel.Worse, Level(lessI, EffectKind.Wind));
        WhatIf wild = WhatIf.Calculate(models, new GainFactors(P: 2, D: 0.4), 4);
        Assert.True(wild.IsDangerous && wild.IsFar);
        Assert.DoesNotContain(WhatIf.Calculate(models, new GainFactors(), null).Effects, effect => effect.Kind == EffectKind.MotorNoise);
    }

    [Fact]
    public void Too_much_P_is_recognised_as_unstable()
    {
        QuadModelFit fit = Learn(TestLogs.Demo[0]);
        Assert.True(fit.Judge(new GainFactors()).IsStable);
        Assert.False(fit.Judge(new GainFactors(P: 12, I: 12)).IsStable);
        Assert.True(fit.Judge(new GainFactors(P: 2, I: 2)).Reserve < fit.Judge(new GainFactors()).Reserve);
    }

    private static TuneSuggestion Suggest(FlightLog log, TuneGoal goal = TuneGoal.Balanced, double noiseD = 2) =>
        TuneFinder.Find([Learn(log)], goal, noiseD, TuningHints.DTermNoiseLimit);

    [Fact]
    public void Bouncy_quad_gets_more_D_in_small_steps_until_it_is_calm()
    {
        SyntheticLog.Flight flight = SyntheticLog.Bouncy with { Vibration = [1, 1, 1, 1] };
        double first = StepResponse.Calculate(Fly(flight), Axis.Roll).Overshoot!.Value;
        for (int round = 0; round < 6; round++)
        {
            TuneSuggestion suggestion = Suggest(Fly(flight with { Seed = round }));
            if (!suggestion.IsChange)
                break;
            Assert.InRange(suggestion.Step.D, 1 - TuneFinder.LargestStep - 0.001, 1 + TuneFinder.LargestStep + 0.001);
            Assert.InRange(suggestion.Step.P, 1 - TuneFinder.LargestStep - 0.001, 1 + TuneFinder.LargestStep + 0.001);
            flight = flight with { P = Math.Round(flight.P * suggestion.Step.P), I = Math.Round(flight.I * suggestion.Step.I), D = Math.Round(flight.D * suggestion.Step.D) };
        }
        double last = StepResponse.Calculate(Fly(flight), Axis.Roll).Overshoot!.Value;
        Assert.True(flight.D > SyntheticLog.Bouncy.D && flight.P <= SyntheticLog.Bouncy.P);
        Assert.True(first > 0.3 && last < 0.2, $"{first:0.00} → {last:0.00} with P {flight.P}, D {flight.D}");
    }

    [Fact]
    public void Sharp_gives_more_P_than_calm_and_a_noisy_D_term_gets_no_more_D()
    {
        Assert.True(Suggest(TestLogs.Demo[0], TuneGoal.Sharp).Target.P > Suggest(TestLogs.Demo[0], TuneGoal.Calm).Target.P);
        Assert.InRange(Suggest(TestLogs.Demo[1], noiseD: 15).Target.D, 0, 1);
    }

    [Fact]
    public void Nothing_is_predicted_without_stick_movement_or_fields()
    {
        FlightLog log = TestLogs.Make(1000, 30, new() { ["setpoint[0]"] = _ => 0, ["gyroADC[0]"] = _ => 0, ["axisP[0]"] = _ => 0, ["axisI[0]"] = _ => 0 });
        Assert.Equal(FitStatus.NotEnoughData, Learn(log).Status);
        QuadModelFit missing = Learn(TestLogs.Make(1000, 30, new() { ["gyroADC[0]"] = _ => 0 }));
        Assert.Equal(FitStatus.MissingField, missing.Status);
        Assert.Contains("axisP[0]", missing.MissingFields);
    }

    [Fact]
    public void A_gyro_that_has_nothing_to_do_with_the_PIDs_is_refused()
    {
        var random = new Random(1);
        double Sticks(double t) => 200 * Math.Sign(Math.Sin(t * 5.3)) * Math.Max(0, Math.Sin(t * 1.1));
        FlightLog log = TestLogs.Make(1000, 40, new()
        {
            ["setpoint[0]"] = Sticks, ["gyroADC[0]"] = t => Sticks(t - 0.01), ["axisP[0]"] = _ => random.NextDouble() * 100, ["axisI[0]"] = _ => random.NextDouble() * 10,
        });
        Assert.NotEqual(FitStatus.Ok, Learn(log).Status);
    }
}
