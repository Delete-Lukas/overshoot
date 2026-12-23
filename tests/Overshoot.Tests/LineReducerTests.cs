using Overshoot.Core.Charts;

namespace Overshoot.Tests;

public class LineReducerTests
{
    private static (LineReducer Reducer, float[] Values) Make(int count, Func<int, float> value)
    {
        double[] time = [.. Enumerable.Range(0, count).Select(i => i * 0.001)];
        float[] values = [.. Enumerable.Range(0, count).Select(value)];
        return (new LineReducer(time, values), values);
    }

    [Fact]
    public void Range_is_the_same_as_looking_at_every_sample()
    {
        var random = new Random(1);
        (LineReducer reducer, float[] values) = Make(1000, i => i % 7 == 0 ? float.NaN : random.NextSingle());
        for (int n = 0; n < 500; n++)
        {
            int first = random.Next(0, 990);
            int last = random.Next(first + 1, 1000);
            float[] part = [.. values[first..(last + 1)].Where(v => !float.IsNaN(v))];
            Assert.Equal((part.Min(), part.Max()), reducer.Range(first, last));
        }
    }

    [Fact]
    public void A_single_peak_is_never_lost()
    {
        (LineReducer reducer, _) = Make(100_000, i => i == 54_321 ? 999 : MathF.Sin(i));
        (double[] time, float[] drawn) = reducer.Reduce(0, 99_999, 500);

        Assert.InRange(drawn.Length, 500, 1000);
        Assert.Equal(54.321, time[Array.IndexOf(drawn, 999f)], 9);
        Assert.Equal(time.Order(), time);
    }

    [Fact]
    public void Short_ranges_are_drawn_completely()
    {
        (LineReducer reducer, float[] values) = Make(1000, i => i);
        Assert.Equal(values[100..201], reducer.Reduce(100, 200, 500).Values);
    }

    [Fact]
    public void Missing_values_stay_a_gap()
    {
        (LineReducer reducer, _) = Make(10_000, i => i is >= 4000 and < 6000 ? float.NaN : 1);
        Assert.Contains(float.NaN, reducer.Reduce(0, 9999, 100).Values);
        Assert.Null(reducer.Range(4500, 5500));
    }
}
