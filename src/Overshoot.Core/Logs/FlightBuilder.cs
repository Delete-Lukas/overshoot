namespace Overshoot.Core.Logs;

/// <summary>
/// Collects the samples of one flight and turns them into a <see cref="FlightLog"/>.
/// Used by both the CSV reader and the raw log reader, so both report problems in the same way.
/// </summary>
internal sealed class FlightBuilder
{
    private readonly string _sourceName;
    private readonly int _flightNumber;
    private readonly LogSettings _settings;
    private readonly string[] _names;
    private readonly int _timeColumn;
    private readonly List<double> _time = [];
    private readonly List<float>[] _columns;
    private readonly int[] _unreadable;
    private double _firstTime;
    private int _rowsBackInTime;

    public FlightBuilder(string sourceName, int flightNumber, LogSettings settings, string[] names, int timeColumn)
    {
        _sourceName = sourceName;
        _flightNumber = flightNumber;
        _settings = settings;
        _names = names;
        _timeColumn = timeColumn;
        _columns = [.. names.Select(_ => new List<float>())];
        _unreadable = new int[names.Length];
    }

    public List<FlightEvent> Events { get; } = [];

    /// <summary>Time of the newest sample.</summary>
    public double LastTime => _time.Count > 0 ? _time[^1] : 0;

    /// <summary>Rows with the wrong number of values.</summary>
    public int MalformedRows { get; set; }

    /// <summary>Damaged places in a raw log that had to be skipped.</summary>
    public int DamagedPlaces { get; set; }

    /// <summary>
    /// Starts a new sample. Returns false if the time does not move forward; then the sample must be left out.
    /// Otherwise one value must follow for every column.
    /// </summary>
    public bool TryStartSample(double seconds)
    {
        if (_time.Count == 0)
        {
            _firstTime = seconds;
        }
        else if (seconds - _firstTime <= _time[^1])
        {
            _rowsBackInTime++;
            return false;
        }
        _time.Add(seconds - _firstTime);
        return true;
    }

    public void AddValue(int column, float value) => _columns[column].Add(value);

    /// <summary>A value that is there but is not a number.</summary>
    public void AddUnreadable(int column)
    {
        _unreadable[column]++;
        _columns[column].Add(float.NaN);
    }

    /// <summary>Returns null if there are not enough samples to be a flight.</summary>
    public FlightLog? Build()
    {
        if (_time.Count < 2)
            return null;

        var notices = new List<LogNotice>();
        var fields = new Dictionary<string, float[]>();
        var textColumns = new List<string>();
        int unreadableValues = 0;

        for (int i = 0; i < _names.Length; i++)
        {
            if (i == _timeColumn || _names[i].Length == 0)
                continue;
            if (_unreadable[i] > _time.Count / 2)
            {
                textColumns.Add(_names[i]);
                continue;
            }
            unreadableValues += _unreadable[i];
            float[] values = [.. _columns[i]];
            if (!Array.TrueForAll(values, float.IsNaN))
                fields.TryAdd(_names[i], values);
        }

        UseUsualUnits(fields);
        double[] time = [.. _time];
        SampleTiming.Result timing = SampleTiming.Measure(time);

        if (_settings.Count == 0)
            notices.Add(new LogNotice(NoticeCode.NoSettings));
        if (MalformedRows > 0)
            notices.Add(new LogNotice(NoticeCode.MalformedRowsSkipped, MalformedRows));
        if (DamagedPlaces > 0)
            notices.Add(new LogNotice(NoticeCode.DamagedPlaces, DamagedPlaces));
        if (_rowsBackInTime > 0)
            notices.Add(new LogNotice(NoticeCode.TimeNotIncreasing, _rowsBackInTime));
        if (timing.GapCount > 0)
            notices.Add(new LogNotice(NoticeCode.TimeGaps, timing.GapCount, timing.GapSeconds));
        if (unreadableValues > 0)
            notices.Add(new LogNotice(NoticeCode.UnreadableValues, unreadableValues));
        if (textColumns.Count > 0)
            notices.Add(new LogNotice(NoticeCode.TextColumnsSkipped, string.Join(", ", textColumns)));
        if (_settings.ExpectedSampleRate is { } expected && Math.Abs(expected - timing.SampleRate) > 0.1 * expected)
            notices.Add(new LogNotice(NoticeCode.SampleRateMismatch, expected, timing.SampleRate));
        if (_settings.GyroScale is { } scale && Math.Abs(scale - 1) > 1e-6)
            notices.Add(new LogNotice(NoticeCode.GyroNotInDegrees, scale));

        return new FlightLog
        {
            SourceName = _sourceName,
            FlightNumber = _flightNumber,
            Time = time,
            Fields = fields,
            Settings = _settings,
            SampleRate = timing.SampleRate,
            Notices = notices,
            Events = Events,
        };
    }

    /// <summary>
    /// Betaflight can store some values in other units. Here they are converted back, so all logs can be compared:
    /// "blackbox_high_resolution" stores them ten times larger, and since 2026.12 "rc_command_scale" is the value of a full stick
    /// (before, a full stick was 500, and the throttle went from 1000 to 2000).
    /// </summary>
    private void UseUsualUnits(Dictionary<string, float[]> fields)
    {
        if (_settings.Get(LogSettings.UsualUnitsKey) == "1")
            return;
        float resolution = _settings.GetNumber("blackbox_high_resolution") == 1 ? 10 : 1;
        float? stickScale = _settings.GetNumber("rc_command_scale") is > 0 and var number ? (float)number : null;
        for (int i = 0; i < 4; i++)
        {
            string[] names = i < 3 ? [$"gyroADC[{i}]", $"gyroUnfilt[{i}]", $"setpoint[{i}]", $"rcCommand[{i}]"] : ["rcCommand[3]"];
            foreach (string name in names)
            {
                if (resolution != 1 && fields.TryGetValue(name, out float[]? values))
                    fields[name] = Array.ConvertAll(values, value => value / resolution);
            }
            if (stickScale is { } scale && fields.TryGetValue($"rcCommand[{i}]", out float[]? sticks))
                fields[$"rcCommand[{i}]"] = Array.ConvertAll(sticks, value => i < 3 ? value / scale * 500 : 1000 + value / scale * 1000);
        }
    }
}
