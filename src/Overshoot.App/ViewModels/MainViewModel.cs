using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.Core.Demo;
using Overshoot.Core.Logs;

namespace Overshoot.App.ViewModels;

/// <summary>The brain of the main window: opens logs and fills the charts.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    // Colours that stay distinguishable on the dark background, also for colour-blind people.
    private const string Blue = "#338ced", Orange = "#e76624", Aqua = "#00a888", Yellow = "#d28e05", Grey = "#6b7480";

    private readonly IFilePicker _files;
    private readonly AppSettings _settings;
    private readonly ChartViewModel _rates;
    private readonly ChartViewModel _pid;
    private readonly ChartViewModel _motors;
    private readonly ChartViewModel _throttle;
    private CancellationTokenSource? _loading;

    public MainViewModel(IFilePicker files, AppSettings settings)
    {
        _files = files;
        _settings = settings;

        _rates = new ChartViewModel("chart_rates", "unit_deg_per_s", "missing_rates", Viewport);
        _pid = new ChartViewModel("chart_pid", "unit_raw", "missing_pid", Viewport);
        _motors = new ChartViewModel("chart_motors", "unit_raw", "missing_motors", Viewport);
        _throttle = new ChartViewModel("chart_throttle", "unit_percent", "missing_throttle", Viewport) { FixedRange = (0, 100) };
        Charts = [_rates, _pid, _motors, _throttle];

        Viewport.CursorChanged += () =>
        {
            foreach (ChartViewModel chart in Charts)
                chart.ShowValuesAtCursor();
            OnPropertyChanged(nameof(CursorText));
        };
        Viewport.SelectionChanged += () =>
        {
            OnPropertyChanged(nameof(SelectionText));
            ZoomToSelectionCommand.NotifyCanExecuteChanged();
            ClearSelectionCommand.NotifyCanExecuteChanged();
        };
    }

    private static Loc L => Loc.Instance;

    public TimeViewport Viewport { get; } = new();

    public IReadOnlyList<ChartViewModel> Charts { get; }

    public ObservableCollection<FlightViewModel> Flights { get; } = [];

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
            return L.Format("status_selection", s.Start, s.End, s.End - s.Start, samples);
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
            foreach (ChartViewModel chart in Charts)
                chart.RefreshTexts();
            foreach (FlightViewModel flight in Flights)
                flight.RefreshTexts();
        }
    }

    // ---------- opening logs ----------

    [RelayCommand]
    private Task OpenAsync()
    {
        IReadOnlyList<string> paths = _files.PickLogs();
        return paths.Count > 0 ? LoadFilesAsync(paths) : Task.CompletedTask;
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

    /// <summary>Opens files from the menu, from drag and drop or from the command line.</summary>
    public Task LoadFilesAsync(IReadOnlyList<string> paths) => LoadAsync((progress, cancel) =>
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
                if (Path.GetExtension(name).ToLowerInvariant() is ".bbl" or ".bfl")
                    throw new LogReadException(LogErrorCode.RawLogNotSupportedYet, name);
                using var stream = new FileStream(paths[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
                flights.AddRange(CsvLogReader.Read(stream, name, fileProgress, cancel));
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
    });

    private sealed record LoadResult(IReadOnlyList<FlightLog> Flights, IReadOnlyList<string> Errors);

    /// <summary>Runs the reading in the background, so the window never freezes.</summary>
    private async Task LoadAsync(Func<IProgress<double>, CancellationToken, LoadResult> read)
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
                SelectedFlight = null;
                Flights.Clear();
                foreach (FlightLog log in result.Flights)
                    Flights.Add(new FlightViewModel(log));
                SelectedFlight = Flights[0];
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
        if (value is null)
            return;
        Viewport.Open(value.Log.Duration);
        FillAxisCharts();
        FillWholeQuadCharts();
    }

    partial void OnAxisChanged(Axis value) => FillAxisCharts();

    partial void OnFitVisibleRangeChanged(bool value)
    {
        foreach (ChartViewModel chart in Charts)
            chart.FitVisibleRange = value;
    }

    /// <summary>The charts that show only roll, pitch or yaw.</summary>
    private void FillAxisCharts()
    {
        if (SelectedFlight?.Log is not { } log)
            return;

        // The first line is drawn at the back.
        _rates.Show(log.Time,
        [
            Line(log, "series_gyro_unfiltered", Grey, FlightFields.GyroUnfiltered(Axis)),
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
    private void ToggleFitVisibleRange() => FitVisibleRange = !FitVisibleRange;

    /// <summary>Escape closes the topmost thing first.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (ShowShortcuts)
            ShowShortcuts = false;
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
