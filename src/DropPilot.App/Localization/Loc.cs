using System.Globalization;
using System.Text.Json;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace DropPilot.App.Localization;

/// <summary>A language the interface can be shown in.</summary>
public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Interface texts. English is the base language: it is always loaded, and any key a translation
/// lacks falls back to it. Each language is one JSON file of "key": "text" pairs under
/// Assets/Lang; adding a language means adding a file. Files dropped in the "lang" folder of the
/// data directory are picked up too, so a translation can be tried without rebuilding.
/// </summary>
public static class Loc
{
    public const string DefaultLanguage = "en";

    private const string NameKey = "Language.Name";

    private static readonly Dictionary<string, Func<Stream>> Sources = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> _base = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _current = _base;

    /// <summary>Code of the language in use ("en", "es"…).</summary>
    public static string Language { get; private set; } = DefaultLanguage;

    /// <summary>Culture used for numbers and dates; follows the language in use.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(DefaultLanguage);

    public static IReadOnlyList<LanguageOption> Languages { get; private set; } = [new(DefaultLanguage, "English")];

    /// <summary>Finds the available languages and loads the requested one (or English).</summary>
    public static void Initialize(string? language, string? extraDirectory = null)
    {
        Sources.Clear();
        var assembly = typeof(Loc).Assembly.GetName().Name;
        foreach (var uri in AssetLoader.GetAssets(new Uri($"avares://{assembly}/Assets/Lang/"), null))
        {
            var code = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
            if (uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && code.Length > 0)
            {
                Sources[code] = () => AssetLoader.Open(uri);
            }
        }

        if (extraDirectory is not null && Directory.Exists(extraDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(extraDirectory, "*.json"))
            {
                Sources[Path.GetFileNameWithoutExtension(file)] = () => File.OpenRead(file);
            }
        }

        _base = Read(DefaultLanguage) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var languages = new List<LanguageOption>();
        foreach (var code in Sources.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            var texts = string.Equals(code, DefaultLanguage, StringComparison.OrdinalIgnoreCase) ? _base : Read(code);
            if (texts is not null)
            {
                languages.Add(new LanguageOption(code.ToLowerInvariant(), texts.GetValueOrDefault(NameKey, code)));
            }
        }

        // English first, then the rest by name.
        Languages =
        [
            .. languages.Where(static option => option.Code == DefaultLanguage),
            .. languages.Where(static option => option.Code != DefaultLanguage).OrderBy(static option => option.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
        Use(language);
    }

    /// <summary>Switches language. Texts already on screen do not change; the interface is rebuilt.</summary>
    public static void Use(string? language)
    {
        var code = Languages.FirstOrDefault(option => string.Equals(option.Code, language, StringComparison.OrdinalIgnoreCase))?.Code
                   ?? DefaultLanguage;
        _current = code == DefaultLanguage ? _base : Read(code) ?? _base;
        Language = code;
        try
        {
            Culture = CultureInfo.GetCultureInfo(code);
        }
        catch (CultureNotFoundException)
        {
            Culture = CultureInfo.GetCultureInfo(DefaultLanguage);
        }
    }

    /// <summary>Text for a key in the current language, in English if missing, or the key itself.</summary>
    public static string T(string key) =>
        _current.TryGetValue(key, out var text) || _base.TryGetValue(key, out text) ? text : key;

    /// <summary>Text for a key with its {0}, {1}… holes filled in.</summary>
    public static string T(string key, object? argument) => Fill(T(key), [argument]);

    public static string T(string key, object? first, object? second) => Fill(T(key), [first, second]);

    public static string T(string key, params object?[] arguments) => Fill(T(key), arguments);

    /// <summary>
    /// Text that depends on a quantity: uses "key.one" for exactly one and "key.other" otherwise.
    /// The count is passed as {0}, followed by any other arguments.
    /// </summary>
    public static string Count(string key, int count, params object?[] rest) =>
        Fill(T(count == 1 ? key + ".one" : key + ".other"), [count, .. rest]);

    private static string Fill(string format, object?[] arguments)
    {
        try
        {
            return string.Format(Culture, format, arguments);
        }
        catch (FormatException)
        {
            // A broken translation must never take the interface down.
            return format;
        }
    }

    private static Dictionary<string, string>? Read(string code)
    {
        if (!Sources.TryGetValue(code, out var open))
        {
            return null;
        }

        try
        {
            using var stream = open();
            using var document = JsonDocument.Parse(
                stream,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    texts[property.Name] = property.Value.GetString() ?? string.Empty;
                }
            }

            return texts;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>XAML shorthand for a translated text: <c>Text="{l:T Home.Queue.Title}"</c>.</summary>
public sealed class T : MarkupExtension
{
    public T()
    {
    }

    public T(string key) => Key = key;

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
