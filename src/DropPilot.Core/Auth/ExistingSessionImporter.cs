using System.Text.Json;
using DropPilot.Core.Config;

namespace DropPilot.Core.Auth;

/// <summary>Credentials read from an existing cookie jar.</summary>
public sealed record ImportedCredentials(string AccessToken, string? DeviceId);

/// <summary>Preferences read from an existing settings file.</summary>
public sealed record ImportedPreferences(
    IReadOnlyList<string> Priority,
    IReadOnlyList<string> Exclude,
    PriorityMode? PriorityMode,
    bool? IncludeBadgesAndEmotes,
    bool? VerifyChannelDrops,
    bool? Notifications);

/// <summary>
/// One-time import of an already signed-in session: reads a JSON cookie jar
/// (<c>cookies.jar</c>) to get the token and the device id, and a neighboring
/// <c>settings.json</c> for the priority list, the exclusions and the priority mode.
/// Read-only; it never modifies or deletes the source files.
/// </summary>
public static class ExistingSessionImporter
{
    public const string CookieJarFileName = "cookies.jar";
    public const string SettingsFileName = "settings.json";

    private const string TokenCookie = "auth-token";
    private const string DeviceCookie = "unique_id";
    private const string CookieDomain = "twitch.tv";

    /// <summary>
    /// Looks for a folder with a cookie jar: first the given one, then the folders
    /// above the executable's (a few levels up).
    /// </summary>
    public static string? FindSourceDirectory(string? preferred, string startDirectory, int maxLevels = 5)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && File.Exists(Path.Combine(preferred, CookieJarFileName)))
        {
            return Path.GetFullPath(preferred);
        }

        var current = new DirectoryInfo(startDirectory);
        for (var level = 0; level <= maxLevels && current is not null; level++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, CookieJarFileName)))
            {
                return current.FullName;
            }
        }

        return null;
    }

    public static ImportedCredentials? ReadCredentials(string cookieJarPath)
    {
        try
        {
            return ParseCredentials(File.ReadAllBytes(cookieJarPath));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Expected format: an object whose keys are "domain|path" and whose values are objects
    /// "cookie name" → { "key", "value", "domain", ... }.
    /// </summary>
    public static ImportedCredentials? ParseCredentials(ReadOnlySpan<byte> json)
    {
        json = StripBom(json);
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        JsonDocument document;
        try
        {
            if (!JsonDocument.TryParseValue(ref reader, out var parsed))
            {
                return null;
            }

            document = parsed;
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? token = null;
            string? device = null;
            foreach (var bucket in document.RootElement.EnumerateObject())
            {
                if (bucket.Value.ValueKind != JsonValueKind.Object || !IsTwitchBucket(bucket.Name))
                {
                    continue;
                }

                foreach (var cookie in bucket.Value.EnumerateObject())
                {
                    if (cookie.Value.ValueKind != JsonValueKind.Object ||
                        !cookie.Value.TryGetProperty("value", out var valueElement) ||
                        valueElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = valueElement.GetString();
                    if (string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    if (cookie.Name == TokenCookie)
                    {
                        token ??= value;
                    }
                    else if (cookie.Name == DeviceCookie)
                    {
                        device ??= value;
                    }
                }
            }

            return token is null ? null : new ImportedCredentials(token, device);
        }
    }

    public static ImportedPreferences? ReadPreferences(string settingsPath)
    {
        try
        {
            return File.Exists(settingsPath) ? ParsePreferences(File.ReadAllBytes(settingsPath)) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Non-primitive values come wrapped as { "__type": "...", "data": ... };
    /// both forms are accepted.
    /// </summary>
    public static ImportedPreferences? ParsePreferences(ReadOnlySpan<byte> json)
    {
        json = StripBom(json);
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        JsonDocument document;
        try
        {
            if (!JsonDocument.TryParseValue(ref reader, out var parsed))
            {
                return null;
            }

            document = parsed;
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            PriorityMode? mode = null;
            if (root.TryGetProperty("priority_mode", out var modeElement))
            {
                var unwrapped = Unwrap(modeElement);
                if (unwrapped.ValueKind == JsonValueKind.Number && unwrapped.TryGetInt32(out var number) &&
                    Enum.IsDefined((PriorityMode)number))
                {
                    mode = (PriorityMode)number;
                }
            }

            return new ImportedPreferences(
                ReadStrings(root, "priority"),
                ReadStrings(root, "exclude"),
                mode,
                ReadBool(root, "enable_badges_emotes"),
                ReadBool(root, "available_drops_check"),
                ReadBool(root, "tray_notifications"));
        }
    }

    /// <summary>Applies the imported preferences onto the app settings.</summary>
    public static void Apply(ImportedPreferences imported, AppSettings settings)
    {
        settings.Priority = Deduplicate(imported.Priority);
        settings.Exclude = Deduplicate(imported.Exclude);
        if (imported.PriorityMode is { } mode)
        {
            settings.PriorityMode = mode;
        }

        if (imported.IncludeBadgesAndEmotes is { } badges)
        {
            settings.IncludeBadgesAndEmotes = badges;
        }

        if (imported.VerifyChannelDrops is { } verify)
        {
            settings.VerifyChannelDrops = verify;
        }

        if (imported.Notifications is { } notifications)
        {
            settings.Notifications = notifications;
        }

        settings.PreferencesImported = true;
    }

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> json) =>
        json.StartsWith("﻿"u8) ? json[3..] : json;

    private static bool IsTwitchBucket(string key)
    {
        var separator = key.IndexOf('|');
        var domain = (separator < 0 ? key : key[..separator]).TrimStart('.');
        return domain.Equals(CookieDomain, StringComparison.OrdinalIgnoreCase) ||
               domain.EndsWith("." + CookieDomain, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement Unwrap(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("data", out var data) ? data : element;

    private static List<string> ReadStrings(JsonElement root, string name)
    {
        var result = new List<string>();
        if (!root.TryGetProperty(name, out var element))
        {
            return result;
        }

        element = Unwrap(element);
        if (element.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
            {
                result.Add(text);
            }
        }

        return result;
    }

    private static bool? ReadBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        return Unwrap(element).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static List<string> Deduplicate(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var value in values)
        {
            var trimmed = value.Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
