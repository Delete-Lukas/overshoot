using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Overshoot.App;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.App.Tools;
using Overshoot.App.ViewModels;
using Overshoot.Core.Hints;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public partial class LocalizationTests
{
    private static readonly Dictionary<string, string> English = Loc.LoadTexts("en");

    [Theory]
    [InlineData("de")]
    [InlineData("fr")]
    public void Every_text_is_translated_with_the_same_placeholders(string language)
    {
        Dictionary<string, string> texts = Loc.LoadTexts(language);
        Assert.Equal(English.Keys.Order(), texts.Keys.Order());
        Assert.All(English, pair =>
        {
            Assert.False(string.IsNullOrWhiteSpace(texts[pair.Key]));
            Assert.Equal(Placeholders(pair.Value), Placeholders(texts[pair.Key]));
        });
    }

    [Fact]
    public void Every_notice_and_error_has_a_text()
    {
        Assert.All(Enum.GetNames<NoticeCode>(), name => Assert.Contains($"notice_{name}", English.Keys));
        Assert.All(Enum.GetNames<LogErrorCode>(), name => Assert.Contains($"error_{name}", English.Keys));
        Assert.All(Enum.GetNames<SettingGroup>(), name => Assert.Contains($"settings_{name}", English.Keys));
    }

    [Fact]
    public void Every_text_used_in_a_window_exists()
    {
        string app = Path.Combine(ThisFolder(), "..", "..", "src", "Overshoot.App");
        string[] used =
        [
            .. Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories)
                .Where(file => !file.Contains(@"\obj\"))
                .SelectMany(file => TextInXaml().Matches(File.ReadAllText(file)))
                .Select(match => match.Groups[1].Value)
        ];
        Assert.NotEmpty(used);
        Assert.All(used, key => Assert.Contains(key, English.Keys));
    }

    [Fact]
    public void Every_text_used_in_the_code_exists()
    {
        string app = Path.Combine(ThisFolder(), "..", "..", "src", "Overshoot.App");
        string[] used =
        [
            .. Directory.GetFiles(app, "*.cs", SearchOption.AllDirectories)
                .Where(file => !file.Contains(@"\obj\"))
                .SelectMany(file => TextInCode().Matches(File.ReadAllText(file)))
                .Select(match => match.Groups[1].Value)
        ];
        Assert.True(used.Length > 50);
        Assert.All(used, key => Assert.Contains(key, English.Keys));
    }

    [Fact]
    public void Every_page_option_choice_hint_and_event_has_a_text()
    {
        var app = new MainViewModel(new MainViewModelTests.NoFiles(), AppSettings.Load(Path.Combine(Path.GetTempPath(), "overshoot-does-not-exist.json")));
        Assert.All(app.Pages, page => Assert.Contains($"page_{page.Id}", English.Keys));
        Assert.All(app.Tools, tool => Assert.Contains($"help_{tool.Id}", English.Keys));
        ToolOption[] options = [app.Extra, .. app.Tools.SelectMany(tool => tool.Options)];
        Assert.All(options, option => Assert.Contains($"option_{option.Key}", English.Keys));
        Assert.All(options.OfType<ChoiceOption>().SelectMany(option => option.Choices), choice => Assert.Contains($"choice_{choice.Id}", English.Keys));
        Assert.All(Enum.GetNames<FlightEventKind>(), name => Assert.Contains($"event_{name}", English.Keys));
        Assert.All(Enum.GetNames<Confidence>(), name => Assert.Contains($"confidence_{name}", English.Keys));
        Assert.All(Enum.GetNames<HintCode>(), name => Assert.Contains($"hint_{name}_evidence", English.Keys));
    }

    [Fact]
    public void Licenses_are_inside_the_app()
    {
        string text = LicensesWindow.ReadAll();
        Assert.All((string[])["MIT License", "ScottPlot", "HelixToolkit", "GLFW", "ANGLE", ".NET"], part => Assert.Contains(part, text));
    }

    private static string[] Placeholders(string text) => [.. PlaceholderPattern().Matches(text).Select(m => m.Value).Order()];

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [GeneratedRegex(@"\{\d[^}]*\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("""(?:\bL|Instance)(?:\.Format\(|\[)"(\w+)""")]
    private static partial Regex TextInCode();

    [GeneratedRegex(@"\{loc:T (\w+)\}")]
    private static partial Regex TextInXaml();
}
