using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overshoot.App.Localization;
using Overshoot.App.ViewModels;
using Overshoot.Core.Logs;

namespace Overshoot.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        FillShortcutHelp();
    }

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
        if (e.Handled || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)
            || Keyboard.FocusedElement is MenuItem or ComboBox or ComboBoxItem or TextBox)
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
            case Key.H: command = _viewModel.ToggleFitVisibleRangeCommand; break;
        }

        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
            e.Handled = true;
        }
    }

    private void FillShortcutHelp()
    {
        // The left side is either a text key or, with "=" in front, the name of the key itself.
        (string Keys, string TextKey)[] rows =
        [
            ("=Ctrl+O", "open_log"), ("=Ctrl+D", "open_demo"), ("=1  2  3", "help_axis"),
            ("key_wheel", "help_zoom"), ("=+  −", "help_zoom"), ("key_drag", "help_pan"), ("=←  →", "help_pan"),
            ("key_double_click", "show_all"), ("=Home", "show_all"), ("key_shift_drag", "help_select"),
            ("=Z", "zoom_selection"), ("=H", "fit_visible"), ("=Esc", "help_escape"), ("=F1", "shortcuts"),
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
