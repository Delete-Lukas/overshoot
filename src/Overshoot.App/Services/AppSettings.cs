using System.Globalization;
using System.IO;
using System.Text.Json;
using Overshoot.App.Localization;

namespace Overshoot.App.Services;

/// <summary>What the app remembers between starts. Saved in %AppData%\Overshoot\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Overshoot", "settings.json");

    private string _path = DefaultPath;

    public string? Language { get; set; }

    /// <summary>What the user chose in the tools, for example "step.min_input" = "40".</summary>
    public Dictionary<string, string> ToolOptions { get; set; } = [];

    /// <summary>The saved language, or the language of Windows on the first start.</summary>
    public string LanguageOrDefault
    {
        get
        {
            string wanted = Language ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Loc.Languages.Contains(wanted) ? wanted : "en";
        }
    }

    /// <param name="path">Another file than the normal one, for tests.</param>
    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        AppSettings settings = Read(path);
        settings._path = path;
        return settings;
    }

    private static AppSettings Read(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // First start or damaged file: begin with the default settings.
            return new AppSettings();
        }
    }

    /// <summary>Returns false if saving failed. The app keeps working, it only forgets the choice.</summary>
    public bool TrySave()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(this));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
