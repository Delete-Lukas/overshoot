using System.Text;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public class CsvLogReaderTests
{
    private static IReadOnlyList<FlightLog> Read(string csv, CancellationToken cancel = default) =>
        CsvLogReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(csv)), "test.csv", null, cancel);

    private static FlightLog ReadOne(string csv) => Assert.Single(Read(csv));

    private static NoticeCode[] Codes(FlightLog log) => [.. log.Notices.Select(n => n.Code)];

    [Fact]
    public void Reads_settings_column_names_and_numbers()
    {
        FlightLog log = ReadOne("""
            "Craft name","My Quad"
            "rollPID","45,80,40"
            "loopIteration","time","gyroADC[0]","setpoint[0]"
            0,5000,1,10
            1,6000,-2.5,20
            2,7000,3,30
            """);

        Assert.Equal("My Quad", log.Settings.Get("craft NAME"));
        Assert.Equal("45,80,40", log.Settings.Get("rollPID"));
        Assert.Equal([0, 0.001, 0.002], log.Time.Select(t => Math.Round(t, 9)));
        Assert.Equal([1, -2.5f, 3], log.Get("gyroADC[0]")!);
        Assert.Equal(1000, log.SampleRate, 6);
        Assert.Empty(log.Notices);
        Assert.False(log.IsSynthetic);
    }

    [Fact]
    public void Settings_with_commas_but_without_quotes_stay_complete()
    {
        FlightLog log = ReadOne("rollPID,45,80,40\nlooptime,125\nloopIteration,time,x\n0,0,1\n1,1000,1\n");
        Assert.Equal("45,80,40", log.Settings.Get("rollPID"));
        Assert.Equal(125, log.Settings.GetNumber("looptime"));
    }

    [Fact]
    public void Reads_files_without_settings_and_says_so()
    {
        FlightLog log = ReadOne("""
            loopIteration, time (us), gyroADC[0], vbatLatest (V), flightModeFlags (flags)
            0, 0, 1, 16.1, ANGLE_MODE
            1, 500, 2, 16.0, ANGLE_MODE
            2, 1000, 3, 15.9, ANGLE_MODE
            """);

        Assert.Equal([16.1f, 16f, 15.9f], log.Get("vbatLatest")!);
        Assert.Equal(2000, log.SampleRate, 6);
        Assert.Null(log.Get("flightModeFlags"));
        Assert.Equal([NoticeCode.NoSettings, NoticeCode.TextColumnsSkipped], Codes(log));
    }

    [Theory]
    [InlineData("time (us)", 1000)]
    [InlineData("time (ms)", 1)]
    [InlineData("time (s)", 0.001)]
    public void Understands_the_unit_of_the_time_column(string column, double step)
    {
        string S(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        FlightLog log = ReadOne($"a,{column},b\n0,0,0\n0,{S(step)},0\n0,{S(2 * step)},0\n");
        Assert.Equal(1000, log.SampleRate, 3);
    }

    [Fact]
    public void Reads_semicolons_from_spreadsheet_programs()
    {
        FlightLog log = ReadOne("rollPID;45,80,40\nloopIteration;time;gyroADC[0]\n0;0;1.5\n1;1000;2.5\n");
        Assert.Equal("45,80,40", log.Settings.Get("rollPID"));
        Assert.Equal([1.5f, 2.5f], log.Get("gyroADC[0]")!);
    }

    [Fact]
    public void Several_flights_in_one_file_stay_separate()
    {
        IReadOnlyList<FlightLog> flights = Read("""
            "Craft name","A"
            "loopIteration","time","x"
            0,0,1
            1,1000,1
            "Craft name","B"
            "loopIteration","time","x"
            0,0,2
            1,2000,2
            2,4000,2
            """);

        Assert.Equal([1, 2], flights.Select(f => f.FlightNumber));
        Assert.Equal(["A", "B"], flights.Select(f => f.Settings.Get("Craft name")));
        Assert.Equal([2, 3], flights.Select(f => f.SampleCount));
        Assert.Equal(500, flights[1].SampleRate, 6);
    }

    [Fact]
    public void Damaged_rows_are_skipped_and_reported()
    {
        FlightLog log = ReadOne("a,time,x\n0,0,1\n1,1000\n2,2000,2\n3,oops,2\n4,3000,3\n5,40");
        Assert.Equal([1, 2, 3], log.Get("x")!);
        LogNotice notice = Assert.Single(log.Notices, n => n.Code == NoticeCode.MalformedRowsSkipped);
        Assert.Equal(3, notice.Values[0]);
    }

    [Fact]
    public void Rows_that_go_back_in_time_are_skipped_and_reported()
    {
        FlightLog log = ReadOne("a,time,x\n0,0,1\n1,1000,2\n1,1000,9\n2,500,9\n3,2000,3\n");
        Assert.Equal([1, 2, 3], log.Get("x")!);
        LogNotice notice = Assert.Single(log.Notices, n => n.Code == NoticeCode.TimeNotIncreasing);
        Assert.Equal(2, notice.Values[0]);
    }

    [Fact]
    public void Gaps_are_reported_and_do_not_change_the_sample_rate()
    {
        var csv = new StringBuilder("a,time,x\n");
        for (int i = 0; i < 100; i++)
            csv.Append($"{i},{i * 1000 + (i >= 50 ? 200_000 : 0)},0\n");

        FlightLog log = ReadOne(csv.ToString());

        Assert.Equal(1000, log.SampleRate, 6);
        LogNotice notice = Assert.Single(log.Notices, n => n.Code == NoticeCode.TimeGaps);
        Assert.Equal(1, notice.Values[0]);
        Assert.Equal(0.2, (double)notice.Values[1], 6);
    }

    [Fact]
    public void Sample_rate_is_exact_although_times_are_rounded_to_microseconds()
    {
        var csv = new StringBuilder("a,time,x\n");
        for (int i = 0; i < 3200; i++)
            csv.Append($"{i},{Math.Round(i * 312.5)},0\n");
        Assert.Equal(3200, ReadOne(csv.ToString()).SampleRate, 0);
    }

    [Fact]
    public void Empty_cells_are_gaps_but_text_is_reported()
    {
        FlightLog log = ReadOne("a,time,x,y,z\n0,0,1,1,\n1,1000,,1,\n2,2000,3,bad,\n3,3000,4,4,\n");
        Assert.Equal([1, float.NaN, 3, 4], log.Get("x")!);
        Assert.Equal([1, 1, float.NaN, 4], log.Get("y")!);
        Assert.Null(log.Get("z")); // a column without any value counts as missing
        LogNotice notice = Assert.Single(log.Notices, n => n.Code == NoticeCode.UnreadableValues);
        Assert.Equal(1, notice.Values[0]);
    }

    [Fact]
    public void Warns_when_settings_and_time_column_disagree()
    {
        const string rows = "loopIteration,time,x\n0,0,0\n1,1000,0\n2,2000,0\n";
        Assert.DoesNotContain(NoticeCode.SampleRateMismatch, Codes(ReadOne("looptime,125\npid_process_denom,1\nP interval,8\n" + rows)));
        Assert.Contains(NoticeCode.SampleRateMismatch, Codes(ReadOne("looptime,125\npid_process_denom,1\nP interval,1\n" + rows)));
    }

    [Theory]
    [InlineData("", LogErrorCode.EmptyFile)]
    [InlineData("hello\nworld\n", LogErrorCode.NotABlackboxCsv)]
    [InlineData("name,age,city\nx,1,y\n", LogErrorCode.NotABlackboxCsv)]
    [InlineData("a\0b,c\n", LogErrorCode.NotABlackboxCsv)]
    [InlineData("loopIteration,time,x\n", LogErrorCode.NoData)]
    [InlineData("loopIteration,time,x\n0,0,1\n", LogErrorCode.NoData)]
    [InlineData("H Product:Blackbox flight data recorder by Nicholas Sherlock\nH Data version:2\n", LogErrorCode.RawLogNotSupportedYet)]
    public void Files_that_cannot_be_used_give_a_clear_error(string content, LogErrorCode expected) =>
        Assert.Equal(expected, Assert.Throws<LogReadException>(() => Read(content)).Code);

    [Fact]
    public void Reading_can_be_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => Read("a,time,x\n0,0,1\n1,1000,1\n", cancel.Token));
    }
}
