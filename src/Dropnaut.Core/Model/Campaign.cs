namespace Dropnaut.Core.Model;

public enum CampaignStatus
{
    Unknown = 0,
    Active,
    Upcoming,
    Expired,
}

public enum BenefitKind
{
    Unknown = 0,
    Badge,
    Emote,
    DirectEntitlement,
}

public sealed record Benefit(string Id, string Name, BenefitKind Kind, string? ImageUrl);

/// <summary>Channel identified by its numeric id and its login (the name in the URL).</summary>
public sealed record ChannelRef(string Id, string Login, string? DisplayName)
{
    public string Name => string.IsNullOrEmpty(DisplayName) ? Login : DisplayName;
}

/// <summary>A watch-time drop within a campaign.</summary>
public sealed class Drop
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string CampaignId { get; init; }

    public IReadOnlyList<Benefit> Benefits { get; init; } = [];

    public DateTimeOffset StartsAt { get; init; }

    public DateTimeOffset EndsAt { get; init; }

    public int RequiredMinutes { get; init; }

    public int RequiredSubs { get; init; }

    /// <summary>Drops that must be claimed before this one starts counting.</summary>
    public IReadOnlyList<string> PreconditionIds { get; init; } = [];

    // State that changes while watching. Only the watch engine modifies it.
    public int CurrentMinutes { get; set; }

    public bool IsClaimed { get; set; }

    public string? ClaimId { get; set; }

    public int RemainingMinutes => Math.Max(0, RequiredMinutes - CurrentMinutes);

    public bool IsWatchComplete => RequiredMinutes > 0 && CurrentMinutes >= RequiredMinutes;

    public double Progress => RequiredMinutes <= 0
        ? (IsClaimed ? 1.0 : 0.0)
        : Math.Clamp((double)CurrentMinutes / RequiredMinutes, 0.0, 1.0);

    public string RewardText => Benefits.Count == 0 ? Name : string.Join(", ", Benefits.Select(static b => b.Name));

    public string? ImageUrl => Benefits.Count == 0 ? null : Benefits[0].ImageUrl;
}

public sealed class Campaign
{
    private readonly HashSet<string> _allowedIds = [];
    private readonly IReadOnlyList<ChannelRef> _allowedChannels = [];
    private readonly Dictionary<string, Drop> _dropsById = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<Drop> _drops = [];

    public required string Id { get; init; }

    public required string Name { get; init; }

    public required Game Game { get; init; }

    public CampaignStatus Status { get; init; }

    public DateTimeOffset StartsAt { get; init; }

    public DateTimeOffset EndsAt { get; init; }

    /// <summary>The Twitch account is linked to the game account.</summary>
    public bool IsLinked { get; init; }

    /// <summary>Page where the Twitch account is linked to the game account, when there is one.</summary>
    public string? LinkUrl { get; init; }

    public string? DetailsUrl { get; init; }

    public string? ImageUrl { get; init; }

    public string? Owner { get; init; }

    /// <summary>Channels on which the campaign can be earned; empty means any.</summary>
    public IReadOnlyList<ChannelRef> AllowedChannels
    {
        get => _allowedChannels;
        init
        {
            _allowedChannels = value;
            _allowedIds = [.. value.Select(static c => c.Id)];
        }
    }

    public IReadOnlyList<Drop> Drops
    {
        get => _drops;
        init
        {
            _drops = value;
            _dropsById = value.ToDictionary(static d => d.Id, StringComparer.Ordinal);
        }
    }

    public bool IsRestricted => _allowedIds.Count > 0;

    public bool AllowsChannel(string channelId) => _allowedIds.Count == 0 || _allowedIds.Contains(channelId);

    public Drop? FindDrop(string dropId) => _dropsById.GetValueOrDefault(dropId);

    public bool HasBadgeOrEmote =>
        Drops.Any(static d => d.Benefits.Any(static b => b.Kind is BenefitKind.Badge or BenefitKind.Emote));

    /// <summary>
    /// There is nothing to link: the campaign grants Twitch badges or emotes and has no page to
    /// link an account on, so those rewards arrive without one.
    /// </summary>
    public bool NeedsNoLink => !IsLinked && LinkUrl is null && HasBadgeOrEmote;

    public int ClaimedDrops => Drops.Count(static d => d.IsClaimed);

    public bool IsFinished => Drops.All(static d => d.IsClaimed || d.RequiredMinutes <= 0);

    public double Progress => Drops.Count == 0 ? 0.0 : Drops.Sum(static d => d.Progress) / Drops.Count;
}

/// <summary>A live stream that is a candidate for watching.</summary>
public sealed record LiveStream(
    ChannelRef Channel,
    string BroadcastId,
    string? GameId,
    string? GameName,
    int Viewers,
    string? Title)
{
    public string ChannelId => Channel.Id;
}
