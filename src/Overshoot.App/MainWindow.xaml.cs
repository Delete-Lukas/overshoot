using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.App.ViewModels;
using Overshoot.Core.Logs;

namespace Overshoot.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    private readonly IFilePicker _files;

    public MainWindow(MainViewModel viewModel, IFilePicker files)
    {
        InitializeComponent();
        _files = files;
        DataContext = _viewModel = viewModel;
        FillShortcutHelp();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ShowExtra))
                ShowExtraChart();
        };
        ShowExtraChart();
    }

    private void ShowExtraChart()
    {
        ExtraRow.MinHeight = _viewModel.ShowExtra ? 70 : 0;
        ExtraRow.Height = _viewModel.ShowExtra ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        ExtraSplit.Height = new GridLength(_viewModel.ShowExtra ? 6 : 0);
    }

    // ---------- pictures ----------

    private BitmapSource RenderPage()
    {
        FrameworkElement page = _viewModel.IsLogPage ? LogCharts : _viewModel.IsReplayPage ? Replay : _viewModel.IsGuidePage ? Guide.Picture : Tool.Picture;
        string flight = _viewModel.SelectedFlight?.Label ?? "";
        string warning = _viewModel.IsSynthetic ? $"{Loc.Instance["synthetic_short"]} · " : "";
        return ImageExport.Render(page, $"{warning}{_viewModel.SelectedPage.Title} · {flight} · Overshoot");
    }

    private void OnSavePicture(object sender, RoutedEventArgs e) => SavePicture();

    private void OnCopyPicture(object sender, RoutedEventArgs e) => CopyPicture();

    private void SavePicture()
    {
        if (_viewModel.SelectedFlight is not { } flight)
            return;
        BitmapSource picture = RenderPage();
        string name = $"{Path.GetFileNameWithoutExtension(flight.Log.SourceName)}-{flight.Log.FlightNumber}-{_viewModel.SelectedPage.Id}.png";
        if (_files.PickSavePng(name) is not { } path)
            return;
        try
        {
            ImageExport.SavePng(picture, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _viewModel.ErrorText = Loc.Instance.Format("error_cannot_write", Path.GetFileName(path), e.Message);
        }
    }

    private void CopyPicture()
    {
        if (_viewModel.HasFlight)
            TryCopy(() => Clipboard.SetImage(RenderPage()));
    }

    private void OnLicenses(object sender, RoutedEventArgs e) => new LicensesWindow { Owner = this }.ShowDialog();

    /// <summary>The clipboard belongs to all programs, so it can be busy for a moment.</summary>
    public static void TryCopy(Action copy)
    {
        try
        {
            copy();
        }
        catch (ExternalException)
        {
            if (Application.Current.MainWindow?.DataContext is MainViewModel viewModel)
                viewModel.ErrorText = Loc.Instance["error_clipboard"];
        }
    }

    private void OnCloseFlight(object sender, RoutedEventArgs e) =>
        _viewModel.CloseFlightCommand.Execute((FlightViewModel)((FrameworkElement)sender).DataContext);

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnLanguage(object sender, RoutedEventArgs e) => _viewModel.Language = (string)((MenuItem)sender).Tag;

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            _ = _viewModel.LoadFilesAsync(files);
        e.Handled = true;
    }

    /// <summary>
    /// Single-key shortcuts. They are handled here and not as KeyBinding, because an open menu
    /// or list needs the same keys for itself.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && HandleControlKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Handled || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)
            || Keyboard.FocusedElement is MenuItem or ComboBox or ComboBoxItem or TextBox or Slider)
        {
            return;
        }

        ICommand? command = null;
        object? parameter = null;
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1: (command, parameter) = (_viewModel.ShowAxisCommand, Axis.Roll); break;
            case Key.D2 or Key.NumPad2: (command, parameter) = (_viewModel.ShowAxisCommand, Axis.Pitch); break;
            case Key.D3 or Key.NumPad3: (command, parameter) = (_viewModel.ShowAxisCommand, Axis.Yaw); break;
            case Key.Home: command = _viewModel.ShowAllCommand; break;
            case Key.Add or Key.OemPlus: command = _viewModel.ZoomInCommand; break;
            case Key.Subtract or Key.OemMinus: command = _viewModel.ZoomOutCommand; break;
            case Key.Left: command = _viewModel.PanLeftCommand; break;
            case Key.Right: command = _viewModel.PanRightCommand; break;
            case Key.Z: command = _viewModel.ZoomToSelectionCommand; break;
            case Key.Space when _viewModel.IsReplayPage: command = _viewModel.Replay.PlayPauseCommand; break;
            case Key.H: command = _viewModel.ToggleFitVisibleRangeCommand; break;
        }

        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
            e.Handled = true;
        }
    }

    private bool HandleControlKey(Key key)
    {
        switch (key)
        {
            case Key.Tab when _viewModel.HasFlight:
                _viewModel.ChangePage(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                return true;
            case Key.S:
                SavePicture();
                return true;
            // In a text box, Ctrl+C copies the text.
            case Key.C when Keyboard.FocusedElement is not TextBox:
                CopyPicture();
                return true;
            default:
                return false;
        }
    }

    private void FillShortcutHelp()
    {
        // The left side is either a text key or, with "=" in front, the name of the key itself.
        (string Keys, string TextKey)[] rows =
        [
            ("=Ctrl+O", "open_log"), ("=Ctrl+Shift+O", "add_log"), ("=Ctrl+D", "open_demo"), ("=Ctrl+Tab", "help_pages"),
            ("=Ctrl+R", "save_report"), ("=Ctrl+S", "save_picture"), ("=Ctrl+C", "copy_picture"), ("=1  2  3", "help_axis"),
            ("key_wheel", "help_zoom"), ("=+  −", "help_zoom"), ("key_drag", "help_pan"), ("=←  →", "help_pan"),
            ("key_double_click", "show_all"), ("=Home", "show_all"), ("key_shift_drag", "help_select"),
            ("=Z", "zoom_selection"), ("key_space", "help_play"), ("=H", "fit_visible"), ("=Esc", "help_escape"), ("=F1", "shortcuts"),
        ];
        for (int row = 0; row < rows.Length; row++)
        {
            ShortcutGrid.RowDefinitions.Add(new RowDefinition());
            (string keys, string textKey) = rows[row];
            var left = new TextBlock { Style = (Style)FindResource("Value"), Margin = new Thickness(0, 3, 28, 3) };
            if (keys[0] == '=')
                left.Text = keys[1..];
            else
                left.SetBinding(TextBlock.TextProperty, TextBinding(keys));
            var right = new TextBlock { Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 3) };
            right.SetBinding(TextBlock.TextProperty, TextBinding(textKey));
            Grid.SetRow(left, row);
            Grid.SetRow(right, row);
            Grid.SetColumn(right, 1);
            ShortcutGrid.Children.Add(left);
            ShortcutGrid.Children.Add(right);
        }
    }

    private static System.Windows.Data.Binding TextBinding(string key) =>
        new($"[{key}]") { Source = Loc.Instance, Mode = System.Windows.Data.BindingMode.OneWay };
}
