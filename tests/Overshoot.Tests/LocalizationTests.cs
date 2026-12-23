using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Overshoot.App.Localization;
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

    private static string[] Placeholders(string text) => [.. PlaceholderPattern().Matches(text).Select(m => m.Value).Order()];

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [GeneratedRegex(@"\{\d[^}]*\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\{loc:T (\w+)\}")]
    private static partial Regex TextInXaml();
}
