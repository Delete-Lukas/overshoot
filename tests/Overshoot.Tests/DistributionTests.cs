using Overshoot.Core.Analysis;

namespace Overshoot.Tests;

public class DistributionTests
{
    [Theory]
    [InlineData(-100, 100)]
    [InlineData(-7, 950)]
    [InlineData(0, 3)]
    public void Whole_numbers_are_spread_evenly(double low, double high)
    {
        (double from, double to, int steps) = Distribution.WholeNumberSteps(low, high, 100);
        Assert.True(from < low && to > high && steps <= 102);
        double width = (to - from) / steps;
        int[] counts = new int[steps];
        for (int value = (int)Math.Ceiling(from); value < to; value++)
            counts[(int)((value - from) / width)]++;
        Assert.Single(counts.Distinct()); // no step gets more numbers than another
        Assert.Equal(0, (from + width / 2) % width, 9); // 0 is in the middle of a step
    }
}
