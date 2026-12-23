using Overshoot.App.Services;
using Overshoot.App.ViewModels;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public sealed class MainViewModelTests : IDisposable
{
    internal sealed class NoFiles : IFilePicker
    {
        public IReadOnlyList<string> PickLogs() => [];
        public string? PickSaveCsv(string suggestedName) => SavePath;
        public string? PickSavePng(string suggestedName) => null;
        public string? PickSaveHtml(string suggestedName) => SavePath;
        public string? SavePath { get; init; }
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("overshoot-test").FullName;
    private readonly MainViewModel _app;

    public MainViewModelTests() =>
        _app = new MainViewModel(new NoFiles(), AppSettings.Load(Path.Combine(_folder, "settings.json")));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string MakeFile(string name, string content)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Demo_fills_all_charts_and_is_labelled()
    {
        Assert.True(_app.ShowWelcome);
        await _app.OpenDemoCommand.ExecuteAsync(null);

        Assert.Equal(3, _app.Flights.Count);
        Assert.True(_app.IsSynthetic);
        Assert.False(_app.ShowWelcome);
        Assert.All(_app.Charts.Take(4), chart => Assert.True(chart.HasData));
    }

    [Fact]
    public async Task Changing_the_axis_keeps_view_and_switched_off_lines()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        float[] roll = _app.Charts[0].Series[1].Values!;
        _app.Charts[0].Series[0].IsVisible = false;
        _app.Viewport.SetRange(5, 6);

        _app.Axis = Axis.Pitch;

        Assert.NotSame(roll, _app.Charts[0].Series[1].Values);
        Assert.False(_app.Charts[0].Series[0].IsVisible);
        Assert.Equal((5, 6), (_app.Viewport.Start, _app.Viewport.End));
    }

    [Fact]
    public async Task Missing_fields_disable_only_their_chart()
    {
        await _app.LoadFilesAsync([MakeFile("a.csv", "loopIteration,time,gyroADC[0],axisP[0]\n0,0,1,1\n1,1000,2,2\n")]);

        Assert.Equal([true, true, false, false], _app.Charts.Take(4).Select(chart => chart.HasData));
        Assert.Equal([false, true, false], _app.Charts[0].Series.Select(line => line.IsAvailable));
        Assert.False(_app.IsSynthetic);
    }

    [Fact]
    public async Task A_bad_file_shows_an_error_and_keeps_the_open_flight()
    {
        await _app.LoadFilesAsync([MakeFile("good.csv", "loopIteration,time,gyroADC[0]\n0,0,1\n1,1000,2\n")]);
        FlightViewModel? open = _app.SelectedFlight;

        await _app.LoadFilesAsync([MakeFile("raw.bbl", "not a log"), Path.Combine(_folder, "missing.csv")]);

        Assert.Same(open, _app.SelectedFlight);
        Assert.Contains("raw.bbl", _app.ErrorText);
        Assert.Contains("missing.csv", _app.ErrorText);
        Assert.False(_app.IsLoading);
    }

    [Fact]
    public async Task Several_files_can_be_opened_together()
    {
        const string csv = "loopIteration,time,gyroADC[0]\n0,0,1\n1,1000,2\n";
        await _app.LoadFilesAsync([MakeFile("one.csv", csv), MakeFile("two.csv", csv)]);
        Assert.Equal(["one.csv", "two.csv"], _app.Flights.Select(flight => flight.Log.SourceName));
    }

    [Fact]
    public async Task Height_can_follow_the_visible_part()
    {
        await _app.LoadFilesAsync([MakeFile("a.csv", "loopIteration,time,gyroADC[0]\n0,0,0\n1,500000,1\n2,1000000,1000\n")]);
        ChartViewModel chart = _app.Charts[0];
        Assert.True(chart.VerticalRange().Max > 1000);

        _app.FitVisibleRange = true;
        _app.Viewport.SetRange(0, 0.6);
        Assert.InRange(chart.VerticalRange().Max, 1, 2);
    }

    [Fact]
    public async Task Language_changes_all_texts_and_is_remembered()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        try
        {
            _app.Language = "de";
            Assert.Equal("Motoren", _app.Charts[2].Title);
            _app.Language = "fr";
            Assert.Equal("Moteurs", _app.Charts[2].Title);
            Assert.StartsWith("Vol 1", _app.SelectedFlight!.Label);
            Assert.Equal("fr", AppSettings.Load(Path.Combine(_folder, "settings.json")).LanguageOrDefault);
        }
        finally
        {
            _app.Language = "en";
        }
    }
}
