using System.Globalization;
using System.Text;

namespace Overshoot.Core.Logs;

/// <summary>
/// Reads raw blackbox logs (.bbl, .bfl). Written from the public format description
/// "Blackbox Internals", without code from other decoders.
/// <para>
/// A log is a text header followed by small binary packets called frames. To save space, most frames
/// ("P") only contain the difference to a prediction. Every now and then a complete frame ("I") follows,
/// so reading can continue after damaged places.
/// </para>
/// </summary>
public static class RawLogReader
{
    private static readonly byte[] StartMarker = Encoding.ASCII.GetBytes("H Product:Blackbox flight data recorder");

    /// <summary>A bigger jump than this between two frames means that the frame is damaged.</summary>
    private const long LargestTimeJump = 10_000_000;
    private const long LargestIterationJump = 80_000;

    /// <summary>True if the content starts like a raw log, whatever the file is called.</summary>
    public static bool LooksLikeRawLog(ReadOnlySpan<byte> start) => start.IndexOf(StartMarker) >= 0;

    /// <exception cref="LogReadException">The file is not a readable raw log.</exception>
    public static IReadOnlyList<FlightLog> Read(
        byte[] file, string sourceName, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (file.Length == 0)
            throw new LogReadException(LogErrorCode.EmptyFile, sourceName);

        // Every recording begins with the same line of text.
        var starts = new List<int>();
        for (int at = 0; at < file.Length;)
        {
            int found = file.AsSpan(at).IndexOf(StartMarker);
            if (found < 0)
                break;
            starts.Add(at + found);
            at += found + StartMarker.Length;
        }
        if (starts.Count == 0)
            throw new LogReadException(LogErrorCode.NotABlackboxLog, sourceName);

        var flights = new List<FlightLog>();
        int empty = 0;
        for (int i = 0; i < starts.Count; i++)
        {
            int end = i + 1 < starts.Count ? starts[i + 1] : file.Length;
            var recording = new Recording(file, starts[i], end, sourceName, i + 1, progress, cancel);
            if (recording.Read() is { } flight)
                flights.Add(flight);
            else
                empty++;
        }

        progress?.Report(1);
        if (flights.Count == 0)
            throw new LogReadException(LogErrorCode.NoData, sourceName);
        if (empty > 0)
            flights[0] = flights[0].With(new LogNotice(NoticeCode.EmptyRecordings, empty));
        return flights;
    }

    /// <summary>The fields of one frame type: names, how they are predicted and how they are stored.</summary>
    private sealed class FrameDefinition
    {
        public string[] Names = [];
        public int[] Signed = [];
        public int[] Predictor = [];
        public int[] Encoding = [];
    }

    /// <summary>Decodes one recording inside the file.</summary>
    private sealed class Recording(
        byte[] data, int start, int end, string sourceName, int number, IProgress<double>? progress, CancellationToken cancel)
    {
        private readonly Dictionary<char, FrameDefinition> _frames = [];
        private readonly LogSettings _settings = new();
        private int _pos = start;

        // The current frame and the two frames before it. Predictions are made from them.
        private int[] _current = [];
        private int[] _previous = [];
        private int[] _beforePrevious = [];

        private int _iInterval = 32;
        private int _pNumerator = 1;
        private int _pDenominator = 1;
        private int _minThrottle;
        private int _minMotor;
        private int _vbatRef;
        private int _motor0 = -1;

        public FlightLog? Read()
        {
            ReadHeader();
            if (!_frames.TryGetValue('I', out FrameDefinition? intra) || !_frames.TryGetValue('P', out FrameDefinition? inter)
                || !Prepare(intra, inter))
            {
                return null;
            }

            int timeColumn = Array.IndexOf(intra.Names, "time");
            int iterationColumn = Array.IndexOf(intra.Names, "loopIteration");
            if (timeColumn < 0 || iterationColumn < 0)
                return null;

            var builder = new FlightBuilder(sourceName, number, _settings, intra.Names, timeColumn);
            bool canPredict = false;   // false until a complete frame was read
            bool hasLast = false;
            bool jumpAllowed = false;  // after an announced pause
            bool insideDamage = false;
            uint lastTime = 0;
            uint lastIteration = 0;
            long timeOffset = 0;       // the 32-bit clock starts again at zero after 71 minutes
            int frameCount = 0;

            while (_pos < end)
            {
                if (++frameCount % 4096 == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report((double)_pos / data.Length);
                }

                int frameStart = _pos;
                char type = (char)data[_pos++];
                bool ok = type switch
                {
                    'I' => ReadMainFrame(intra, isIntra: true),
                    'P' => ReadMainFrame(inter, isIntra: false),
                    'E' => ReadEvent(ref jumpAllowed, builder),
                    'S' or 'G' or 'H' => _frames.TryGetValue(type, out FrameDefinition? other) && SkipFrame(other),
                    _ => false,
                };
                if (_logEnds)
                    break;

                // The format has no checksum. A frame counts as good if another frame begins right after it.
                bool cutOff = _pos > end;
                ok = ok && !cutOff && (_pos == end || IsFrameStart(data[_pos]));

                // Without the frames before it, a P frame cannot be decoded.
                if (ok && (type == 'I' || (type == 'P' && canPredict)))
                {
                    uint time = (uint)_current[timeColumn];
                    uint iteration = (uint)_current[iterationColumn];
                    if (hasLast && !jumpAllowed)
                    {
                        long timeStep = unchecked((int)(time - lastTime));
                        long iterationStep = unchecked((int)(iteration - lastIteration));
                        ok = timeStep is >= 0 and < LargestTimeJump && iterationStep is >= 0 and < LargestIterationJump;
                    }

                    if (ok)
                    {
                        if (hasLast && time < lastTime && lastTime - time > uint.MaxValue / 2)
                            timeOffset += 1L << 32;
                        hasLast = true;
                        jumpAllowed = false;
                        insideDamage = false;
                        lastTime = time;
                        lastIteration = iteration;
                        AddSample(builder, intra, timeOffset + time);
                        Remember(isIntra: type == 'I');
                        canPredict = true;
                    }
                }

                if (!ok)
                {
                    // A frame that is cut off by the end of the file is normal: the battery was unplugged.
                    if (!cutOff && !insideDamage)
                    {
                        builder.DamagedPlaces++;
                        insideDamage = true;
                    }
                    canPredict = false;
                    _pos = frameStart + 1;
                    while (_pos < end && !IsFrameStart(data[_pos]))
                        _pos++;
                }
            }

            return builder.Build();
        }

        private bool _logEnds;

        private static bool IsFrameStart(byte value) =>
            value is (byte)'I' or (byte)'P' or (byte)'S' or (byte)'G' or (byte)'H' or (byte)'E';

        private void AddSample(FlightBuilder builder, FrameDefinition intra, long microseconds)
        {
            if (!builder.TryStartSample(microseconds * 1e-6))
                return;
            for (int i = 0; i < _current.Length; i++)
                builder.AddValue(i, intra.Signed[i] != 0 ? _current[i] : (uint)_current[i]);
        }

        /// <summary>Keeps the current frame for the next predictions.</summary>
        private void Remember(bool isIntra)
        {
            // A complete frame is the new starting point, so it takes the place of both older frames.
            if (isIntra)
                Array.Copy(_current, _beforePrevious, _current.Length);
            else
                (_beforePrevious, _previous) = (_previous, _beforePrevious);
            Array.Copy(_current, _previous, _current.Length);
        }

        // ---------- header ----------

        private void ReadHeader()
        {
            while (_pos + 1 < end && data[_pos] == 'H' && data[_pos + 1] == ' ')
            {
                int lineEnd = Array.IndexOf(data, (byte)'\n', _pos, end - _pos);
                if (lineEnd < 0)
                {
                    _pos = end;
                    return;
                }
                string line = Encoding.UTF8.GetString(data, _pos + 2, lineEnd - _pos - 2).TrimEnd('\r');
                _pos = lineEnd + 1;

                int colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;
                string key = line[..colon];
                string value = line[(colon + 1)..].Trim();
                if (!ReadFieldDefinition(key, value))
                    _settings.Set(key, value);
            }
        }

        /// <summary>Lines like "Field I encoding:1,1,0" describe the frames.</summary>
        private bool ReadFieldDefinition(string key, string value)
        {
            string[] words = key.Split(' ');
            if (words is not ["Field", { Length: 1 } type, _])
                return false;
            if (!_frames.TryGetValue(type[0], out FrameDefinition? frame))
                _frames[type[0]] = frame = new FrameDefinition();

            switch (words[2])
            {
                case "name": frame.Names = value.Split(','); break;
                case "signed": frame.Signed = ReadNumbers(value); break;
                case "predictor": frame.Predictor = ReadNumbers(value); break;
                case "encoding": frame.Encoding = ReadNumbers(value); break;
            }
            return true;
        }

        private static int[] ReadNumbers(string text) =>
            [.. text.Split(',').Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : -1)];

        /// <summary>Checks the frame descriptions and reads the settings that predictions need.</summary>
        private bool Prepare(FrameDefinition intra, FrameDefinition inter)
        {
            int count = intra.Names.Length;
            if (intra.Signed.Length == 0)
                intra.Signed = new int[count];
            if (count == 0 || intra.Signed.Length != count || intra.Predictor.Length != count || intra.Encoding.Length != count
                || inter.Predictor.Length != count || inter.Encoding.Length != count)
            {
                return false;
            }
            foreach (int encoding in _frames.Values.SelectMany(frame => frame.Encoding))
            {
                if (encoding is not (0 or 1 or 3 or 6 or 7 or 8 or 9))
                    throw new LogReadException(LogErrorCode.UnknownEncoding, sourceName);
            }

            _current = new int[count];
            _previous = new int[count];
            _beforePrevious = new int[count];
            _motor0 = Array.IndexOf(intra.Names, "motor[0]");
            _minThrottle = (int)(_settings.GetNumber("minthrottle") ?? 0);
            _vbatRef = (int)(_settings.GetNumber("vbatref") ?? 0);
            _minMotor = ReadNumbers(_settings.Get("motorOutput") ?? "0")[0];
            _iInterval = Math.Max(1, (int)(_settings.GetNumber("I interval") ?? 32));

            // "4" means every 4th loop, "1/8" means one of 8 loops.
            int[] interval = [.. (_settings.Get("P interval") ?? "1").Split('/').SelectMany(ReadNumbers)];
            (_pNumerator, _pDenominator) = interval.Length == 2 ? (interval[0], interval[1]) : (1, interval[0]);
            return _pNumerator > 0 && _pDenominator > 0;
        }

        // ---------- frames ----------

        private bool ReadMainFrame(FrameDefinition frame, bool isIntra)
        {
            Span<int> group = stackalloc int[8];
            for (int i = 0; i < _current.Length;)
            {
                int size = ReadGroup(frame.Encoding, i, group);
                if (_pos > end)
                    return false;
                for (int k = 0; k < size && i < _current.Length; k++, i++)
                    _current[i] = unchecked(group[k] + Predict(frame.Predictor[i], i, isIntra));
            }
            return true;
        }

        /// <summary>Reads a frame whose values we do not use, only to find where the next one begins.</summary>
        private bool SkipFrame(FrameDefinition frame)
        {
            Span<int> group = stackalloc int[8];
            for (int i = 0; i < frame.Encoding.Length && _pos <= end;)
                i += ReadGroup(frame.Encoding, i, group);
            return frame.Encoding.Length > 0 && _pos <= end;
        }

        private int Predict(int predictor, int field, bool isIntra) => predictor switch
        {
            1 => _previous[field],
            2 => unchecked((2 * _previous[field]) - _beforePrevious[field]),
            3 => (int)(((long)_previous[field] + _beforePrevious[field]) / 2),
            4 => _minThrottle,
            5 => _motor0 >= 0 ? _current[_motor0] : 0,
            6 => isIntra ? 0 : NextIteration(_previous[field]),
            8 => 1500,
            9 => _vbatRef,
            11 => _minMotor,
            _ => 0,
        };

        /// <summary>Not every loop is logged. This finds the next one that is, using the rule from the format description.</summary>
        private int NextIteration(int iteration)
        {
            while (true)
            {
                iteration++;
                int inCycle = iteration % _iInterval;
                if (inCycle == 0 || (inCycle + _pNumerator - 1) % _pDenominator < _pNumerator)
                    return iteration;
            }
        }

        /// <summary>Events are rare messages like "flight mode changed".</summary>
        private bool ReadEvent(ref bool jumpAllowed, FlightBuilder builder)
        {
            switch (ReadByte())
            {
                case 0:  // beep, used to sync a video
                    ReadUnsigned();
                    return true;
                case 15:
                    ReadUnsigned();
                    AddDisarmed(builder);
                    return true;
                case 13: // setting changed in flight
                    if (ReadByte() < 128)
                        ReadUnsigned();
                    else
                        _pos += 4;
                    return true;
                case 14: // logging continues after a pause
                    ReadUnsigned();
                    ReadUnsigned();
                    jumpAllowed = true;
                    return true;
                case 30: // flight mode: one bit for each switch, new state and old state
                    uint now = ReadUnsigned();
                    uint before = ReadUnsigned();
                    uint switchedOn = now & ~before;
                    if ((before & ~now & 1) != 0)
                    {
                        AddDisarmed(builder);
                        return true;
                    }
                    FlightEventKind kind = (switchedOn & 1) != 0 ? FlightEventKind.Armed
                        : (switchedOn & 2) != 0 ? FlightEventKind.AngleMode
                        : (switchedOn & 4) != 0 ? FlightEventKind.HorizonMode
                        : FlightEventKind.ModeChanged;
                    builder.Events.Add(new FlightEvent(builder.LastTime, kind));
                    return true;
                case 255:
                    _logEnds = _pos < end && data.AsSpan(_pos, end - _pos).StartsWith("End of log"u8);
                    return _logEnds;
                default:
                    return false;
            }
        }

        /// <summary>Betaflight can write two messages about the same disarming.</summary>
        private static void AddDisarmed(FlightBuilder builder)
        {
            if (builder.Events.LastOrDefault() is not { Kind: FlightEventKind.Disarmed })
                builder.Events.Add(new FlightEvent(builder.LastTime, FlightEventKind.Disarmed));
        }

        // ---------- numbers ----------

        /// <summary>Reads one value, or a group of values that are stored together. Returns how many.</summary>
        private int ReadGroup(int[] encodings, int first, Span<int> values)
        {
            switch (encodings[first])
            {
                case 0:
                    values[0] = ReadSigned();
                    return 1;
                case 1:
                    values[0] = (int)ReadUnsigned();
                    return 1;
                case 3:
                    values[0] = -SignExtend((int)(ReadUnsigned() & 0x3FFF), 14);
                    return 1;
                case 6:
                    return ReadTag8Group(encodings, first, values);
                case 7:
                    ReadThreeValues(values);
                    return 3;
                case 8:
                    ReadFourValues(values);
                    return 4;
                default: // 9: nothing is stored, because the prediction is always right
                    values[0] = 0;
                    return 1;
            }
        }

        /// <summary>Behind the end it returns 0 and moves on, so the frame is recognized as cut off.</summary>
        private int ReadByte()
        {
            if (_pos < end)
                return data[_pos++];
            _pos = end + 1;
            return 0;
        }

        /// <summary>7 bits per byte. The highest bit says that another byte follows.</summary>
        private uint ReadUnsigned()
        {
            uint result = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                int part = ReadByte();
                result |= (uint)(part & 0x7F) << shift;
                if (part < 128)
                    return result;
            }
            return 0; // more than 32 bits: damaged, the check after the frame will notice
        }

        /// <summary>"ZigZag": 0, -1, 1, -2, 2 are stored as 0, 1, 2, 3, 4.</summary>
        private int ReadSigned()
        {
            uint value = ReadUnsigned();
            return (int)(value >> 1) ^ -(int)(value & 1);
        }

        private static int SignExtend(int value, int bits) => value << (32 - bits) >> (32 - bits);

        /// <summary>One byte says which of up to 8 values are not zero. Only those follow.</summary>
        private int ReadTag8Group(int[] encodings, int first, Span<int> values)
        {
            int count = 1;
            while (count < 8 && first + count < encodings.Length && encodings[first + count] == 6)
                count++;

            // A single value is stored without the extra byte.
            if (count == 1)
            {
                values[0] = ReadSigned();
                return 1;
            }
            int present = ReadByte();
            for (int i = 0; i < count; i++)
                values[i] = ((present >> i) & 1) != 0 ? ReadSigned() : 0;
            return count;
        }

        /// <summary>Three values with 2, 4 or 6 bits each, or with 1 to 4 bytes each.</summary>
        private void ReadThreeValues(Span<int> values)
        {
            int head = ReadByte();
            switch (head >> 6)
            {
                case 0:
                    values[0] = SignExtend(head >> 4, 2);
                    values[1] = SignExtend(head >> 2, 2);
                    values[2] = SignExtend(head, 2);
                    break;
                case 1:
                    values[0] = SignExtend(head, 4);
                    int two = ReadByte();
                    values[1] = SignExtend(two >> 4, 4);
                    values[2] = SignExtend(two, 4);
                    break;
                case 2:
                    values[0] = SignExtend(head, 6);
                    values[1] = SignExtend(ReadByte(), 6);
                    values[2] = SignExtend(ReadByte(), 6);
                    break;
                default:
                    for (int i = 0; i < 3; i++)
                    {
                        int bytes = ((head >> (i * 2)) & 3) + 1;
                        int value = 0;
                        for (int b = 0; b < bytes; b++)
                            value |= ReadByte() << (b * 8);
                        values[i] = SignExtend(value, bytes * 8);
                    }
                    break;
            }
        }

        /// <summary>Four values with 0, 4, 8 or 16 bits each, packed without gaps between them.</summary>
        private void ReadFourValues(Span<int> values)
        {
            int head = ReadByte();
            int waiting = -1; // a half byte that was read but not used yet
            for (int i = 0; i < 4; i++)
            {
                int halfBytes = ((head >> (i * 2)) & 3) switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };
                int value = 0;
                for (int h = 0; h < halfBytes; h++)
                {
                    int half;
                    if (waiting >= 0)
                    {
                        half = waiting;
                        waiting = -1;
                    }
                    else
                    {
                        int both = ReadByte();
                        half = both >> 4;
                        waiting = both & 15;
                    }
                    value = (value << 4) | half;
                }
                values[i] = halfBytes == 0 ? 0 : SignExtend(value, halfBytes * 4);
            }
        }
    }
}
