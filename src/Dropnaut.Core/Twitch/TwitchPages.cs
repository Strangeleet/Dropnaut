namespace Dropnaut.Core.Twitch;

/// <summary>Twitch's own pages about drops, as addresses to open in a browser.</summary>
public static class TwitchPages
{
    private const string CampaignList = "https://www.twitch.tv/drops/campaigns";

    /// <summary>The campaign's own entry in Twitch's list of campaigns, opened on that campaign.</summary>
    public static string Campaign(string campaignId) => CampaignList + "?dropID=" + Uri.EscapeDataString(campaignId);

    /// <summary>The front page of Twitch, which says nothing about any campaign.</summary>
    public static bool IsFrontPage(string? address) =>
        OnTwitch(address) is { } uri && uri.AbsolutePath.Trim('/').Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    /// <summary>Twitch's list of campaigns, with or without a campaign to open it on.</summary>
    public static bool IsCampaignList(string? address) =>
        OnTwitch(address) is { } uri && uri.AbsolutePath.Trim('/').Equals("drops/campaigns", StringComparison.OrdinalIgnoreCase);

    private static Uri? OnTwitch(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && (uri.Host.Equals("twitch.tv", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("www.twitch.tv", StringComparison.OrdinalIgnoreCase))
            ? uri
            : null;
}
