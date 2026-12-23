using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace Overshoot.App.Localization;

/// <summary>
/// All texts of the app in the chosen language. The texts are in Localization/Strings/*.json.
/// When the language changes, every text on the screen updates by itself.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<string> Languages = ["en", "de", "fr"];

    public static Loc Instance { get; } = new();

    private Dictionary<string, string> _texts;

    private Loc()
    {
        Language = "en";
        Culture = CultureOf(Language);
        _texts = LoadTexts(Language);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Language { get; private set; }

    /// <summary>Decides how numbers look, for example 1'000.5 in Switzerland.</summary>
    public CultureInfo Culture { get; private set; }

    /// <summary>The text for a key. A forgotten text shows up as [key], so it is noticed.</summary>
    public string this[string key] => _texts.GetValueOrDefault(key, $"[{key}]");

    /// <summary>A text with numbers or names filled in at {0}, {1} and so on.</summary>
    public string Format(string key, params object[] values) => string.Format(Culture, this[key], values);

    public void SetLanguage(string language)
    {
        if (!Languages.Contains(language))
            language = "en";
        Language = language;
        Culture = CultureOf(language);
        _texts = LoadTexts(language);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    public static Dictionary<string, string> LoadTexts(string language)
    {
        using Stream stream = typeof(Loc).Assembly.GetManifestResourceStream($"Strings.{language}.json")
            ?? throw new InvalidOperationException($"No texts for language '{language}'.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static CultureInfo CultureOf(string language) =>
        CultureInfo.GetCultureInfo(language switch { "de" => "de-CH", "fr" => "fr-CH", _ => "en-US" });
}

/// <summary>Lets XAML use a text like this: Text="{loc:T open_log}".</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
