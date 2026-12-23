namespace Overshoot.Core.Charts;

/// <summary>
/// Makes long lines fast to draw. A screen is about 2000 pixels wide, but a log can have a million
/// samples. For every pixel column only the smallest and the largest value matter, so only these two
/// are drawn. No peak gets lost, and the picture looks the same.
/// <para>
/// To find them quickly, the smallest and largest value of every block of 32 samples is
/// remembered once at the start.
/// </para>
/// </summary>
public sealed class LineReducer
{
    private const int BlockSize = 32;

    private readonly double[] _time;
    private readonly float[] _values;

    // Position of the smallest and largest value in each block, or -1 if the block has no number.
    private readonly int[] _blockMin;
    private readonly int[] _blockMax;

    public LineReducer(double[] time, float[] values)
    {
        if (time.Length != values.Length)
            throw new ArgumentException("Time and values must have the same length.");
        _time = time;
        _values = values;

        int blocks = values.Length / BlockSize;
        _blockMin = new int[blocks];
        _blockMax = new int[blocks];
        for (int block = 0; block < blocks; block++)
        {
            int min = -1, max = -1;
            for (int i = block * BlockSize; i < (block + 1) * BlockSize; i++)
                Include(i, ref min, ref max);
            _blockMin[block] = min;
            _blockMax[block] = max;
        }
    }

    /// <summary>Smallest and largest value between two samples (both included), or null if there is no number.</summary>
    public (float Min, float Max)? Range(int first, int last)
    {
        (int min, int max) = FindExtremes(first, last);
        return min < 0 ? null : (_values[min], _values[max]);
    }

    /// <summary>
    /// Returns the points to draw between two samples (both included).
    /// Short ranges are returned completely.
    /// </summary>
    public (double[] Time, float[] Values) Reduce(int first, int last, int columns)
    {
        int count = last - first + 1;
        if (count <= columns * 2)
            return (_time[first..(last + 1)], _values[first..(last + 1)]);

        var time = new List<double>(columns * 2);
        var values = new List<float>(columns * 2);
        for (int column = 0; column < columns; column++)
        {
            int from = first + (int)((long)count * column / columns);
            int to = first + (int)((long)count * (column + 1) / columns) - 1;
            (int min, int max) = FindExtremes(from, to);
            if (min < 0)
            {
                // Only missing values here: leave a gap in the line.
                time.Add(_time[from]);
                values.Add(float.NaN);
                continue;
            }

            time.Add(_time[Math.Min(min, max)]);
            values.Add(_values[Math.Min(min, max)]);
            if (min != max)
            {
                time.Add(_time[Math.Max(min, max)]);
                values.Add(_values[Math.Max(min, max)]);
            }
        }
        return ([.. time], [.. values]);
    }

    private (int Min, int Max) FindExtremes(int first, int last)
    {
        int min = -1, max = -1;
        int i = first;
        while (i <= last)
        {
            if (i % BlockSize == 0 && i + BlockSize - 1 <= last)
            {
                int block = i / BlockSize;
                if (_blockMin[block] >= 0)
                {
                    Include(_blockMin[block], ref min, ref max);
                    Include(_blockMax[block], ref min, ref max);
                }
                i += BlockSize;
            }
            else
            {
                Include(i, ref min, ref max);
                i++;
            }
        }
        return (min, max);
    }

    private void Include(int i, ref int min, ref int max)
    {
        float value = _values[i];
        if (float.IsNaN(value))
            return;
        if (min < 0 || value < _values[min])
            min = i;
        if (max < 0 || value > _values[max])
            max = i;
    }
}
