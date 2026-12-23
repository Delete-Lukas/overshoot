using System.Globalization;

namespace Overshoot.Core.Logs;

/// <summary>Writes a flight as a table for other programs, for example Excel. Overshoot can open it again.</summary>
public static class CsvExport
{
    public static void Write(TextWriter file, FlightLog log, (double Start, double End)? range = null, CancellationToken cancel = default)
    {
        file.Write($"\"{LogSettings.UsualUnitsKey}\",\"1\"\n");
        foreach ((string key, string value) in log.Settings.All)
        {
            if (key != LogSettings.UsualUnitsKey)
                file.Write($"\"{Clean(key)}\",\"{Clean(value)}\"\n");
        }
        (string Name, float[] Values)[] columns = [.. log.Fields.Where(field => field.Key is not ("loopIteration" or "time")).Select(field => (field.Key, field.Value))];
        file.Write("\"loopIteration\",\"time\"");
        foreach ((string name, _) in columns)
            file.Write($",\"{Clean(name)}\"");
        file.Write('\n');

        int first = range is { } r ? SampleTiming.IndexAt(log.Time, r.Start) : 0;
        int last = range is { } q ? SampleTiming.IndexAt(log.Time, q.End) : log.SampleCount - 1;
        for (int i = first; i <= last; i++)
        {
            if (i % 4096 == 0)
                cancel.ThrowIfCancellationRequested();
            file.Write(string.Create(CultureInfo.InvariantCulture, $"{i - first},{Math.Round(log.Time[i] * 1e6)}"));
            foreach ((_, float[] values) in columns)
            {
                file.Write(',');
                // An empty cell means "no value".
                if (float.IsFinite(values[i]))
                    file.Write(values[i].ToString("0.####", CultureInfo.InvariantCulture));
            }
            file.Write('\n');
        }
    }

    private static string Clean(string text) => text.Replace("\"", "\"\"");
}
