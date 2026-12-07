using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DropPilot.Core.Model;

public sealed partial record Game(string Id, string Name, string Slug, string? BoxArtBaseUrl)
{
    /// <summary>
    /// "Special" categories: their campaigns can be earned on any allowed channel,
    /// regardless of the game it is streaming.
    /// </summary>
    private static readonly HashSet<string> SpecialIds = ["509663", "509672"];

    public bool IsSpecial => SpecialIds.Contains(Id);

    /// <summary>Box art URL at the requested size (the CDN generates any dimension).</summary>
    public string? BoxArt(int width, int height)
    {
        if (BoxArtBaseUrl is null)
        {
            return null;
        }

        var dot = BoxArtBaseUrl.LastIndexOf('.');
        return dot < 0
            ? BoxArtBaseUrl
            : string.Concat(BoxArtBaseUrl.AsSpan(0, dot), $"-{width}x{height}", BoxArtBaseUrl.AsSpan(dot));
    }

    /// <summary>Strips the dimension suffix ("-285x380") that box art URLs come with.</summary>
    public static string? NormalizeBoxArt(string? url) =>
        string.IsNullOrWhiteSpace(url) ? null : DimensionSuffix().Replace(url, string.Empty);

    /// <summary>
    /// Derives the directory slug from the name when the API does not provide it: lower case,
    /// accents dropped ("Pokémon" → "pokemon"), apostrophes removed and everything else turned
    /// into single dashes.
    /// </summary>
    public static string MakeSlug(string name)
    {
        var builder = new StringBuilder(name.Length);
        var pendingDash = false;
        foreach (var raw in name.Normalize(NormalizationForm.FormD))
        {
            // Apostrophes and the accents split off by the normalization leave no trace.
            if (raw is '\'' or '’' || CharUnicodeInfo.GetUnicodeCategory(raw) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsAsciiLetterOrDigit(raw) || raw == '_')
            {
                if (pendingDash && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingDash = false;
                builder.Append(char.ToLowerInvariant(raw));
            }
            else
            {
                pendingDash = true;
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"-\d+x\d+(?=\.(?:jpe?g|png|gif|webp)$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DimensionSuffix();
}
