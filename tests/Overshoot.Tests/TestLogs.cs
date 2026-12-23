using System.Text;
using Overshoot.Core.Demo;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

/// <summary>Logs that several tests use.</summary>
internal static class TestLogs
{
    public static readonly IReadOnlyList<FlightLog> Demo =
        CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticLog.CreateCsv())), SyntheticLog.FileName);

    public static FlightLog Make(double rate, double seconds, Dictionary<string, Func<double, double>> fields, params (string Key, string Value)[] settings)
    {
        double[] time = [.. Enumerable.Range(0, (int)(rate * seconds)).Select(i => i / rate)];
        var allSettings = new LogSettings();
        foreach ((string key, string value) in settings)
            allSettings.Set(key, value);
        return new FlightLog
        {
            SourceName = "test", FlightNumber = 1, Time = time, SampleRate = rate, Settings = allSettings, Notices = [],
            Fields = fields.ToDictionary(field => field.Key, field => Array.ConvertAll(time, t => (float)field.Value(t))),
        };
    }
}
