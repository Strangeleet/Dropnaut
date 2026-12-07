using System.Text.Json;

namespace Dropnaut.Core.Twitch;

/// <summary>Minimal HLS playlist reader: master-playlist variants and media-playlist segments.</summary>
public static class HlsPlaylist
{
    private const string EndTag = "#EXT-X-ENDLIST";

    /// <summary>URLs of the quality variants, in the order they appear (highest to lowest quality).</summary>
    public static IReadOnlyList<Uri> ParseVariants(string masterPlaylist, Uri? baseUri = null) =>
        ParseUris(masterPlaylist, baseUri);

    /// <summary>
    /// Variant used for "watching": the last one in the list, which is the lowest quality
    /// and therefore the cheapest to request.
    /// </summary>
    public static Uri? PickLightestVariant(string masterPlaylist, Uri? baseUri = null)
    {
        var variants = ParseVariants(masterPlaylist, baseUri);
        return variants.Count == 0 ? null : variants[^1];
    }

    /// <summary>URLs of the video segments. Prefetch hints (tags) are not included.</summary>
    public static IReadOnlyList<Uri> ParseSegments(string mediaPlaylist, Uri? baseUri = null) =>
        ParseUris(mediaPlaylist, baseUri);

    /// <summary>The stream ended: the playlist will not get any more segments.</summary>
    public static bool IsEnded(string mediaPlaylist) =>
        mediaPlaylist.Contains(EndTag, StringComparison.Ordinal);

    public static bool LooksLikePlaylist(string text) =>
        text.AsSpan().TrimStart().StartsWith("#EXTM3U", StringComparison.Ordinal);

    /// <summary>
    /// When something fails, the server answers with JSON instead of a playlist
    /// (for example, <c>[{"error":"Can not find channel", ...}]</c>). Returns that message if there is one.
    /// </summary>
    public static string? TryReadError(string text)
    {
        var span = text.AsSpan().TrimStart();
        if (span.IsEmpty || (span[0] != '[' && span[0] != '{'))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var element = document.RootElement;
            if (element.ValueKind == JsonValueKind.Array)
            {
                if (element.GetArrayLength() == 0)
                {
                    return null;
                }

                element = element[0];
            }

            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String)
            {
                return error.GetString();
            }
        }
        catch (JsonException)
        {
            // Some error responses carry malformed JSON; it is enough to know it is not a playlist.
            return "unreadable error response";
        }

        return null;
    }

    private static List<Uri> ParseUris(string playlist, Uri? baseUri)
    {
        var result = new List<Uri>();
        foreach (var rawLine in playlist.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty || line[0] == '#')
            {
                continue;
            }

            // Only encrypted addresses are followed: the app never asks for anything in the clear.
            var text = line.ToString();
            if (Uri.TryCreate(text, UriKind.Absolute, out var absolute))
            {
                if (absolute.Scheme == Uri.UriSchemeHttps)
                {
                    result.Add(absolute);
                }
            }
            else if (baseUri is not null
                     && Uri.TryCreate(baseUri, text, out var relative)
                     && relative.Scheme == Uri.UriSchemeHttps)
            {
                result.Add(relative);
            }
        }

        return result;
    }
}
