namespace Dropnaut.Core.Twitch;

/// <summary>
/// Client identity the app uses when talking to Twitch. The access token is bound to the
/// Client-Id it was issued with, so the two must match on every request.
/// </summary>
public sealed record ClientProfile(string ClientId, Uri SiteUrl, IReadOnlyList<string> UserAgents)
{
    private const string AndroidAppVersion = "tv.twitch.android.app/31.8.0/3108006";

    public static ClientProfile AndroidApp { get; } = new(
        "kd1unb4b3q4t58fwlpcbzcbnm76a8fp",
        new Uri("https://www.twitch.tv"),
        [
            $"Dalvik/2.1.0 (Linux; U; Android 16; SM-S911B Build/TP1A.220624.014) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; U; Android 16; SM-S938B Build/BP2A.250605.031) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; Android 16; SM-X716N Build/UP1A.231005.007) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; U; Android 15; SM-G990B Build/AP3A.240905.015.A2) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; U; Android 15; SM-G970F Build/AP3A.241105.008) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; U; Android 15; SM-A566E Build/AP3A.240905.015.A2) {AndroidAppVersion}",
            $"Dalvik/2.1.0 (Linux; U; Android 14; SM-X306B Build/UP1A.231005.007) {AndroidAppVersion}",
        ]);

    /// <summary>
    /// The TV app. It is the client Twitch hands sign-in codes to, so a session obtained with a
    /// code belongs to it.
    /// </summary>
    public static ClientProfile Tv { get; } = new(
        "ue6666qo983tsx6so1t0vnawi233wa",
        new Uri("https://android.tv.twitch.tv"),
        [
            "Mozilla/5.0 (Linux; Android 12; Chromecast Build/STTE.230319.008.H1; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/126.0.6478.134 Safari/537.36",
            "Mozilla/5.0 (Linux; Android 11; SHIELD Android TV Build/RQ1A.210105.003; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/126.0.6478.134 Safari/537.36",
            "Mozilla/5.0 (Linux; Android 10; BRAVIA 4K VH2 Build/QTG3.200305.006.S292; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/126.0.6478.134 Safari/537.36",
            "Mozilla/5.0 (Linux; Android 11; AFTKA Build/RS8101.1849N; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/126.0.6478.134 Safari/537.36",
        ]);

    /// <summary>The clients whose sessions the app can use.</summary>
    public static IReadOnlyList<ClientProfile> Known { get; } = [AndroidApp, Tv];

    /// <summary>The known client a token was issued for; null if it is none of them.</summary>
    public static ClientProfile? Find(string? clientId) =>
        Known.FirstOrDefault(profile => string.Equals(profile.ClientId, clientId, StringComparison.Ordinal));

    /// <summary>Origin (no trailing slash) for the Origin and Referer headers.</summary>
    public string Origin => SiteUrl.GetLeftPart(UriPartial.Authority);

    /// <summary>
    /// Picks a User-Agent deterministically for a device: the same installation
    /// always presents itself as the same phone model.
    /// </summary>
    public string UserAgentFor(string deviceId)
    {
        var hash = 17u;
        foreach (var ch in deviceId)
        {
            hash = unchecked((hash * 31u) + ch);
        }

        return UserAgents[(int)(hash % (uint)UserAgents.Count)];
    }
}

/// <summary>Active session: credentials plus the identifiers sent along with every request.</summary>
public sealed class TwitchSession
{
    public TwitchSession(string accessToken, string deviceId, string userId, string login, ClientProfile? profile = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(deviceId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        AccessToken = accessToken;
        DeviceId = deviceId;
        UserId = userId;
        Login = login;
        Profile = profile ?? ClientProfile.AndroidApp;
        UserAgent = Profile.UserAgentFor(deviceId);
        ClientSessionId = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
    }

    public string AccessToken { get; }

    public string DeviceId { get; }

    public string UserId { get; }

    public string Login { get; }

    public ClientProfile Profile { get; }

    public string UserAgent { get; }

    /// <summary>Random per-run identifier, like the one a real client generates on startup.</summary>
    public string ClientSessionId { get; }
}
