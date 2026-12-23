namespace Overshoot.Core.Logs;

/// <summary>Opens any supported log file.</summary>
public static class LogFile
{
    /// <summary>
    /// Reads all flights of a file. The content decides whether it is a raw log or a CSV file,
    /// because some tools save raw logs as .txt.
    /// </summary>
    /// <exception cref="LogReadException">The file is not a readable blackbox log.</exception>
    public static IReadOnlyList<FlightLog> Read(string path, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        string name = Path.GetFileName(path);

        // Other programs may keep the file open, for example while copying it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        var start = new byte[4096];
        int length = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        stream.Position = 0;

        bool isRaw = RawLogReader.LooksLikeRawLog(start.AsSpan(0, length))
                     || Path.GetExtension(path).ToLowerInvariant() is ".bbl" or ".bfl";
        if (!isRaw)
            return CsvLogReader.Read(stream, name, progress, cancel);

        var file = new byte[stream.Length];
        stream.ReadExactly(file);
        return RawLogReader.Read(file, name, progress, cancel);
    }
}
