using System.Text.Json;
using System.Text.RegularExpressions;

namespace DropPilot.Tests;

/// <summary>
/// The interface texts live in one JSON file per language. These tests keep the files in step
/// with each other and with the code that asks for the texts.
/// </summary>
public sealed partial class LanguageTests
{
    private const string BaseLanguage = "en";

    private static readonly string LanguageDirectory = Path.Combine(AppContext.BaseDirectory, "Lang");
    private static readonly string SourceDirectory = Path.Combine(AppContext.BaseDirectory, "AppSource");

    private static readonly Dictionary<string, Dictionary<string, string>> Languages = Directory
        .EnumerateFiles(LanguageDirectory, "*.json")
        .ToDictionary(static file => Path.GetFileNameWithoutExtension(file), Read, StringComparer.OrdinalIgnoreCase);

    public static TheoryData<string> Translations => [.. Languages.Keys.Where(static code => code != BaseLanguage)];

    public static TheoryData<string> AllLanguages => [.. Languages.Keys];

    private static Dictionary<string, string> Read(string file)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(file),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            Assert.Equal(JsonValueKind.String, property.Value.ValueKind);
            Assert.True(texts.TryAdd(property.Name, property.Value.GetString()!), $"{Path.GetFileName(file)} repeats {property.Name}");
        }

        return texts;
    }

    private static string[] Holes(string text) => [.. HolePattern().Matches(text).Select(static match => match.Groups[1].Value).Distinct().Order()];

    [Fact]
    public void English_and_Spanish_are_included()
    {
        Assert.Contains("en", Languages.Keys);
        Assert.Contains("es", Languages.Keys);
        Assert.Equal("English", Languages["en"]["Language.Name"]);
        Assert.Equal("Español", Languages["es"]["Language.Name"]);
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void A_translation_has_exactly_the_keys_of_the_base_language(string code)
    {
        var expected = Languages[BaseLanguage].Keys.Order(StringComparer.Ordinal).ToList();
        var actual = Languages[code].Keys.Order(StringComparer.Ordinal).ToList();
        Assert.Empty(expected.Except(actual));
        Assert.Empty(actual.Except(expected));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void A_translation_fills_the_same_holes_as_the_base_language(string code)
    {
        foreach (var (key, text) in Languages[BaseLanguage])
        {
            if (Languages[code].TryGetValue(key, out var translated))
            {
                Assert.True(Holes(text).SequenceEqual(Holes(translated)), $"{code}: {key} does not use the same {{n}} holes as English");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void Every_text_is_a_valid_format(string code)
    {
        var arguments = new object[] { "a", "b", "c", "d", "e", "f" };
        foreach (var (key, text) in Languages[code])
        {
            var exception = Record.Exception(() => string.Format(System.Globalization.CultureInfo.InvariantCulture, text, arguments));
            Assert.True(exception is null, $"{code}: {key} is not a valid format: {text}");
        }
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void Texts_that_depend_on_a_quantity_come_in_pairs(string code)
    {
        var keys = Languages[code].Keys;
        foreach (var key in keys.Where(static key => key.EndsWith(".one", StringComparison.Ordinal)))
        {
            Assert.Contains(key[..^".one".Length] + ".other", keys);
        }
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void Texts_describe_watching_and_earning_not_extracting(string code)
    {
        foreach (var (key, text) in Languages[code])
        {
            Assert.False(BiasedWording().IsMatch(text), $"{code}: {key} — \"{text}\"");
        }
    }

    [Fact]
    public void Every_text_the_views_ask_for_exists()
    {
        var known = Languages[BaseLanguage];
        var asked = Directory.EnumerateFiles(SourceDirectory, "*.axaml", SearchOption.AllDirectories)
            .SelectMany(static file => MarkupKey().Matches(File.ReadAllText(file)).Select(match => (Key: match.Groups[1].Value, File: Path.GetFileName(file))))
            .ToList();
        Assert.NotEmpty(asked);
        Assert.Empty(asked.Where(item => !known.ContainsKey(item.Key)).Select(static item => $"{item.Key} ({item.File})"));
    }

    [Fact]
    public void Every_text_the_code_asks_for_exists()
    {
        var known = Languages[BaseLanguage];

        // A key is any quoted "Group.Name" whose group is one the language file has.
        var groups = known.Keys.Select(static key => key[..key.IndexOf('.', StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var asked = Directory.EnumerateFiles(SourceDirectory, "*.cs", SearchOption.AllDirectories)
            .SelectMany(static file => CodeKey().Matches(File.ReadAllText(file)).Select(match => (Key: match.Groups[1].Value, File: Path.GetFileName(file))))
            .Where(item => groups.Contains(item.Key[..item.Key.IndexOf('.', StringComparison.Ordinal)]))
            .ToList();
        Assert.NotEmpty(asked);
        Assert.Empty(asked
            .Where(item => !known.ContainsKey(item.Key) && !(known.ContainsKey(item.Key + ".one") && known.ContainsKey(item.Key + ".other")))
            .Select(static item => $"{item.Key} ({item.File})"));
    }

    [Fact]
    public void No_view_carries_text_that_cannot_be_translated()
    {
        // Text="…" and friends must come from a binding or from the language file. Symbols and
        // separators (" · ", "?") are fine.
        var offenders = Directory.EnumerateFiles(SourceDirectory, "*.axaml", SearchOption.AllDirectories)
            .SelectMany(static file => FixedText().Matches(File.ReadAllText(file))
                .Select(static match => match.Groups[1].Value)
                .Where(static text => text.Any(char.IsLetter))
                .Select(text => $"{Path.GetFileName(file)}: \"{text}\""))
            .ToList();
        Assert.Empty(offenders);
    }

    [GeneratedRegex(@"\{(\d+)[^}]*\}")]
    private static partial Regex HolePattern();

    [GeneratedRegex(@"\{l:T\s+([A-Za-z0-9_.]+)\}")]
    private static partial Regex MarkupKey();

    [GeneratedRegex("\"([A-Z][A-Za-z0-9]*(?:\\.[A-Za-z0-9]+)+)\"")]
    private static partial Regex CodeKey();

    [GeneratedRegex("\\b(?:Text|Content|Header|PlaceholderText|ToolTip\\.Tip|Title)=\"(?!\\{)([^\"]*)\"")]
    private static partial Regex FixedText();

    [GeneratedRegex(@"\b(?:miner[oa]?s?|mining|mine[ds]?|minar|minad[oa]s?|minando|mina[ns]?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BiasedWording();
}
