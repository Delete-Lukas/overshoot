using System.Text;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

/// <summary>Builds small raw logs byte by byte, following the public format description.</summary>
public class RawLogReaderTests
{
    private const string Start = "H Product:Blackbox flight data recorder by Nicholas Sherlock\nH Data version:2\n";
    private static readonly byte[] End = [(byte)'E', 255, .. "End of log\0"u8];

    private static byte[] Text(string text) => Encoding.ASCII.GetBytes(text);

    /// <summary>Header with loopIteration and time plus the given extra fields.</summary>
    private static byte[] Header(string names, string iPredictor, string iEncoding, string pPredictor, string pEncoding, string more = "", string signed = "")
    {
        int extra = names.Split(',').Length;
        string signs = signed.Length > 0 ? signed : string.Join(',', Enumerable.Repeat("1", extra));
        return Text($"{Start}H I interval:32\nH P interval:1\n{more}H Field I name:loopIteration,time,{names}\nH Field I signed:0,0,{signs}\n"
            + $"H Field I predictor:0,0,{iPredictor}\nH Field I encoding:1,1,{iEncoding}\nH Field P predictor:6,2,{pPredictor}\nH Field P encoding:9,0,{pEncoding}\n");
    }

    private static FlightLog ReadOne(params byte[][] parts) => Assert.Single(RawLogReader.Read([.. parts.SelectMany(p => p)], "test.bbl"));

    /// <summary>Reads one complete frame with the given bytes for the extra fields (twice, because a flight needs two samples).</summary>
    private static float[] Decode(string names, string encoding, params byte[] bytes)
    {
        string zeros = string.Join(',', names.Split(',').Select(_ => "0"));
        FlightLog log = ReadOne(Header(names, zeros, encoding, zeros, encoding),
            [(byte)'I', 0, 10, .. bytes], [(byte)'I', 32, 20, .. bytes], End);
        Assert.Equal(2, log.SampleCount);
        return [.. names.Split(',').Select(name => log.Get(name)![0])];
    }

    [Fact]
    public void Variable_byte_numbers()
    {
        Assert.Equal([1, 127, 128, 23456], Decode("a,b,c,d", "1,1,1,1", 0x01, 0x7F, 0x80, 0x01, 0xA0, 0xB7, 0x01));
        Assert.Equal([0, -1, 1, -2, 205], Decode("a,b,c,d,e", "0,0,0,0,0", 0, 1, 2, 3, 0x9A, 0x03));
    }

    [Fact]
    public void Voltage_numbers_are_stored_negated() => Assert.Equal([-5, 1], Decode("a,b", "3,3", 5, 0xFF, 0x7F));

    [Fact]
    public void Group_of_up_to_eight_values()
    {
        Assert.Equal([0, 0, 4, 0, 8], Decode("a,b,c,d,e", "6,6,6,6,6", 0b00010100, 8, 16));
        Assert.Equal([-3], Decode("a", "6", 5)); // a single value has no extra byte
    }

    [Fact]
    public void Group_of_three_values_in_all_sizes()
    {
        Assert.Equal([1, -2, 0], Decode("a,b,c", "7,7,7", 0b00_01_10_00));
        Assert.Equal([7, -8, 3], Decode("a,b,c", "7,7,7", 0b0100_0111, 0b1000_0011));
        Assert.Equal([31, -32, 5], Decode("a,b,c", "7,7,7", 0b10_011111, 0b00_100000, 5));
        Assert.Equal([-1, 1000, -100000], Decode("a,b,c", "7,7,7", 0b11_10_01_00, 0xFF, 0xE8, 0x03, 0x60, 0x79, 0xFE));
    }

    [Fact]
    public void Group_of_four_values_like_in_the_format_description()
    {
        Assert.Equal([13, 0, 4, 2], Decode("a,b,c,d", "8,8,8,8", 0b01010010, 0x0D, 0x42));
        Assert.Equal([-1, 1000, 0, 5], Decode("a,b,c,d", "8,8,8,8", 0b01_00_11_01, 0xF0, 0x3E, 0x85));
    }

    [Fact]
    public void Predictions_from_older_frames_are_added()
    {
        // same = previous value, line = straight line (time), average = average of two
        FlightLog log = ReadOne(Header("last,average", "0,0", "0,0", "1,3", "0,0"),
            [(byte)'I', 0, 100, 20, 20],      // time 100, last 10, average 10
            [(byte)'P', 20, 2, 8],            // time 100+10, last 11, average 10+4
            [(byte)'P', 0, 2, 0],             // time +10 again, last 12, average (14+10)/2
            End);
        Assert.Equal([0, 1, 2], log.Get("loopIteration")!);
        Assert.Equal([0, 10, 20], log.Time.Select(t => Math.Round(t * 1e6)));
        Assert.Equal([10, 11, 12], log.Get("last")!);
        Assert.Equal([10, 14, 12], log.Get("average")!);
        Assert.Empty(log.Notices);
    }

    [Fact]
    public void Predictions_from_the_header_are_added()
    {
        FlightLog log = ReadOne(
            Header("motor[0],motor[1],throttle,vbat", "11,5,4,9", "0,0,0,3", "1,1,1,1", "0,0,0,0", "H motorOutput:48,2047\nH minthrottle:1070\nH vbatref:1600\n"),
            [(byte)'I', 0, 10, 4, 6, 10, 7], [(byte)'P', 20, 0, 0, 0, 0], End);
        Assert.Equal([50, 53, 1075, 1593], new[] { "motor[0]", "motor[1]", "throttle", "vbat" }.Select(name => log.Get(name)![0]));
        Assert.Equal("48,2047", log.Settings.Get("motorOutput"));
    }

    [Theory]
    [InlineData("4", new float[] { 0, 4, 8, 12 })]
    [InlineData("1/3", new float[] { 0, 3, 6, 9 })]
    [InlineData("2/3", new float[] { 0, 2, 3, 5 })]
    public void Loops_that_were_not_logged_are_counted(string interval, float[] expected)
    {
        byte[] header = Text(Encoding.ASCII.GetString(Header("a", "0", "0", "0", "0")).Replace("P interval:1", "P interval:" + interval));
        byte[] p = [(byte)'P', 20, 0];
        Assert.Equal(expected, ReadOne(header, [(byte)'I', 0, 10, 0], p, p, p, End).Get("loopIteration")!);
    }

    [Fact]
    public void Damaged_places_are_skipped_until_the_next_complete_frame()
    {
        FlightLog log = ReadOne(Header("a", "0", "0", "1", "0"),
            [(byte)'I', 0, 100, 2], [(byte)'P', 20, 2],
            [0x99, 0x98],                                   // damage
            [(byte)'P', 20, 2],                             // cannot be trusted any more
            [(byte)'I', 32, 0xC8, 0x01, 20], [(byte)'P', 20, 2], End);
        Assert.Equal([1, 10, 11], log.Get("a")!); // the frame before the damage has no valid neighbour
        LogNotice notice = Assert.Single(log.Notices, n => n.Code == NoticeCode.DamagedPlaces);
        Assert.Equal(1, notice.Values[0]);
    }

    [Fact]
    public void Several_recordings_become_several_flights_and_empty_ones_are_reported()
    {
        byte[] header = Header("a", "0", "0", "1", "0");
        byte[] flight = [.. header, (byte)'I', 0, 100, 2, (byte)'P', 20, 2, .. End];
        IReadOnlyList<FlightLog> flights = RawLogReader.Read([.. flight, .. header, .. flight], "test.bbl");
        Assert.Equal([1, 3], flights.Select(f => f.FlightNumber));
        Assert.Contains(flights[0].Notices, n => n.Code == NoticeCode.EmptyRecordings);
    }

    [Fact]
    public void A_file_that_ends_in_the_middle_of_a_frame_is_fine()
    {
        FlightLog log = ReadOne(Header("a", "0", "0", "1", "0"), [(byte)'I', 0, 100, 2], [(byte)'P', 20, 2], [(byte)'P', 20]);
        Assert.Equal(2, log.SampleCount);
        Assert.Empty(log.Notices);
    }

    [Fact]
    public void Unusable_files_give_a_clear_error()
    {
        LogErrorCode Error(byte[] file) => Assert.Throws<LogReadException>(() => RawLogReader.Read(file, "x")).Code;
        Assert.Equal(LogErrorCode.EmptyFile, Error([]));
        Assert.Equal(LogErrorCode.NotABlackboxLog, Error(Text("hello")));
        Assert.Equal(LogErrorCode.NoData, Error(Header("a", "0", "0", "1", "0")));
        Assert.Equal(LogErrorCode.UnknownEncoding, Error(Header("a", "0", "10", "1", "10")));
    }

    [Fact]
    public void Random_bytes_never_crash_the_reader()
    {
        var random = new Random(5);
        byte[] header = Header("a,b,c,d,e,f,g", "0,0,0,0,0,0,0", "7,7,7,8,8,8,8", "1,1,1,3,3,3,3", "6,6,6,8,8,8,8");
        for (int n = 0; n < 200; n++)
        {
            var noise = new byte[2000];
            random.NextBytes(noise);
            for (int i = 0; i < noise.Length; i += 9)
                noise[i] = "IPSGHE"u8[random.Next(6)];
            try
            {
                RawLogReader.Read([.. header, .. noise], "noise");
            }
            catch (LogReadException)
            {
                // a clear error is fine
            }
        }
    }
}
