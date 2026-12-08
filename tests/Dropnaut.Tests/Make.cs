using Dropnaut.Core.Config;
using Dropnaut.Core.Engine;
using Dropnaut.Core.Model;

namespace Dropnaut.Tests;

/// <summary>Short builders for test data.</summary>
internal static class Make
{
    /// <summary>Fixed instant the tests use as "now".</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static Game Game(string name, string? id = null) =>
        new(id ?? "game-" + name.ToLowerInvariant(), name, Core.Model.Game.MakeSlug(name), null);

    public static Drop Drop(
        string id,
        int required,
        int current = 0,
        bool claimed = false,
        string campaignId = "c",
        DateTimeOffset? starts = null,
        DateTimeOffset? ends = null,
        string[]? preconditions = null,
        BenefitKind kind = BenefitKind.DirectEntitlement,
        bool withBenefit = true,
        string? claimId = null) => new()
        {
            Id = id,
            Name = "Drop " + id,
            CampaignId = campaignId,
            Benefits = withBenefit ? [new Benefit("benefit-" + id, "Reward " + id, kind, null)] : [],
            StartsAt = starts ?? Now.AddDays(-1),
            EndsAt = ends ?? Now.AddDays(7),
            RequiredMinutes = required,
            PreconditionIds = preconditions ?? [],
            CurrentMinutes = claimed ? required : current,
            IsClaimed = claimed,
            ClaimId = claimId,
        };

    public static Campaign Campaign(
        string id,
        string game,
        bool linked = true,
        DateTimeOffset? starts = null,
        DateTimeOffset? ends = null,
        IEnumerable<Drop>? drops = null,
        IEnumerable<ChannelRef>? allowed = null,
        CampaignStatus status = CampaignStatus.Active,
        string? gameId = null,
        string? linkUrl = null) => new()
        {
            Id = id,
            Name = "Campaign " + id,
            Game = Game(game, gameId),
            Status = status,
            StartsAt = starts ?? Now.AddDays(-1),
            EndsAt = ends ?? Now.AddDays(7),
            IsLinked = linked,
            LinkUrl = linkUrl,
            AllowedChannels = [.. allowed ?? []],
            Drops = [.. drops ?? [Drop("d-" + id, 60, campaignId: id)]],
        };

    public static ChannelRef Channel(string id) => new(id, "login" + id, "Channel" + id);

    public static LiveStream Stream(string channelId, string game, int viewers = 100) =>
        new(Channel(channelId), "broadcast-" + channelId, "game-" + game.ToLowerInvariant(), game, viewers, "title");

    public static WatchPreferences Preferences(
        string[]? priority = null,
        string[]? exclude = null,
        PriorityMode mode = PriorityMode.EndingSoonest,
        bool badges = true,
        bool verify = true) =>
        new(priority ?? [], exclude ?? [], mode, badges, verify);
}
