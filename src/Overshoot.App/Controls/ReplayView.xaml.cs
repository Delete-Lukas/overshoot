using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using HelixToolkit.Wpf;
using Microsoft.Win32;
using Overshoot.App.Localization;
using Overshoot.App.ViewModels;

namespace Overshoot.App.Controls;

/// <summary>Draws the quad, the artificial horizon, the sticks and the flight video.</summary>
public partial class ReplayView : UserControl
{
    // Betaflight's order: rear right, front right, rear left, front left. x is forward, y is left.
    private static readonly (double X, double Y)[] Motors = [(-0.8, -0.8), (0.8, -0.8), (-0.8, 0.8), (0.8, 0.8)];

    private readonly QuaternionRotation3D _rotation = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Stopwatch _clock = new();
    private readonly Ellipse _leftKnob, _rightKnob;
    private ReplayViewModel? _replay;
    private bool _hasVideo;

    public ReplayView()
    {
        InitializeComponent();
        BuildQuad();
        _leftKnob = BuildStick(LeftStick);
        _rightKnob = BuildStick(RightStick);
        DataContextChanged += (_, _) => Connect(DataContext as ReplayViewModel);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _replay is not null)
                _replay.IsPlaying = false;
        };
        Horizon.SizeChanged += (_, _) => Draw();
        // WPF measures the viewing angle sideways. This keeps the whole quad visible in a wide and flat window.
        View.SizeChanged += (_, _) => ((PerspectiveCamera)View.Camera!).FieldOfView =
            2 * 180 / Math.PI * Math.Atan(Math.Tan(20 * Math.PI / 180) * Math.Max(1, View.ActualWidth / Math.Max(1, View.ActualHeight)));
        _timer.Tick += (_, _) =>
        {
            double seconds = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            _replay?.Advance(seconds);
        };
    }

    private void Connect(ReplayViewModel? replay)
    {
        if (_replay is not null)
        {
            _replay.Moved -= OnMoved;
            _replay.PropertyChanged -= OnReplayChanged;
        }
        _replay = replay;
        if (replay is null)
            return;
        replay.Moved += OnMoved;
        replay.PropertyChanged += OnReplayChanged;
        Draw();
    }

    private void OnReplayChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReplayViewModel.IsPlaying):
                _clock.Restart();
                _timer.IsEnabled = _replay!.IsPlaying;
                SyncVideo(jump: true);
                break;
            case nameof(ReplayViewModel.Speed) or nameof(ReplayViewModel.VideoOffset):
                SyncVideo(jump: true);
                break;
            case nameof(ReplayViewModel.ShowHorizon) or nameof(ReplayViewModel.HasAttitude):
                Draw();
                break;
        }
    }

    private void OnMoved()
    {
        Draw();
        SyncVideo(jump: false);
    }

    // ---------- 3D ----------

    private void BuildQuad()
    {
        var body = new ModelVisual3D { Transform = new RotateTransform3D(_rotation) };
        Brush frame = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA0)), front = new SolidColorBrush(Color.FromRgb(0xE7, 0x66, 0x24)), rear = new SolidColorBrush(Color.FromRgb(0x33, 0x8C, 0xED));
        body.Children.Add(new BoxVisual3D { Length = 0.95, Width = 0.36, Height = 0.16, Fill = frame });
        body.Children.Add(new BoxVisual3D { Length = 0.6, Width = 0.24, Height = 0.16, Center = new Point3D(-0.05, 0, 0.16), Fill = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4E)) });
        // The arrow shows where the nose is.
        body.Children.Add(new ArrowVisual3D { Point1 = new Point3D(0.45, 0, 0.05), Point2 = new Point3D(1.05, 0, 0.05), Diameter = 0.09, HeadLength = 2.2, Fill = front });
        foreach ((double x, double y) in Motors)
        {
            body.Children.Add(new PipeVisual3D { Point1 = new Point3D(0, 0, 0), Point2 = new Point3D(x, y, 0), Diameter = 0.09, InnerDiameter = 0, Fill = frame });
            body.Children.Add(new PipeVisual3D { Point1 = new Point3D(x, y, 0), Point2 = new Point3D(x, y, 0.16), Diameter = 0.2, InnerDiameter = 0, Fill = frame });
            body.Children.Add(new PipeVisual3D { Point1 = new Point3D(x, y, 0.16), Point2 = new Point3D(x, y, 0.18), Diameter = 0.98, InnerDiameter = 0.9, ThetaDiv = 40, Fill = x > 0 ? front : rear });
        }
        Quad.Children.Add(body);
    }

    private void Draw()
    {
        if (_replay is not { } replay)
            return;
        _rotation.Quaternion = replay.Orientation;
        View.Visibility = replay.HasAttitude && !replay.ShowHorizon ? Visibility.Visible : Visibility.Collapsed;
        Horizon.Visibility = replay.HasAttitude && replay.ShowHorizon ? Visibility.Visible : Visibility.Collapsed;
        if (Horizon.Visibility == Visibility.Visible)
            DrawHorizon(replay.Angles.Roll, replay.Angles.Pitch);

        StickBox.Visibility = replay.Sticks is null ? Visibility.Collapsed : Visibility.Visible;
        if (replay.Sticks is { } sticks)
        {
            Move(_leftKnob, sticks.Yaw, sticks.Throttle);
            Move(_rightKnob, sticks.Roll, sticks.Pitch);
        }
    }

    // ---------- artificial horizon ----------

    /// <param name="pitch">Nose down is positive.</param>
    private void DrawHorizon(double roll, double pitch)
    {
        double width = Horizon.ActualWidth, height = Horizon.ActualHeight;
        if (width < 10 || height < 10)
            return;
        const double degreesVisible = 90;
        double perDegree = height / degreesVisible, far = (width + height) * 4;
        var world = new DrawingGroup();
        using (DrawingContext context = world.Open())
        {
            var line = new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0xEA, 0xED)), 1.5);
            context.PushTransform(new TranslateTransform(width / 2, height / 2));
            context.PushTransform(new RotateTransform(-roll));
            context.PushTransform(new TranslateTransform(0, -pitch * perDegree)); // nose down: the horizon moves up
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x3F, 0x66)), null, new Rect(-far / 2, -far, far, far));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x4A, 0x37, 0x26)), null, new Rect(-far / 2, 0, far, far));
            context.DrawLine(line, new Point(-far / 2, 0), new Point(far / 2, 0));
            for (int degrees = -80; degrees <= 80; degrees += 10)
            {
                if (degrees == 0)
                    continue;
                double y = -degrees * perDegree, half = degrees % 30 == 0 ? 60 : 30;
                context.DrawLine(line, new Point(-half, y), new Point(half, y));
                context.DrawText(new FormattedText(degrees.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 11, line.Brush, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(half + 6, y - 8));
            }
            context.Pop();
            context.Pop();
            var plane = new Pen((Brush)FindResource("WarningBrush"), 3);
            context.DrawLine(plane, new Point(-70, 0), new Point(-20, 0));
            context.DrawLine(plane, new Point(20, 0), new Point(70, 0));
            context.DrawEllipse(plane.Brush, null, new Point(0, 0), 3, 3);
            context.Pop();
        }
        Horizon.Background = new DrawingBrush(world)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height), Stretch = Stretch.None,
        };
    }

    // ---------- sticks ----------

    private static Ellipse BuildStick(Canvas canvas)
    {
        var line = (Brush)Application.Current.FindResource("LineBrush");
        canvas.Children.Add(new Rectangle { Width = 84, Height = 84, RadiusX = 8, RadiusY = 8, Fill = new SolidColorBrush(Color.FromArgb(0xC0, 0x0E, 0x10, 0x13)), Stroke = line });
        canvas.Children.Add(new Line { X1 = 42, X2 = 42, Y1 = 6, Y2 = 78, Stroke = line });
        canvas.Children.Add(new Line { X1 = 6, X2 = 78, Y1 = 42, Y2 = 42, Stroke = line });
        var knob = new Ellipse { Width = 14, Height = 14, Fill = (Brush)Application.Current.FindResource("AccentBrush") };
        canvas.Children.Add(knob);
        return knob;
    }

    private static void Move(Ellipse knob, double x, double y)
    {
        Canvas.SetLeft(knob, 42 + x * 34 - 7);
        Canvas.SetTop(knob, 42 - y * 34 - 7);
    }

    // ---------- video ----------

    private void OnOpenVideo(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = $"Video|*.mp4;*.mov;*.avi;*.mkv;*.wmv|{Loc.Instance["file_filter_all"]}|*.*" };
        if (dialog.ShowDialog() != true)
            return;
        VideoMessage.Text = "";
        _hasVideo = false;
        VideoBox.Visibility = VideoControls.Visibility = Visibility.Visible;
        Video.Source = new Uri(dialog.FileName);
        Video.Play(); // the file is only loaded when it is started
    }

    private void OnVideoOpened(object sender, RoutedEventArgs e)
    {
        _hasVideo = true;
        SyncVideo(jump: true);
    }

    private void OnVideoFailed(object sender, ExceptionRoutedEventArgs e)
    {
        CloseVideo();
        VideoMessage.Text = Loc.Instance.Format("video_failed", e.ErrorException.Message);
    }

    private void OnCloseVideo(object sender, RoutedEventArgs e) => CloseVideo();

    private void CloseVideo()
    {
        _hasVideo = false;
        Video.Close();
        Video.Source = null;
        VideoBox.Visibility = VideoControls.Visibility = Visibility.Collapsed;
    }

    private void OnShiftVideo(object sender, RoutedEventArgs e) =>
        _replay!.VideoOffset = Math.Round(_replay.VideoOffset + double.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture), 2);

    /// <summary>Keeps the video at the same moment as the log.</summary>
    /// <param name="jump">Set the position in any case. Otherwise only if it is clearly wrong, because every jump makes the video stutter.</param>
    private void SyncVideo(bool jump)
    {
        if (!_hasVideo || _replay is not { } replay)
            return;
        TimeSpan wanted = TimeSpan.FromSeconds(Math.Max(0, replay.Time + replay.VideoOffset));
        if (jump || !replay.IsPlaying || Math.Abs((Video.Position - wanted).TotalSeconds) > 0.3)
            Video.Position = wanted;
        if (replay.IsPlaying)
        {
            Video.SpeedRatio = replay.Speed;
            Video.Play();
        }
        else
        {
            Video.Pause();
        }
    }
}
