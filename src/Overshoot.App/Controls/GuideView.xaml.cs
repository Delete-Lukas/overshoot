using System.Windows;
using System.Windows.Controls;
using Overshoot.App.Tools;

namespace Overshoot.App.Controls;

/// <summary>Shows the <see cref="GuideTool"/>: lights, the next step, "did it help?" and the log check.</summary>
public partial class GuideView : UserControl
{
    public GuideView() => InitializeComponent();

    /// <summary>The part of the page that is saved as a picture.</summary>
    public FrameworkElement Picture => Page;

    private GuideStep? Step => (DataContext as ToolViewModel)?.Result.Guide?.Step;

    private void OnCopyCommands(object sender, RoutedEventArgs e) => Copy(Step?.Commands);

    private void OnCopyUndo(object sender, RoutedEventArgs e) => Copy(Step?.Undo);

    private static void Copy(string? text)
    {
        if (!string.IsNullOrEmpty(text))
            MainWindow.TryCopy(() => Clipboard.SetText(text));
    }
}
