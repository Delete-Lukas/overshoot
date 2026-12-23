namespace Overshoot.Core.Logs;

/// <summary>
/// One flight, fully loaded into memory. Every field (for example "gyroADC[0]") is a
/// column of numbers, and all columns have the same length as <see cref="Time"/>.
/// </summary>
public sealed class FlightLog
{
    /// <summary>Name of the file the flight came from.</summary>
    public required string SourceName { get; init; }

    /// <summary>1 for the first flight in the file, 2 for the second and so on.</summary>
    public required int FlightNumber { get; init; }

    /// <summary>Time of every sample in seconds. The first sample is always at 0.</summary>
    public required double[] Time { get; init; }

    /// <summary>All number columns, by field name. A missing value is stored as NaN.</summary>
    public required IReadOnlyDictionary<string, float[]> Fields { get; init; }

    /// <summary>Settings from the log header. Can be empty, because some CSV files have none.</summary>
    public required LogSettings Settings { get; init; }

    /// <summary>Samples per second, measured from the time column.</summary>
    public required double SampleRate { get; init; }

    /// <summary>Everything the user should know about problems in this log.</summary>
    public required IReadOnlyList<LogNotice> Notices { get; init; }

    /// <summary>True for computer-made logs. The app must always show this clearly.</summary>
    public bool IsSynthetic => Settings.Get(LogSettings.SyntheticKey) == "1";

    /// <summary>What happened during the flight, for example a changed flight mode. Only raw logs contain this.</summary>
    public IReadOnlyList<FlightEvent> Events { get; init; } = [];

    public int SampleCount => Time.Length;

    public double Duration => Time[^1];

    /// <summary>Returns the column, or null if this log does not contain it.</summary>
    public float[]? Get(string fieldName) => Fields.GetValueOrDefault(fieldName);

    /// <summary>The same flight with one more notice.</summary>
    internal FlightLog With(LogNotice notice) => new()
    {
        SourceName = SourceName,
        FlightNumber = FlightNumber,
        Time = Time,
        Fields = Fields,
        Settings = Settings,
        SampleRate = SampleRate,
        Notices = [.. Notices, notice],
        Events = Events,
    };
}

public enum FlightEventKind { Armed, Disarmed, AngleMode, HorizonMode, ModeChanged }

/// <param name="Time">Seconds since the start of the log.</param>
public sealed record FlightEvent(double Time, FlightEventKind Kind);
