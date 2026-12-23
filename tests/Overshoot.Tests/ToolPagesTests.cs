using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.App.Tools;
using Overshoot.App.ViewModels;

namespace Overshoot.Tests;

/// <summary>Opens the pages like a user would, only without a window.</summary>
public sealed class ToolPagesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("overshoot-test").FullName;
    private readonly MainViewModel _app;

    public ToolPagesTests() => _app = NewApp();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private MainViewModel NewApp() => new(new MainViewModelTests.NoFiles(), AppSettings.Load(Path.Combine(_folder, "settings.json")));

    private async Task<ToolResult> Open(string page)
    {
        ToolViewModel tool = _app.Tools.Single(tool => tool.Id == page);
        _app.SelectedPage = tool;
        await tool.Calculation;
        return tool.Result;
    }

    [Fact]
    public async Task Every_page_shows_something_for_the_demo()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        foreach (ToolViewModel tool in _app.Tools)
        {
            ToolResult result = await Open(tool.Id);
            Assert.True(result.Plots.Count + result.Cards.Count + (result.Table?.Rows.Count ?? 0) > 0, tool.Id);
            Assert.All(result.Plots, plot => Assert.True(plot.HasData, $"{tool.Id}: {plot.Title}: {plot.Message}"));
            Assert.All(result.Plots.SelectMany(plot => plot.Lines), line => Assert.Equal(line.X.Length, line.Y.Length));
        }
    }

    [Fact]
    public async Task Missing_fields_are_explained_on_every_page()
    {
        string path = Path.Combine(_folder, "small.csv");
        await File.WriteAllTextAsync(path, "loopIteration,time,gyroADC[0]\n" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"{i},{i * 1000},{i % 50}\n")), TestContext.Current.CancellationToken);
        await _app.LoadFilesAsync([path]);
        foreach (ToolViewModel tool in _app.Tools)
        {
            ToolResult result = await Open(tool.Id);
            Assert.All(result.Plots.Where(plot => !plot.HasData), plot => Assert.NotEqual("", plot.Message));
        }
        Assert.False(_app.Replay.HasAttitude);
    }

    [Fact]
    public async Task Comparing_shows_both_flights_with_fixed_colours()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        Assert.Single((await Open("step")).Plots[0].Lines);

        _app.Flights[1].IsCompared = true;
        ToolResult both = await Open("step");
        Assert.Equal(2, both.Plots[0].Lines.Count);
        string color = _app.Flights[1].Color!;

        _app.SelectedFlight = _app.Flights[1];
        Assert.Equal(color, _app.Flights[1].Color); // choosing another main flight does not repaint it
    }

    [Fact]
    public async Task Selected_range_is_used_and_remembered_for_each_flight()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        string whole = (await Open("step")).Table!.Rows[0].Cells[^1];
        _app.Viewport.Select(5, 20);
        Assert.NotEqual(whole, (await Open("step")).Table!.Rows[0].Cells[^1]);

        _app.SelectedFlight = _app.Flights[1];
        Assert.Null(_app.Viewport.Selection);
        _app.SelectedFlight = _app.Flights[0];
        Assert.Equal((5, 20), _app.Viewport.Selection);
    }

    [Fact]
    public async Task Added_logs_stay_next_to_the_open_ones_and_can_be_closed()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        string path = Path.Combine(_folder, "more.csv");
        await File.WriteAllTextAsync(path, "loopIteration,time,gyroADC[0]\n0,0,1\n1,1000,2\n2,2000,1\n", TestContext.Current.CancellationToken);
        await _app.LoadFilesAsync([path], keepOpen: true);
        Assert.Equal(3, _app.Flights.Count);
        Assert.True(_app.Flights[2].IsCompared);

        foreach (FlightViewModel flight in _app.Flights.ToList())
            _app.CloseFlightCommand.Execute(flight);
        Assert.True(_app.ShowWelcome);
    }

    [Fact]
    public async Task At_most_four_flights_are_compared()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        string path = Path.Combine(_folder, "more.csv");
        await File.WriteAllTextAsync(path, "loopIteration,time,gyroADC[0]\n0,0,1\n1,1000,2\n2,2000,1\n", TestContext.Current.CancellationToken);
        await _app.LoadFilesAsync([path, path, path], keepOpen: true);
        foreach (FlightViewModel flight in _app.Flights)
            flight.IsCompared = true;
        Assert.Equal(4, _app.Flights.Count(flight => flight.Color is not null));
        Assert.True(_app.HasError);
    }

    [Fact]
    public async Task Every_extra_chart_has_data_or_an_explanation()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        for (int i = 0; i < _app.Extra.Choices.Count; i++)
        {
            _app.Extra.Index = i;
            ChartViewModel chart = _app.Charts[4];
            Assert.DoesNotContain("[", chart.Unit + chart.Title + chart.MissingText);
            if (_app.Extra.Value is "PidError" or "PidSum" or "rpm" or "battery")
                Assert.True(chart.HasData, _app.Extra.Value);
        }
    }

    [Fact]
    public void Options_are_remembered()
    {
        ((ToggleOption)_app.Tools[0].Options[3]).Value = false;
        ((NumberOption)_app.Tools[0].Options[2]).Value = 80;
        MainViewModel next = NewApp();
        Assert.False(((ToggleOption)next.Tools[0].Options[3]).Value);
        Assert.Equal(80, ((NumberOption)next.Tools[0].Options[2]).Value);
    }

    [Fact]
    public async Task Replay_and_charts_show_the_same_moment()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.Replay.Time = 4.2;
        Assert.Equal(4.2, _app.Viewport.Cursor);
        _app.Viewport.MoveCursor(7);
        Assert.Equal(7, _app.Replay.Time);
        _app.Replay.Time = _app.Replay.Duration - 0.01;
        _app.Replay.IsPlaying = true;
        _app.Replay.Advance(1);
        Assert.False(_app.Replay.IsPlaying); // stops at the end
    }

    [Fact]
    public async Task Texts_follow_the_language()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        await Open("step");
        try
        {
            _app.Language = "de";
            Assert.Equal("Sprungantwort", _app.SelectedPage.Title);
            Assert.Contains("Überschwingen", (await Open("step")).Table!.Headers);
        }
        finally
        {
            Loc.Instance.SetLanguage("en");
        }
    }
}
