namespace Overshoot.Core.Logs;

/// <summary>
/// Things worth telling the user about a log that could still be opened.
/// The library only names the problem. The app turns it into English, German or French.
/// </summary>
public enum NoticeCode
{
    /// <summary>No PIDs or filter settings in the file.</summary>
    NoSettings,

    /// <summary>{0} rows had the wrong number of values and were skipped.</summary>
    MalformedRowsSkipped,

    /// <summary>{0} places in a raw log were damaged and skipped.</summary>
    DamagedPlaces,

    /// <summary>{0} recordings in the file contain no flight data.</summary>
    EmptyRecordings,

    /// <summary>{0} rows went backwards in time and were skipped.</summary>
    TimeNotIncreasing,

    /// <summary>{0} interruptions with {1} seconds of missing data in total.</summary>
    TimeGaps,

    /// <summary>{0} single values could not be read and are shown as gaps.</summary>
    UnreadableValues,

    /// <summary>The columns {0} contain text and are not shown.</summary>
    TextColumnsSkipped,

    /// <summary>The settings say {0} samples per second, but the time column says {1}.</summary>
    SampleRateMismatch,

    /// <summary>gyro_scale is {0}, so the gyro values are not in degrees per second.</summary>
    GyroNotInDegrees,
}

/// <summary>A notice together with the numbers that belong in its text.</summary>
public sealed record LogNotice(NoticeCode Code, params object[] Values);

/// <summary>Reasons why a file cannot be opened at all.</summary>
public enum LogErrorCode
{
    EmptyFile,
    NotABlackboxCsv,
    NotABlackboxLog,
    NoData,

    /// <summary>The raw log stores numbers in a way that we do not know.</summary>
    UnknownEncoding,
}

/// <summary>Thrown when a file cannot be opened. The app shows a translated text for the code.</summary>
public sealed class LogReadException(LogErrorCode code, string sourceName)
    : Exception($"{sourceName}: {code}")
{
    public LogErrorCode Code { get; } = code;

    public string SourceName { get; } = sourceName;
}
