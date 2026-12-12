using System.Text.Json;
using System.Text.RegularExpressions;

namespace InterpolatIt.Core.Tests;

/// <summary>The interface texts of the app (engine/src/InterpolatIt.App/Languages): every language has every text,
/// with the same placeholders as English.</summary>
public sealed partial class LanguageFileTests
{
    private static string Folder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "src", "InterpolatIt.App", "Languages");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("engine/src/InterpolatIt.App/Languages was not found above the test output.");
    }

    private static Dictionary<string, string> Read(string path)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;

    public static TheoryData<string> Languages()
    {
        var data = new TheoryData<string>();
        foreach (string file in Directory.GetFiles(Folder(), "*.json").Order()) data.Add(Path.GetFileNameWithoutExtension(file));
        return data;
    }

    [Fact]
    public void There_are_twenty_five_languages() => Assert.Equal(25, Directory.GetFiles(Folder(), "*.json").Length);

    [Theory]
    [MemberData(nameof(Languages))]
    public void A_language_has_every_text_with_the_placeholders_of_english(string language)
    {
        var english = Read(Path.Combine(Folder(), "en.json"));
        var texts = Read(Path.Combine(Folder(), language + ".json"));
        Assert.Equal(english.Keys.Order(), texts.Keys.Order());
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(texts[key]), $"{language}: '{key}' is empty");
            Assert.True(Placeholders(text).SequenceEqual(Placeholders(texts[key])), $"{language}: '{key}' has other placeholders");
            _ = string.Format(System.Globalization.CultureInfo.InvariantCulture, texts[key], new object[8]);
        }
        Assert.Equal("AI Video Frame Generation", texts["app.title"]);
    }

    private static IEnumerable<string> Placeholders(string text) => Placeholder().Matches(text).Select(m => m.Value).Order();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();
}
