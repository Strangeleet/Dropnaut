using System.Text.Json;

namespace DropPilot.Core.Twitch;

/// <summary>
/// A GQL operation. Nearly all are persisted ones: Twitch identifies them by name and by the
/// sha256 hash of the query, so only those two values plus the variables are sent. A few simple
/// lookups are sent as the query text itself.
/// </summary>
public sealed class GqlOperation
{
    private readonly Action<Utf8JsonWriter>? _writeVariables;

    public GqlOperation(string name, string sha256, Action<Utf8JsonWriter>? writeVariables = null)
    {
        Name = name;
        Sha256 = sha256;
        _writeVariables = writeVariables;
    }

    private GqlOperation(string name, string query, Action<Utf8JsonWriter>? writeVariables, bool plain)
    {
        _ = plain;
        Name = name;
        Query = query;
        _writeVariables = writeVariables;
    }

    public string Name { get; }

    /// <summary>Hash of a persisted operation; null when the query text is sent instead.</summary>
    public string? Sha256 { get; }

    /// <summary>Text of the query, for the operations that are not persisted.</summary>
    public string? Query { get; }

    /// <summary>An operation sent as its query text.</summary>
    public static GqlOperation Plain(string name, string query, Action<Utf8JsonWriter>? writeVariables = null) =>
        new(name, query, writeVariables, plain: true);

    public void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("operationName", Name);
        if (Query is not null)
        {
            writer.WriteString("query", Query);
        }
        else
        {
            writer.WriteStartObject("extensions");
            writer.WriteStartObject("persistedQuery");
            writer.WriteNumber("version", 1);
            writer.WriteString("sha256Hash", Sha256);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (_writeVariables is not null)
        {
            writer.WriteStartObject("variables");
            _writeVariables(writer);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
}

/// <summary>Catalog of the operations the app uses.</summary>
public static class GqlOperations
{
    /// <summary>The user's campaigns in progress, with the minutes watched for each drop.</summary>
    public static GqlOperation Inventory() => new(
        "Inventory",
        "8337eb8541b314040b0edde0c09c5c7a2783ba1960aa9edfbf3bac16d0fec404",
        static w => w.WriteBoolean("fetchRewardCampaigns", false));

    /// <summary>All campaigns visible to the user (active, upcoming and expired).</summary>
    public static GqlOperation Campaigns() => new(
        "ViewerDropsDashboard",
        "c16bb890cc8ce7647a96ee69cd313d423a378a3dedadf630a1017cde18975feb",
        static w => w.WriteBoolean("fetchRewardCampaigns", false));

    /// <summary>Details of a campaign: drops, rewards and allowed channels.</summary>
    public static GqlOperation CampaignDetails(string userId, string campaignId) => new(
        "DropCampaignDetails",
        "039277bf98f3130929262cc7c6efd9c141ca3749cb6dca442fc8ead9a53f77c1",
        w =>
        {
            w.WriteString("channelLogin", userId);
            w.WriteString("dropID", campaignId);
        });

    /// <summary>Stream status of a channel (live, game, viewers).</summary>
    public static GqlOperation StreamInfo(string channelLogin) => new(
        "VideoPlayerStreamInfoOverlayChannel",
        "198492e0857f6aedead9665c81c5a06d67b25b58034649687124083ff288597d",
        w => w.WriteString("channel", channelLogin));

    /// <summary>Drop campaigns a channel offers right now.</summary>
    public static GqlOperation AvailableDrops(string channelId) => new(
        "DropsHighlightService_AvailableDrops",
        "782dad0f032942260171d2d80a654f88bdd0c5a9dddc392e9bc92218a0f42d20",
        w => w.WriteString("channelID", channelId));

    /// <summary>The drop Twitch is currently counting for the user.</summary>
    public static GqlOperation CurrentDrop(string channelId) => new(
        "DropCurrentSessionContext",
        "4d06b702d25d652afb9ef835d2a550031f1cf762b193523a92166f40ea3d142b",
        w =>
        {
            w.WriteString("channelID", channelId);
            w.WriteString("channelLogin", string.Empty);
        });

    /// <summary>Claims a completed drop.</summary>
    public static GqlOperation ClaimDrop(string dropInstanceId) => new(
        "DropsPage_ClaimDropRewards",
        "a455deea71bdc9015b78eb49f4acfbce8baa7ccbedd28e549bb025bd0f751930",
        w =>
        {
            w.WriteStartObject("input");
            w.WriteString("dropInstanceID", dropInstanceId);
            w.WriteEndObject();
        });

    /// <summary>Playback token required to request a channel's HLS playlist.</summary>
    public static GqlOperation PlaybackAccessToken(string channelLogin) => new(
        "PlaybackAccessToken",
        "ed230aa1e33e07eebb8928504583da78a5173989fadfb1ac94be06a04f3cdbe9",
        w =>
        {
            w.WriteBoolean("isLive", true);
            w.WriteBoolean("isVod", false);
            w.WriteString("login", channelLogin);
            w.WriteString("platform", "web");
            w.WriteString("playerType", "site");
            w.WriteString("vodID", string.Empty);
        });

    /// <summary>A game looked up by its exact name: id, directory slug and box art.</summary>
    public static GqlOperation GameByName(string name) => GqlOperation.Plain(
        "GameByName",
        "query GameByName($name: String!) { game(name: $name) { id name displayName slug boxArtURL(width: 285, height: 380) } }",
        w => w.WriteString("name", name));

    /// <summary>Live streams of a game; optionally only those with drops enabled.</summary>
    public static GqlOperation GameDirectory(string gameSlug, int limit, bool dropsEnabledOnly) => new(
        "DirectoryPage_Game",
        "86bcceb4e8b1a51256ff8eed8bd8aae4acacf80d737efe904f84f3aeadf8cafd",
        w =>
        {
            w.WriteNumber("limit", limit);
            w.WriteString("slug", gameSlug);
            w.WriteNumber("imageWidth", 50);
            w.WriteBoolean("includeCostreaming", false);
            w.WriteStartObject("options");
            w.WriteStartArray("broadcasterLanguages");
            w.WriteEndArray();
            w.WriteNull("freeformTags");
            w.WriteStartArray("includeRestricted");
            w.WriteStringValue("SUB_ONLY_LIVE");
            w.WriteEndArray();
            w.WriteStartObject("recommendationsContext");
            w.WriteString("platform", "web");
            w.WriteEndObject();
            w.WriteString("sort", "RELEVANCE");
            w.WriteStartArray("systemFilters");
            if (dropsEnabledOnly)
            {
                w.WriteStringValue("DROPS_ENABLED");
            }

            w.WriteEndArray();
            w.WriteStartArray("tags");
            w.WriteEndArray();
            w.WriteString("requestID", "JIRA-VXP-2397");
            w.WriteEndObject();
            w.WriteBoolean("sortTypeIsRecency", false);
        });
}
