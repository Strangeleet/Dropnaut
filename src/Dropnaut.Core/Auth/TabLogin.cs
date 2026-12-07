using System.Globalization;
using System.Text.RegularExpressions;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Core.Auth;

/// <summary>
/// Sign-in in a tab of the person's usual browser, where they are already signed in to whatever
/// they use (Google, Twitch itself), so nothing has to be typed again.
///
/// The app cannot look into that browser, and Twitch hands the session to its own site rather
/// than to the app: the sign-in ends on Twitch's home page with the token in the address
/// (<c>https://www.twitch.tv/#access_token=…</c>) and stays there. So the person gives that
/// address to the app, by copying it, and the token is taken out of it here.
/// </summary>
public static partial class TabLogin
{
    private const int MaxAddressLength = 2048;

    private static readonly Uri AuthorizeEndpoint = new("https://id.twitch.tv/oauth2/authorize");

    /// <summary>
    /// Address that starts the sign-in. Twitch sends whoever is not signed in to its sign-in
    /// page first, and whoever already is straight to the end.
    /// </summary>
    public static Uri BuildStartUri(ClientProfile profile)
    {
        // Twitch requires the redirect address to be exactly the site, with the trailing slash.
        var redirect = profile.SiteUrl.GetLeftPart(UriPartial.Authority) + "/";
        return new Uri(string.Create(
            CultureInfo.InvariantCulture,
            $"{AuthorizeEndpoint.AbsoluteUri}?client_id={profile.ClientId}&redirect_uri={Uri.EscapeDataString(redirect)}&response_type=token"));
    }

    /// <summary>
    /// Takes the token out of the address the sign-in ends on, as copied from the address bar.
    /// Null for anything else: the text has to be that address and nothing more, on Twitch's
    /// own site, so that whatever else happens to be on the clipboard is never mistaken for it.
    /// </summary>
    public static string? ExtractToken(string? text, ClientProfile profile)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxAddressLength)
        {
            return null;
        }

        var match = AddressPattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var host = profile.SiteUrl.Host;
        var bare = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        var given = match.Groups["host"].Value;
        if (!given.Equals(host, StringComparison.OrdinalIgnoreCase) && !given.Equals(bare, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return match.Groups["token"].Value;
    }

    // The scheme is optional because some browsers leave it out of what they show; the token is
    // one of the parameters of the fragment, in any position.
    [GeneratedRegex(
        @"^(?:https://)?(?<host>[A-Za-z0-9.-]+)/#(?:[^#\s&]*&)*access_token=(?<token>[A-Za-z0-9]+)(?:&[^#\s]*)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AddressPattern();
}
