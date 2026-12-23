using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.App.ViewModels;

namespace Overshoot.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Draw the window with the processor. On some laptops with two graphics cards WPF windows stay
        // completely white otherwise. The charts are calculated by the processor in any case.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        AppSettings settings = AppSettings.Load();
        Loc.Instance.SetLanguage(settings.LanguageOrDefault);

        var files = new FilePicker();
        var viewModel = new MainViewModel(files, settings);
        new MainWindow(viewModel, files).Show();

        // "Open with Overshoot" in Windows Explorer passes the files as arguments.
        if (e.Args.Length > 0)
            _ = viewModel.LoadFilesAsync(e.Args);
    }

    /// <summary>Shows errors nobody expected instead of hiding them or closing the app.</summary>
    private void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"{Loc.Instance["error_unexpected"]}\n\n{e.Exception}", "Overshoot", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
