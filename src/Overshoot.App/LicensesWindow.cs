using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Overshoot.App.Localization;

namespace Overshoot.App;

/// <summary>Shows the licenses of Overshoot and of all packages. They are stored inside the .exe.</summary>
public sealed class LicensesWindow : Window
{
    public LicensesWindow()
    {
        string version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
        Title = $"Overshoot {version} · {Loc.Instance["licenses"]}";
        Width = 860;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBrush");
        Content = new TextBox
        {
            Text = ReadAll(), IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, Margin = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }

    public static string ReadAll()
    {
        Assembly app = Assembly.GetExecutingAssembly();
        IEnumerable<string> texts = app.GetManifestResourceNames().Where(name => name.StartsWith("Licenses.", StringComparison.Ordinal)).Order().Select(name =>
        {
            using var reader = new StreamReader(app.GetManifestResourceStream(name)!);
            return reader.ReadToEnd().ReplaceLineEndings();
        });
        return string.Join($"{Environment.NewLine}{Environment.NewLine}{new string('=', 100)}{Environment.NewLine}{Environment.NewLine}", texts);
    }
}
