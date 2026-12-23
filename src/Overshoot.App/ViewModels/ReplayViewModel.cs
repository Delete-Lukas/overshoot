using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overshoot.App.Localization;
using Overshoot.App.Tools;
using Overshoot.Core.Logs;
using Overshoot.Core.Replay;

namespace Overshoot.App.ViewModels;

/// <summary>Plays the flight again: estimated orientation, sticks and optionally the flight video.</summary>
public sealed partial class ReplayViewModel(TimeViewport viewport, IReadOnlyList<ChartViewModel> charts) : PageViewModel("replay")
{
    private FlightLog? _log;
    private Attitude? _attitude;
    private float[]? _throttle;
    private double _largestRate = 1;
    private bool _isMoving;
    private int _loading;

    private static Loc L => Loc.Instance;

    /// <summary>The charts below the 3D view. They share the time with it.</summary>
    public IReadOnlyList<ChartViewModel> Charts { get; } = charts;

    public IReadOnlyList<double> Speeds { get; } = [0.1, 0.25, 0.5, 1, 2];

    [ObservableProperty]
    public partial double Speed { get; set; } = 1;

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial double Duration { get; private set; } = 1;

    /// <summary>The shown moment in seconds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText))]
    public partial double Time { get; set; }

    /// <summary>Artificial horizon instead of the 3D model.</summary>
    [ObservableProperty]
    public partial bool ShowHorizon { get; set; }

    /// <summary>The video starts this many seconds before (positive) or after the log.</summary>
    [ObservableProperty]
    public partial double VideoOffset { get; set; }

    public string TimeText => L.Format("replay_time", Time, Duration);

    /// <summary>Why nothing can be shown, or how good the estimate is.</summary>
    public string Message => _log is null ? "" : _attitude is null ? L["replay_no_gyro"] : L[_attitude.UsesAccelerometer ? "replay_estimated" : "replay_no_accelerometer"];

    public bool HasAttitude => _attitude is not null;

    public (double Roll, double Pitch, double Yaw) Angles { get; private set; }

    public string AnglesText => HasAttitude ? L.Format("replay_angles", Angles.Roll, -Angles.Pitch) : "";

    public Quaternion Orientation { get; private set; } = Quaternion.Identity;

    /// <summary>Stick positions from -1 to 1: throttle, yaw, pitch, roll. Null if they are not in the log.</summary>
    public (double Throttle, double Yaw, double Pitch, double Roll)? Sticks { get; private set; }

    /// <summary>A new moment is shown.</summary>
    public event Action? Moved;

    public async Task SetFlightAsync(FlightLog? log)
    {
        int loading = ++_loading;
        IsPlaying = false;
        _attitude = null;
        _log = log;
        Duration = Math.Max(log?.Duration ?? 1, 0.001);
        Time = 0;
        if (log is not null)
        {
            Attitude? attitude = await Task.Run(() => AttitudeEstimator.Estimate(log));
            if (loading != _loading)
                return; // another flight was opened in the meantime
            _attitude = attitude;
            _throttle = FlightFields.ThrottlePercent(log);
            _largestRate = Math.Max(1, new[] { Axis.Roll, Axis.Pitch, Axis.Yaw }.Max(axis => log.Get(FlightFields.Setpoint(axis))?.Max(Math.Abs) ?? 0));
        }
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasAttitude));
        Show();
    }

    /// <summary>The mouse moved over a chart. While playing, the replay decides about the time.</summary>
    public void FollowCursor(double time)
    {
        if (IsPlaying || _isMoving)
            return;
        _isMoving = true;
        Time = time;
        _isMoving = false;
    }

    /// <summary>Called for every picture while playing.</summary>
    public void Advance(double seconds)
    {
        double next = Time + seconds * Speed;
        if (next >= Duration)
        {
            next = Duration;
            IsPlaying = false;
        }
        Time = next;
        // Keep the played moment visible in zoomed charts.
        if (next > viewport.End || next < viewport.Start)
            viewport.SetRange(next, next + viewport.Span);
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (!IsPlaying && Time >= Duration)
            Time = 0;
        IsPlaying = !IsPlaying && _log is not null;
    }

    partial void OnTimeChanged(double value)
    {
        Show();
        if (_isMoving)
            return;
        _isMoving = true;
        viewport.MoveCursor(value);
        _isMoving = false;
    }

    private void Show()
    {
        if (_log is not { } log)
            return;
        int index = SampleTiming.IndexAt(log.Time, Time);
        if (_attitude is { } attitude)
        {
            System.Numerics.Quaternion q = attitude.Orientation[index];
            Orientation = new Quaternion(q.X, q.Y, q.Z, q.W);
            Angles = attitude.AnglesAt(index);
        }
        double? Stick(Axis axis) => log.Get(FlightFields.Setpoint(axis)) is { } values ? Math.Clamp(values[index] / _largestRate, -1, 1) : null;
        Sticks = Stick(Axis.Roll) is { } roll && Stick(Axis.Pitch) is { } pitch && Stick(Axis.Yaw) is { } yaw && _throttle is { } throttle
            ? (Math.Clamp(throttle[index] / 50 - 1, -1, 1), -yaw, pitch, roll) // a right turn is negative in the log
            : null;
        OnPropertyChanged(nameof(AnglesText));
        Moved?.Invoke();
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(AnglesText));
    }
}
