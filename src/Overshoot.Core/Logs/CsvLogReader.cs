using System.Globalization;
using System.Text;

namespace Overshoot.Core.Logs;

/// <summary>
/// Reads blackbox CSV files. It understands two layouts:
/// <list type="bullet">
/// <item>settings first ("rollPID","45,80,40"), then the column names, then the numbers</item>
/// <item>column names in the first line, then the numbers, without any settings</item>
/// </list>
/// If a second block of settings or column names follows, it becomes a second flight.
/// </summary>
public static class CsvLogReader
{
    /// <summary>A real log names its columns early. After this many lines we stop looking.</summary>
    private const int MaxLinesBeforeColumnNames = 5000;

    private const int CheckCancelEveryRows = 4096;

    /// <param name="stream">The file content.</param>
    /// <param name="sourceName">File name, shown to the user.</param>
    /// <param name="progress">Gets values from 0 to 1.</param>
    /// <param name="cancel">Stops reading when the user presses cancel.</param>
    /// <exception cref="LogReadException">The file is not a readable blackbox CSV.</exception>
    public static IReadOnlyList<FlightLog> Read(
        Stream stream, string sourceName, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1 << 16, leaveOpen: true);

        var flights = new List<FlightLog>();
        var cells = new List<Range>();
        var settings = new LogSettings();
        CsvFlight? flight = null;
        char separator = ',';
        long lineCount = 0;
        int linesBeforeColumnNames = 0;

        while (reader.ReadLine() is { } line)
        {
            if (++lineCount % CheckCancelEveryRows == 0)
            {
                cancel.ThrowIfCancellationRequested();
                if (stream.CanSeek && stream.Length > 0)
                    progress?.Report((double)stream.Position / stream.Length);
            }

            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (flight is not null)
            {
                SplitCells(line, separator, cells);
                if (!StartsNewSection(line, cells))
                {
                    flight.AddRow(line, cells);
                    continue;
                }

                // Settings or column names after the numbers: the next flight begins here.
                AddIfNotEmpty(flights, flight);
                flight = null;
                settings = new LogSettings();
                linesBeforeColumnNames = 0;
            }

            if (++linesBeforeColumnNames > MaxLinesBeforeColumnNames || line.Contains('\0'))
                throw new LogReadException(LogErrorCode.NotABlackboxCsv, sourceName);

            // Spreadsheet programs with Swiss or German settings save CSV files with semicolons.
            // The values may contain commas, so the first separator in the line decides.
            separator = line.AsSpan().IndexOfAny(',', ';') is var first and >= 0 ? line[first] : ',';
            SplitCells(line, separator, cells);

            if (IsColumnNames(line, cells))
            {
                flight = new CsvFlight(sourceName, flights.Count + 1, settings, line, cells);
            }
            else if (cells.Count >= 2)
            {
                // Everything after the key is the value, also when it contains commas itself.
                string key = line[cells[0]].Trim();
                string value = string.Join(',', cells.Skip(1).Select(cell => line[cell].Trim()));
                if (key.Length > 0)
                    settings.Set(key, value);
            }
        }

        if (flight is not null)
            AddIfNotEmpty(flights, flight);

        cancel.ThrowIfCancellationRequested();
        progress?.Report(1);

        if (lineCount == 0)
            throw new LogReadException(LogErrorCode.EmptyFile, sourceName);
        if (flights.Count == 0)
            throw new LogReadException(flight is null ? LogErrorCode.NotABlackboxCsv : LogErrorCode.NoData, sourceName);
        return flights;
    }

    private static void AddIfNotEmpty(List<FlightLog> flights, CsvFlight flight)
    {
        if (flight.Build() is { } log)
            flights.Add(log);
    }

    /// <summary>Column names of a blackbox log always include a time column.</summary>
    private static bool IsColumnNames(string line, List<Range> cells)
    {
        if (cells.Count < 3)
            return false;
        foreach (Range cell in cells)
        {
            if (SplitUnit(line[cell]).Name == "time")
                return true;
        }
        return false;
    }

    private static bool StartsNewSection(string line, List<Range> cells)
    {
        char first = line.AsSpan().TrimStart()[0];
        if (char.IsAsciiDigit(first) || first is '-' or '.')
            return false;
        return IsColumnNames(line, cells) || (first == '"' && cells.Count == 2);
    }

    /// <summary>Splits "vbatLatest (V)" into the name "vbatLatest" and the unit "V".</summary>
    private static (string Name, string? Unit) SplitUnit(string cell)
    {
        string text = cell.Trim();
        int open = text.IndexOf(" (", StringComparison.Ordinal);
        return open > 0 && text.EndsWith(')')
            ? (text[..open], text[(open + 2)..^1])
            : (text, null);
    }

    /// <summary>Finds the cells of a line. Separators inside quotes do not count, and the quotes are removed.</summary>
    private static void SplitCells(string line, char separator, List<Range> cells)
    {
        cells.Clear();
        int start = 0;
        while (true)
        {
            // Skip spaces, because some tools write ", " between the values.
            while (start < line.Length && line[start] == ' ')
                start++;

            int end;
            int next;
            if (start < line.Length && line[start] == '"')
            {
                int close = line.IndexOf('"', start + 1);
                if (close < 0)
                    close = line.Length;
                cells.Add((start + 1)..close);
                next = close < line.Length ? line.IndexOf(separator, close) : -1;
            }
            else
            {
                next = line.IndexOf(separator, start);
                end = next < 0 ? line.Length : next;
                cells.Add(start..end);
            }

            if (next < 0)
                return;
            start = next + 1;
        }
    }

    /// <summary>Turns the rows of one flight into numbers.</summary>
    private sealed class CsvFlight
    {
        private readonly FlightBuilder _builder;
        private readonly int _columnCount;
        private readonly int _timeColumn;
        private readonly double _timeToSeconds;

        public CsvFlight(string sourceName, int flightNumber, LogSettings settings, string line, List<Range> cells)
        {
            var columns = cells.Select(cell => SplitUnit(line[cell])).ToArray();
            string[] names = [.. columns.Select(column => column.Name)];
            _columnCount = names.Length;
            _timeColumn = Array.IndexOf(names, "time");

            // Betaflight counts time in microseconds unless the column says something else.
            _timeToSeconds = columns[_timeColumn].Unit switch { "s" => 1, "ms" => 1e-3, _ => 1e-6 };
            _builder = new FlightBuilder(sourceName, flightNumber, settings, names, _timeColumn);
        }

        public void AddRow(string line, List<Range> cells)
        {
            if (cells.Count != _columnCount || !TryParse(line.AsSpan(cells[_timeColumn]), out double time) || !double.IsFinite(time))
            {
                _builder.MalformedRows++;
                return;
            }
            if (!_builder.TryStartSample(time * _timeToSeconds))
                return;

            for (int i = 0; i < _columnCount; i++)
            {
                ReadOnlySpan<char> text = line.AsSpan(cells[i]).Trim();
                if (TryParse(text, out double value) && double.IsFinite(value))
                    _builder.AddValue(i, (float)value);
                else if (text.IsEmpty)
                    _builder.AddValue(i, float.NaN); // normal: not every field exists in every row
                else
                    _builder.AddUnreadable(i);
            }
        }

        public FlightLog? Build() => _builder.Build();

        private static bool TryParse(ReadOnlySpan<char> text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
