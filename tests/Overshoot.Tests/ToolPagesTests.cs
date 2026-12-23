using Overshoot.Core.Logs;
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
            Assert.True(result.Plots.Count + result.Cards.Count + (result.Table?.Rows.Count ?? 0) > 0 || result.Guide is not null, tool.Id);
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
        Assert.Equal(4, _app.Flights.Count);
        Assert.True(_app.Flights[3].IsCompared);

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

    private async Task<GuideModel> OpenGuide() => (await Open("guide")).Guide!;

    [Fact]
    public async Task Guide_shows_one_step_and_blocks_copying_demo_commands()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        GuideModel good = await OpenGuide();
        Assert.Equal(6, good.Lights.Count);
        Assert.Equal("", good.Step.Commands);
        Assert.Null(good.Comparison);

        _app.SelectedFlight = _app.Flights[1];
        GuideModel bouncy = await OpenGuide();
        Assert.Equal("", bouncy.Step.Commands); // more D warms the motors, so the question about them comes first
        _app.Guide.Heat.Saved = "heat_fine";
        bouncy = await OpenGuide();
        Assert.Contains("set d_", bouncy.Step.Commands);
        Assert.Contains("save", bouncy.Step.Undo);
        Assert.False(bouncy.Step.CanCopy);
    }

    [Fact]
    public async Task Guide_compares_before_and_after_and_can_swap()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        Assert.False(_app.SwapFlightsCommand.CanExecute(null));
        _app.Flights[1].IsCompared = true; // before: bouncy, after: calm
        string better = (await OpenGuide()).Comparison!.Title;
        Assert.Equal(Loc.Instance["verdict_Better"], better);

        _app.SwapFlightsCommand.Execute(null);
        Assert.Same(_app.Flights[1], _app.SelectedFlight);
        Assert.Equal(Loc.Instance["verdict_Worse"], (await OpenGuide()).Comparison!.Title);
    }

    [Fact]
    public async Task Answer_about_the_motors_is_forgotten_for_the_next_flight()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.Guide.Heat.Saved = "heat_hot";
        Assert.Equal(Loc.Instance["step_CoolMotors_title"], (await OpenGuide()).Step.Title);
        _app.SelectedFlight = _app.Flights[1];
        Assert.Equal("heat_unknown", _app.Guide.Heat.Value);
    }

    [Fact]
    public async Task The_flight_after_a_change_becomes_the_main_flight()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        FlightViewModel before = _app.SelectedFlight!;
        string path = Path.Combine(_folder, "after.csv");
        await File.WriteAllTextAsync(path, "loopIteration,time,gyroADC[0]\n0,0,1\n1,1000,2\n2,2000,1\n", TestContext.Current.CancellationToken);
        await _app.LoadFilesAsync([path], keepOpen: true, isAfter: true);
        Assert.Equal("after.csv", _app.SelectedFlight!.Log.SourceName);
        Assert.True(before.IsCompared);
        Assert.Equal(Loc.Instance["verdict_Unclear"], (await OpenGuide()).Comparison!.Title);
    }

    [Fact]
    public async Task Every_symptom_has_an_answer_and_the_log_is_checked()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.SelectedFlight = _app.Flights[1];
        var symptom = (ButtonsOption)_app.Tools.Single(tool => tool.Id == "symptoms").Options[0];
        for (int i = 0; i < symptom.Choices.Count; i++)
        {
            symptom.Index = i;
            Card card = Assert.Single((await Open("symptoms")).Cards);
            Assert.Equal(4, card.Parts.Count);
            Assert.All(card.Parts, part => Assert.DoesNotMatch(@"^\[\w+\]", part.Label + part.Text));
            if (symptom.Value == "bounce")
                Assert.True(card.HasBadge);
        }
    }

    [Fact]
    public async Task Damaged_propeller_is_the_first_step_of_the_guide()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.SelectedFlight = _app.Flights[2];
        Assert.Equal(Loc.Instance["hint_MotorVibrates"], (await OpenGuide()).Step.Title);
        ToolResult motors = await Open("motors");
        Assert.True(motors.Table!.Rows[2].IsHighlighted);
        Assert.Contains("3", motors.Notes[0]);
    }

    [Fact]
    public async Task Tune_finder_predicts_and_never_gives_demo_commands_away()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.SelectedFlight = _app.Flights[1];
        ToolResult result = await Open("tune");
        Assert.Equal(3, result.Plots[0].Lines.Count); // measured, now, new
        Assert.Contains("set d_roll", result.Commands);
        Assert.Contains("set d_roll = 10\n", result.Undo);
        Assert.False(result.CanCopy);
    }

    [Fact]
    public async Task What_if_uses_the_real_numbers_and_explains_the_result()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        _app.SelectedFlight = _app.Flights[1];
        ToolViewModel tool = _app.Tools.Single(tool => tool.Id == "predict");
        NumberOption Slider(string key) => (NumberOption)tool.Options.Single(option => option.Key == key);
        ToolResult start = await Open("predict");
        Assert.Equal((60, 80, 10), (Slider("roll_p").Value, Slider("roll_i").Value, Slider("roll_d").Value));
        Assert.Equal("", start.Commands);
        Assert.Equal(4 - 1, start.Plots[1].Lines.Count); // setpoint, measured, now
        Assert.False(Slider("pitch_p").IsVisible);

        Slider("roll_d").Value = 13;
        ToolResult more = await Open("predict");
        Assert.Contains("set d_roll = 13\nset d_pitch = 13\nsave", more.Commands); // pitch follows
        Assert.Contains("set d_roll = 10\n", more.Undo);
        Assert.False(more.CanCopy);
        Assert.Equal(Loc.Instance["predict_still_low"], more.Notes[0]);
        Assert.Contains(more.Table!.Rows, row => row.Cells[^1] == Loc.Instance["effect_Bounce_Better"]);
        Assert.Contains(more.Table.Rows, row => row.Cells[^1] == Loc.Instance["effect_MotorNoise_Worse"]);

        ((ToggleOption)tool.Options[1]).Value = false;
        Slider("roll_d").Value = 12;
        Assert.Equal(13, Slider("pitch_d").Value);

        Slider("roll_p").Value = 120;
        Slider("roll_d").Value = 4;
        ToolResult bad = await Open("predict");
        Assert.Equal("", bad.Commands);
        Assert.Contains(bad.Table!.Rows, row => row.Cells[^1] == Loc.Instance["effect_Reserve_Danger"]);

        _app.SelectedFlight = _app.Flights[0];
        Assert.Equal((45, 40), (Slider("roll_p").Value, Slider("roll_d").Value));
        Slider("roll_p").Value = 47;
        Assert.Equal(Loc.Instance["predict_ok"], (await Open("predict")).Notes[0]);
        tool.ResetCommand.Execute(null);
        Assert.Equal(45, Slider("roll_p").Value);
    }

    [Fact]
    public async Task Ranking_shows_all_flights_and_what_was_changed()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        Table table = (await Open("ranking")).Table!;
        Assert.Equal(3, table.Rows.Count);
        Assert.StartsWith(_app.Flights[0].ShortName, table.Rows[0].Cells[0]); // the calm quad is the best one
        int[] points = [.. table.Rows.Select(row => int.Parse(row.Cells[1]))];
        Assert.Equal(points.OrderDescending(), points);
        Assert.Contains(table.Rows, row => row.Cells[^1].Contains("rollPID 45,80,40 → 60,80,10"));
    }

    [Fact]
    public async Task A_moment_opens_in_the_log_viewer()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        TableRow row = (await Open("propwash")).Table!.Rows.First(row => row.Time is not null);
        _app.OpenMomentCommand.Execute(row.Time!.Value);
        Assert.Equal("log", _app.SelectedPage.Id);
        Assert.Equal(row.Time.Value, _app.Viewport.Cursor);
        Assert.InRange(row.Time.Value, _app.Viewport.Start, _app.Viewport.End);
    }

    [Fact]
    public async Task Report_is_one_safe_page_and_marks_the_demo()
    {
        string path = Path.Combine(_folder, "report.html");
        var app = new MainViewModel(new MainViewModelTests.NoFiles { SavePath = path }, AppSettings.Load(Path.Combine(_folder, "other.json")));
        Assert.False(app.SaveReportCommand.CanExecute(null));
        await app.OpenDemoCommand.ExecuteAsync(null);
        await app.SaveReportCommand.ExecuteAsync(null);
        string html = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.False(app.HasError);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(Loc.Instance["synthetic_banner"]), html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("NaN", html);
        Assert.True(html.Split("<svg").Length > 10);

        FlightLog evil = TestLogs.Make(1000, 1, new() { ["gyroADC[0]"] = _ => 0 });
        string page = ReportWriter.Create(evil, [("<b>", new ToolResult { Notes = ["<img src=x onerror=alert(1)>"], Commands = "a<b", Table = new Table(["<i>"], [new TableRow(["<u>"])]) })]);
        Assert.DoesNotContain("<img", page);
        Assert.DoesNotContain("<u>", page);
        Assert.DoesNotContain("<i>", page);
    }

    [Fact]
    public async Task Saved_table_can_be_opened_again()
    {
        string path = Path.Combine(_folder, "saved.csv");
        var app = new MainViewModel(new MainViewModelTests.NoFiles { SavePath = path }, AppSettings.Load(Path.Combine(_folder, "other.json")));
        string source = Path.Combine(_folder, "high.csv");
        await File.WriteAllTextAsync(source, "blackbox_high_resolution,1\nloopIteration,time,gyroADC[0],axisD[0]\n0,0,1234,1\n1,1000,-55,\n2,2000,30,3\n", TestContext.Current.CancellationToken);
        await app.LoadFilesAsync([source]);
        await app.SaveCsvCommand.ExecuteAsync(null);
        FlightLog again = CsvLogReader.Read(new MemoryStream(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)), "saved.csv")[0];
        // Not divided by ten a second time.
        Assert.Equal(new float[] { 123.4f, -5.5f, 3 }, again.Get("gyroADC[0]")!);
        Assert.True(float.IsNaN(again.Get("axisD[0]")![1]));
        Assert.Equal("1", again.Settings.Get("blackbox_high_resolution"));
    }

    [Fact]
    public async Task Dictionary_can_be_searched()
    {
        await _app.OpenDemoCommand.ExecuteAsync(null);
        Assert.Equal(WordsTool.Words.Count, (await Open("words")).Cards.Count);
        var search = (TextOption)_app.Tools.Single(tool => tool.Id == "words").Options[0];
        search.Value = "propwash";
        Assert.Single((await Open("words")).Cards);
        search.Value = "xyz";
        Assert.Single((await Open("words")).Notes);
    }

    [Fact]
    public void Beginners_see_few_pages_and_all_pages_are_one_click_away()
    {
        Assert.Same(_app.Guide, _app.SelectedPage);
        Assert.Equal(9, _app.VisiblePages.Count);
        _app.OpenPageCommand.Execute("spectrum");
        Assert.True(_app.ShowAllPages);
        Assert.Equal("spectrum", _app.SelectedPage.Id);
        Assert.True(NewApp().ShowAllPages); // remembered

        _app.ToggleAllPagesCommand.Execute(null);
        Assert.Same(_app.Guide, _app.SelectedPage); // the spectrum is hidden now
        Assert.False(NewApp().ShowAllPages);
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
