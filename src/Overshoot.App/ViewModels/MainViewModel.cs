using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.App.Tools;
using Overshoot.Core.Analysis;
using Overshoot.Core.Demo;
using Overshoot.Core.Logs;

namespace Overshoot.App.ViewModels;

/// <summary>The brain of the main window: opens logs and fills the charts.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const string Blue = ChartColors.Blue, Orange = ChartColors.Orange, Aqua = ChartColors.Aqua, Yellow = ChartColors.Yellow, Grey = ChartColors.Grey;

    /// <summary>More flights at once would make the charts unreadable.</summary>
    public const int MostCompared = 4;

    private readonly IFilePicker _files;
    private readonly AppSettings _settings;
    private readonly ChartViewModel _rates;
    private readonly ChartViewModel _pid;
    private readonly ChartViewModel _motors;
    private readonly ChartViewModel _throttle;
    private readonly ChartViewModel _extra;
    private bool _isUpdatingFlights;
    private CancellationTokenSource? _loading;

    public MainViewModel(IFilePicker files, AppSettings settings)
    {
        _files = files;
        _settings = settings;

        _rates = new ChartViewModel("chart_rates", "unit_deg_per_s", "missing_rates", Viewport);
        _pid = new ChartViewModel("chart_pid", "unit_raw", "missing_pid", Viewport);
        _motors = new ChartViewModel("chart_motors", "unit_raw", "missing_motors", Viewport);
        _throttle = new ChartViewModel("chart_throttle", "unit_percent", "missing_throttle", Viewport) { FixedRange = (0, 100) };
        _extra = new ChartViewModel("chart_extra", "unit_raw", "missing_extra", Viewport);
        Charts = [_rates, _pid, _motors, _throttle, _extra];

        Extra = new ChoiceOption("extra", "off", ExtraIds);
        if (settings.ToolOptions.GetValueOrDefault("log.extra") is { } saved)
            Extra.Saved = saved;
        Extra.Changed += () =>
        {
            settings.ToolOptions["log.extra"] = Extra.Saved;
            settings.TrySave();
            FillExtraChart();
            OnPropertyChanged(nameof(ShowExtra));
        };

        LogPage = new PageViewModel("log");
        Replay = new ReplayViewModel(Viewport, Charts);
        Tools =
        [
            new StepTool(settings), new SpectrumTool(settings), new ThrottleTool(settings), new TimeTool(settings), new ErrorTool(settings),
            new HintsTool(settings), new StatisticsTool(settings), new SetupTool(settings), new SlidersTool(settings), new FilterTool(settings), new PidTool(settings),
            new TuneTool(settings), new PredictTool(settings), new FilterFinderTool(settings), new MotorTool(settings), new PropwashTool(settings), new RankingTool(settings),
            new GuideTool(settings), new SymptomTool(settings), new WordsTool(settings),
        ];
        Guide = Tools.OfType<GuideTool>().Single();
        // The simple pages come first and the dictionary last.
        PageViewModel[] first =
        [
            Guide, Tools.OfType<SymptomTool>().Single(), Tools.OfType<TuneTool>().Single(), Tools.OfType<PredictTool>().Single(), Tools.OfType<FilterFinderTool>().Single(), Tools.OfType<MotorTool>().Single(),
            Tools.OfType<PropwashTool>().Single(), Tools.OfType<RankingTool>().Single(), LogPage,
        ];
        PageViewModel[] last = [Replay, Tools.OfType<WordsTool>().Single()];
        Pages = [.. first, .. Tools.Except(first).Except(last), .. last];
        ShowAllPages = settings.ToolOptions.GetValueOrDefault(AllPagesKey) == "1";
        SelectedPage = Guide;

        Viewport.CursorChanged += () =>
        {
            foreach (ChartViewModel chart in Charts)
                chart.ShowValuesAtCursor();
            OnPropertyChanged(nameof(CursorText));
            if (Viewport.Cursor is { } time)
                Replay.FollowCursor(time);
        };
        Viewport.SelectionChanged += () =>
        {
            OnPropertyChanged(nameof(SelectionText));
            ZoomToSelectionCommand.NotifyCanExecuteChanged();
            ClearSelectionCommand.NotifyCanExecuteChanged();
            if (SelectedFlight is { } flight && flight.Range != Viewport.Selection)
            {
                flight.Range = Viewport.Selection;
                UpdateTools();
            }
        };
    }

    private static Loc L => Loc.Instance;

    public TimeViewport Viewport { get; } = new();

    public IReadOnlyList<ChartViewModel> Charts { get; }

    public ObservableCollection<FlightViewModel> Flights { get; } = [];

    public PageViewModel LogPage { get; }

    public IReadOnlyList<ToolViewModel> Tools { get; }

    public ReplayViewModel Replay { get; }

    public GuideTool Guide { get; }

    /// <summary>All pages, also the ones that are hidden for beginners.</summary>
    public IReadOnlyList<PageViewModel> Pages { get; }

    private const string AllPagesKey = "pages.all";

    /// <summary>These pages are enough for the first tunes. The others are one click away.</summary>
    private static readonly string[] BeginnerPages = ["guide", "symptoms", "tune", "predict", "motors", "log", "step", "replay", "words"];

    public IReadOnlyList<PageViewModel> VisiblePages => ShowAllPages ? Pages : [.. Pages.Where(page => BeginnerPages.Contains(page.Id))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PagesButtonText))]
    public partial bool ShowAllPages { get; set; }

    public string PagesButtonText => ShowAllPages ? L["pages_fewer"] : L.Format("pages_more", Pages.Count - BeginnerPages.Length);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogPage), nameof(IsReplayPage), nameof(IsGuidePage), nameof(SelectedTool), nameof(IsToolPage))]
    public partial PageViewModel SelectedPage { get; set; }

    public bool IsGuidePage => SelectedPage == Guide;

    public bool IsLogPage => SelectedPage == LogPage;

    public bool IsReplayPage => SelectedPage == Replay;

    public bool IsToolPage => SelectedTool is not null && !IsGuidePage;

    public ToolViewModel? SelectedTool => SelectedPage as ToolViewModel;

    private static readonly string[] ExtraIds = ["off", nameof(Signal.PidError), nameof(Signal.PidSum), "stickrate", "rpm", "battery", "debug03", "debug47"];

    /// <summary>What the additional chart of the log viewer shows.</summary>
    public ChoiceOption Extra { get; }

    public bool ShowExtra => Extra.Value != "off";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFlight), nameof(IsSynthetic), nameof(ShowWelcome))]
    [NotifyCanExecuteChangedFor(nameof(ShowAllCommand), nameof(ZoomInCommand), nameof(ZoomOutCommand), nameof(PanLeftCommand), nameof(PanRightCommand))]
    public partial FlightViewModel? SelectedFlight { get; set; }

    [ObservableProperty]
    public partial Axis Axis { get; set; }

    [ObservableProperty]
    public partial bool FitVisibleRange { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWelcome))]
    [NotifyCanExecuteChangedFor(nameof(CancelLoadingCommand))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial double LoadingProgress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorText { get; set; }

    [ObservableProperty]
    public partial bool ShowShortcuts { get; set; }

    /// <summary>The help about recording a useful log.</summary>
    [ObservableProperty]
    public partial bool ShowRecording { get; set; }

    public bool HasFlight => SelectedFlight is not null;

    public bool HasError => ErrorText is not null;

    public bool IsSynthetic => SelectedFlight?.Log.IsSynthetic == true;

    public bool ShowWelcome => !HasFlight && !IsLoading;

    public string CursorText => Viewport.Cursor is { } time ? L.Format("status_cursor", time) : "";

    public string SelectionText
    {
        get
        {
            if (Viewport.Selection is not { } s || SelectedFlight is not { } flight)
                return L["status_no_selection"];
            double[] time = flight.Log.Time;
            int samples = SampleTiming.IndexAt(time, s.End) - SampleTiming.IndexAt(time, s.Start) + 1;
            return L.Format("status_selection", s.Start, s.End, s.End - s.Start, samples, 1 / (s.End - s.Start));
        }
    }

    public string Language
    {
        get => L.Language;
        set
        {
            if (value == L.Language)
                return;
            L.SetLanguage(value);
            _settings.Language = value;
            if (!_settings.TrySave())
                ErrorText = L["error_settings_not_saved"];

            OnPropertyChanged();
            OnPropertyChanged(nameof(CursorText));
            OnPropertyChanged(nameof(SelectionText));
            OnPropertyChanged(nameof(PagesButtonText));
            foreach (ChartViewModel chart in Charts)
                chart.RefreshTexts();
            foreach (FlightViewModel flight in Flights)
                flight.RefreshTexts();
            Extra.RefreshTexts();
            NameFlights();
            foreach (PageViewModel page in Pages)
                page.RefreshTexts();
            UpdateTools();
        }
    }

    // ---------- opening logs ----------

    [RelayCommand]
    private Task OpenAsync()
    {
        IReadOnlyList<string> paths = _files.PickLogs();
        return paths.Count > 0 ? LoadFilesAsync(paths) : Task.CompletedTask;
    }

    /// <summary>Opens more logs without closing the current ones, to compare them.</summary>
    [RelayCommand]
    private Task AddAsync()
    {
        IReadOnlyList<string> paths = _files.PickLogs();
        return paths.Count > 0 ? LoadFilesAsync(paths, keepOpen: true) : Task.CompletedTask;
    }

    /// <summary>Opens the flight after a change. It becomes the main flight, the old one stays for comparison.</summary>
    [RelayCommand]
    private Task AddAfterAsync()
    {
        IReadOnlyList<string> paths = _files.PickLogs();
        return paths.Count > 0 ? LoadFilesAsync(paths, keepOpen: true, isAfter: true) : Task.CompletedTask;
    }

    private FlightViewModel? OtherFlight => Flights.FirstOrDefault(flight => flight.IsCompared && !flight.IsMain);

    private bool CanSwapFlights => OtherFlight is not null;

    /// <summary>Exchanges "before" and "after".</summary>
    [RelayCommand(CanExecute = nameof(CanSwapFlights))]
    private void SwapFlights()
    {
        if (OtherFlight is { } other)
            CompareWith(other);
    }

    /// <summary>Makes a flight the main one and compares it only with the one that was selected until now.</summary>
    private void CompareWith(FlightViewModel after)
    {
        FlightViewModel? before = SelectedFlight;
        _isUpdatingFlights = true;
        foreach (FlightViewModel flight in Flights)
            flight.IsCompared = flight == before;
        _isUpdatingFlights = false;
        SelectedFlight = after;
    }

    [RelayCommand]
    private void CloseFlight(FlightViewModel flight)
    {
        int index = Flights.IndexOf(flight);
        if (index < 0)
            return;
        Flights.RemoveAt(index);
        if (SelectedFlight == flight || SelectedFlight is null)
            SelectedFlight = Flights.Count > 0 ? Flights[Math.Min(index, Flights.Count - 1)] : null;
        flight.PropertyChanged -= OnFlightChanged;
        NameFlights();
        UpdateComparison();
    }

    [RelayCommand]
    private Task OpenDemoAsync() => LoadAsync((progress, cancel) =>
    {
        // The demo is turned into CSV text first, so it uses the same reader as a real file.
        byte[] csv = Encoding.UTF8.GetBytes(SyntheticLog.CreateCsv());
        using var stream = new MemoryStream(csv);
        return new LoadResult(CsvLogReader.Read(stream, SyntheticLog.FileName, progress, cancel), []);
    });

    [RelayCommand]
    private async Task SaveDemoAsync()
    {
        if (_files.PickSaveCsv(SyntheticLog.FileName) is not { } path)
            return;
        try
        {
            await Task.Run(() => File.WriteAllText(path, SyntheticLog.CreateCsv()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorText = L.Format("error_cannot_write", Path.GetFileName(path), e.Message);
        }
    }

    [ObservableProperty]
    public partial bool IsSaving { get; private set; }

    private static readonly string[] ReportPages = ["guide", "step", "tune", "filterfinder", "spectrum", "motors", "propwash", "ranking"];

    /// <summary>Saves the most important pages together as one web page.</summary>
    [RelayCommand(CanExecute = nameof(HasFlight))]
    private async Task SaveReportAsync()
    {
        if (SelectedFlight is not { } flight || _files.PickSaveHtml($"{Path.GetFileNameWithoutExtension(flight.Log.SourceName)}-{flight.Log.FlightNumber}-overshoot.html") is not { } path)
            return;
        ToolViewModel[] tools = [.. ReportPages.Select(id => Tools.First(tool => tool.Id == id))];
        await SaveAsync(path, () => File.WriteAllText(path, ReportWriter.Create(flight.Log, [.. tools.Select(tool => (tool.Title, tool.CalculateNow(CancellationToken.None)))])));
    }

    /// <summary>Saves the flight, or only the selected part, as a table for other programs.</summary>
    [RelayCommand(CanExecute = nameof(HasFlight))]
    private async Task SaveCsvAsync()
    {
        if (SelectedFlight is not { } flight || _files.PickSaveCsv($"{Path.GetFileNameWithoutExtension(flight.Log.SourceName)}-{flight.Log.FlightNumber}.csv") is not { } path)
            return;
        await SaveAsync(path, () =>
        {
            using StreamWriter file = File.CreateText(path);
            CsvExport.Write(file, flight.Log, flight.Range);
        });
    }

    private async Task SaveAsync(string path, Action save)
    {
        IsSaving = true;
        try
        {
            await Task.Run(save);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorText = L.Format("error_cannot_write", Path.GetFileName(path), e.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Opens files from the menu, from drag and drop or from the command line.</summary>
    public Task LoadFilesAsync(IReadOnlyList<string> paths, bool keepOpen = false, bool isAfter = false) => LoadAsync((progress, cancel) =>
    {
        var flights = new List<FlightLog>();
        var errors = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            int filesDone = i;
            var fileProgress = new DirectProgress(share => progress.Report((filesDone + share) / paths.Count));
            string name = Path.GetFileName(paths[i]);
            try
            {
                flights.AddRange(LogFile.Read(paths[i], fileProgress, cancel));
            }
            catch (LogReadException e)
            {
                errors.Add(L.Format($"error_{e.Code}", name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add(L.Format("error_cannot_read", name, e.Message));
            }
        }
        return new LoadResult(flights, errors);
    }, keepOpen, isAfter);

    private sealed record LoadResult(IReadOnlyList<FlightLog> Flights, IReadOnlyList<string> Errors);

    /// <summary>Runs the reading in the background, so the window never freezes.</summary>
    private async Task LoadAsync(Func<IProgress<double>, CancellationToken, LoadResult> read, bool keepOpen = false, bool isAfter = false)
    {
        _loading?.Cancel();
        using var loading = new CancellationTokenSource();
        _loading = loading;

        ErrorText = null;
        LoadingProgress = 0;
        IsLoading = true;
        try
        {
            var progress = new Progress<double>(share =>
            {
                if (_loading == loading)
                    LoadingProgress = share;
            });
            LoadResult result = await Task.Run(() => read(progress, loading.Token), loading.Token);
            if (_loading != loading)
                return; // the user already opened something else

            if (result.Flights.Count > 0)
            {
                bool isAdding = keepOpen && Flights.Count > 0;
                if (!isAdding)
                {
                    SelectedFlight = null;
                    Flights.Clear();
                }
                FlightViewModel[] added = [.. result.Flights.Select(log => new FlightViewModel(log))];
                foreach (FlightViewModel flight in added)
                {
                    flight.PropertyChanged += OnFlightChanged;
                    Flights.Add(flight);
                }
                NameFlights();
                // One file often contains several flights. Very short ones are usually only arming tests.
                FlightViewModel longest = added.MaxBy(flight => flight.Log.Duration)!;
                if (isAdding && isAfter)
                    CompareWith(longest);
                else if (isAdding)
                    longest.IsCompared = true;
                else
                    SelectedFlight = longest;
            }
            if (result.Errors.Count > 0)
                ErrorText = string.Join(Environment.NewLine, result.Errors);
        }
        catch (OperationCanceledException)
        {
            // The user cancelled. The log that was open before stays open.
        }
        finally
        {
            if (_loading == loading)
            {
                _loading = null;
                IsLoading = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsLoading))]
    private void CancelLoading() => _loading?.Cancel();

    [RelayCommand]
    private void CloseError() => ErrorText = null;

    // ---------- charts ----------

    partial void OnSelectedFlightChanged(FlightViewModel? value)
    {
        _ = Replay.SetFlightAsync(value?.Log);
        if (value is null)
            return;
        (double Start, double End)? range = value.Range;
        Viewport.Open(value.Log.Duration, value.Log.Events);
        if (range is { } r)
            Viewport.Select(r.Start, r.End);
        UpdateComparison();
        FillExtraChart();
        FillAxisCharts();
        FillWholeQuadCharts();
    }

    partial void OnAxisChanged(Axis value)
    {
        FillAxisCharts();
        FillExtraChart();
    }

    partial void OnFitVisibleRangeChanged(bool value)
    {
        foreach (ChartViewModel chart in Charts)
            chart.FitVisibleRange = value;
    }

    partial void OnShowAllPagesChanged(bool value)
    {
        if (value)
            _settings.ToolOptions[AllPagesKey] = "1";
        else
            _settings.ToolOptions.Remove(AllPagesKey);
        _settings.TrySave();
        // The list on the screen loses its selection when its entries are replaced.
        PageViewModel page = SelectedPage ?? Guide;
        OnPropertyChanged(nameof(VisiblePages));
        SelectedPage = VisiblePages.Contains(page) ? page : Guide;
    }

    partial void OnSelectedPageChanged(PageViewModel value)
    {
        foreach (ToolViewModel tool in Tools ?? [])
            tool.SetActive(tool == value);
    }

    private void OnFlightChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FlightViewModel.IsCompared) || _isUpdatingFlights)
            return;
        var changed = (FlightViewModel)sender!;
        if (changed.IsCompared && !changed.IsMain && Flights.Count(flight => flight.IsCompared || flight.IsMain) > MostCompared)
        {
            changed.IsCompared = false;
            ErrorText = L.Format("compare_too_many", MostCompared);
            return;
        }
        UpdateComparison();
    }

    /// <summary>Decides which flights are compared. A flight keeps its colour as long as it is included.</summary>
    private void UpdateComparison()
    {
        _isUpdatingFlights = true;
        foreach (FlightViewModel flight in Flights)
            flight.IsMain = flight == SelectedFlight;
        // Selecting another flight can make it one too many.
        while (Flights.Count(flight => flight.IsCompared || flight.IsMain) > MostCompared)
            Flights.Last(flight => flight.IsCompared && !flight.IsMain).IsCompared = false;
        foreach (FlightViewModel flight in Flights)
        {
            if (!flight.IsCompared && !flight.IsMain)
                flight.Color = null;
        }
        foreach (FlightViewModel flight in Flights)
        {
            if (flight.IsCompared || flight.IsMain)
                flight.Color ??= ChartColors.Flights.First(color => Flights.All(other => other.Color != color));
        }
        _isUpdatingFlights = false;
        UpdateTools();
    }

    /// <summary>Gives the tools the selected flight and after it the ones to compare.</summary>
    private void UpdateTools()
    {
        ToolInput[] inputs =
        [
            .. Flights.Where(flight => flight.IsMain || flight.IsCompared).OrderByDescending(flight => flight.IsMain)
                .Select(flight => new ToolInput(flight.Log, flight.Range, flight.ShortName, flight.Color!))
        ];
        Tools.OfType<RankingTool>().Single().AllFlights = [.. Flights.Select(flight => new ToolInput(flight.Log, flight.Range, flight.ShortName, flight.Color ?? ""))];
        foreach (ToolViewModel tool in Tools)
            tool.SetFlights(inputs);
        SaveReportCommand.NotifyCanExecuteChanged();
        SaveCsvCommand.NotifyCanExecuteChanged();
        SwapFlightsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Short names: "Flight 2" is enough within one file, otherwise the file name is needed too.</summary>
    private void NameFlights()
    {
        bool oneFile = Flights.Select(flight => flight.Log.SourceName).Distinct().Count() <= 1;
        foreach (FlightViewModel flight in Flights)
        {
            string number = L.Format("flight_short", flight.Log.FlightNumber);
            flight.ShortName = oneFile ? number : $"{Path.GetFileNameWithoutExtension(flight.Log.SourceName)} · {number}";
        }
    }

    /// <summary>The additional chart that the user can choose.</summary>
    private void FillExtraChart()
    {
        if (SelectedFlight?.Log is not { } log)
            return;
        string[] colors = [Blue, Orange, Aqua, Yellow];
        SeriesViewModel Calculated(string key, string color, string fields, float[]? values, params object[] names) => new(key, color, fields, log.Time, values, names);
        SeriesViewModel[] Debug(int first) => [.. colors.Select((color, i) => Calculated("series_debug", color, $"debug[{first + i}]", log.Get($"debug[{first + i}]"), first + i))];
        _extra.UnitKey = Extra.Value switch
        {
            nameof(Signal.PidError) or "stickrate" => "unit_deg_per_s",
            "rpm" => "unit_hz",
            "battery" => "unit_percent",
            _ => "unit_raw",
        };
        _extra.Show(log.Time, Extra.Value switch
        {
            nameof(Signal.PidError) => [Calculated("choice_PidError", Blue, $"{FlightFields.Setpoint(Axis)}, {FlightFields.Gyro(Axis)}", Signals.Read(log, Signal.PidError, Axis).Values)],
            nameof(Signal.PidSum) => [Calculated("choice_PidSum", Blue, $"{FlightFields.P(Axis)}, {FlightFields.I(Axis)}", Signals.Read(log, Signal.PidSum, Axis).Values)],
            "stickrate" =>
            [
                Calculated("choice_stickrate", Blue, $"rcCommand[{(int)Axis}], rates_type", Signals.StickRate(log, Axis)),
                Line(log, "series_setpoint", Orange, FlightFields.Setpoint(Axis)),
            ],
            "rpm" => [.. colors.Select((color, i) => Calculated("series_motor", color, $"eRPM[{i}], motor_poles", Signals.MotorHz(log, i), i + 1))],
            "battery" =>
            [
                Calculated("series_battery_percent", Blue, "vbatLatest, vbatcellvoltage, vbatref", Signals.BatteryPercent(log)),
            ],
            "debug03" => Debug(0),
            "debug47" => Debug(4),
            _ => [],
        });
    }

    /// <summary>The charts that show only roll, pitch or yaw.</summary>
    private void FillAxisCharts()
    {
        if (SelectedFlight?.Log is not { } log)
            return;

        // The first line is drawn at the back.
        _rates.Show(log.Time,
        [
            new SeriesViewModel("series_gyro_unfiltered", Grey, FlightFields.GyroUnfiltered(Axis), log.Time, FlightFields.GyroUnfilteredValues(log, Axis)),
            Line(log, "series_gyro", Blue, FlightFields.Gyro(Axis)),
            Line(log, "series_setpoint", Orange, FlightFields.Setpoint(Axis)),
        ]);
        _pid.Show(log.Time,
        [
            Line(log, "series_p", Blue, FlightFields.P(Axis)),
            Line(log, "series_i", Orange, FlightFields.I(Axis)),
            Line(log, "series_d", Aqua, FlightFields.D(Axis)),
            Line(log, "series_f", Yellow, FlightFields.F(Axis)),
        ]);
    }

    /// <summary>The charts that are the same for every axis.</summary>
    private void FillWholeQuadCharts()
    {
        if (SelectedFlight?.Log is not { } log)
            return;

        string[] colors = [Blue, Orange, Aqua, Yellow];
        _motors.Show(log.Time,
            [.. colors.Select((color, i) => new SeriesViewModel("series_motor", color, FlightFields.Motor(i), log.Time, log.Get(FlightFields.Motor(i)), i + 1))]);
        _throttle.Show(log.Time,
            [new SeriesViewModel("series_throttle", Blue, FlightFields.ThrottleSetpoint, log.Time, FlightFields.ThrottlePercent(log))]);
    }

    private static SeriesViewModel Line(FlightLog log, string nameKey, string color, string field) =>
        new(nameKey, color, field, log.Time, log.Get(field));

    // ---------- moving around ----------

    /// <param name="step">1 = next page, -1 = previous page.</param>
    public void ChangePage(int step) =>
        SelectedPage = VisiblePages[(VisiblePages.ToList().IndexOf(SelectedPage) + step + VisiblePages.Count) % VisiblePages.Count];

    [RelayCommand]
    private void OpenPage(string id)
    {
        PageViewModel page = Pages.First(page => page.Id == id);
        if (!VisiblePages.Contains(page))
            ShowAllPages = true;
        SelectedPage = page;
    }

    /// <summary>Shows a moment of the flight in the log viewer.</summary>
    [RelayCommand]
    private void OpenMoment(double time)
    {
        SelectedPage = LogPage;
        Viewport.SetRange(Math.Max(0, time - 0.7), time + 1.3);
        Viewport.MoveCursor(time);
    }

    [RelayCommand]
    private void ToggleAllPages() => ShowAllPages = !ShowAllPages;

    [RelayCommand]
    private void ShowAxis(Axis axis) => Axis = axis;

    [RelayCommand(CanExecute = nameof(HasFlight))]
    private void ShowAll() => Viewport.ShowAll();

    [RelayCommand(CanExecute = nameof(HasFlight))]
    private void ZoomIn() => Viewport.Zoom(0.7, ZoomCenter);

    [RelayCommand(CanExecute = nameof(HasFlight))]
    private void ZoomOut() => Viewport.Zoom(1 / 0.7, ZoomCenter);

    [RelayCommand(CanExecute = nameof(HasFlight))]
    private void PanLeft() => Viewport.Pan(-Viewport.Span * 0.2);

    [RelayCommand(CanExecute = nameof(HasFlight))]
    private void PanRight() => Viewport.Pan(Viewport.Span * 0.2);

    private bool HasSelection => Viewport.Selection is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ZoomToSelection()
    {
        if (Viewport.Selection is { } s)
            Viewport.SetRange(s.Start, s.End);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ClearSelection() => Viewport.ClearSelection();

    [RelayCommand]
    private void ToggleShortcuts() => ShowShortcuts = !ShowShortcuts;

    [RelayCommand]
    private void ToggleRecording() => ShowRecording = !ShowRecording;

    [RelayCommand]
    private void ToggleFitVisibleRange() => FitVisibleRange = !FitVisibleRange;

    /// <summary>Escape closes the topmost thing first.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (ShowShortcuts)
            ShowShortcuts = false;
        else if (ShowRecording)
            ShowRecording = false;
        else if (IsLoading)
            CancelLoading();
        else if (HasError)
            CloseError();
        else
            Viewport.ClearSelection();
    }

    /// <summary>Zoom around the mouse if it is over a visible part of a chart, otherwise around the middle.</summary>
    private double ZoomCenter =>
        Viewport.Cursor is { } time && time >= Viewport.Start && time <= Viewport.End
            ? time
            : (Viewport.Start + Viewport.End) / 2;

    /// <summary>Reports progress directly, without waiting for the window.</summary>
    private sealed class DirectProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
