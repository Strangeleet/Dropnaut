using DropPilot.Core.Config;
using DropPilot.Core.Model;

namespace DropPilot.Core.Engine;

/// <summary>Immutable snapshot of the preferences that affect what gets watched.</summary>
public sealed record WatchPreferences(
    IReadOnlyList<string> Priority,
    IReadOnlyCollection<string> Exclude,
    PriorityMode Mode,
    bool IncludeBadgesAndEmotes,
    bool VerifyChannelDrops)
{
    public static WatchPreferences Default { get; } = new([], [], PriorityMode.EndingSoonest, true, true);

    public static WatchPreferences From(AppSettings settings) => new(
        [.. settings.Priority],
        new HashSet<string>(settings.Exclude, StringComparer.OrdinalIgnoreCase),
        settings.PriorityMode,
        settings.IncludeBadgesAndEmotes,
        settings.VerifyChannelDrops);

    /// <summary>Position of the game in the priority list, or -1 when it is not there.</summary>
    public int PriorityIndex(string gameName)
    {
        for (var i = 0; i < Priority.Count; i++)
        {
            if (string.Equals(Priority[i], gameName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    public bool IsExcluded(string gameName) =>
        Exclude.Any(name => string.Equals(name, gameName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Pure rules about campaigns and drops: what can be earned, when and where.
/// They do no I/O and take the current time as a parameter, so they are deterministic and easy to test.
/// </summary>
public static class CampaignRules
{
    /// <summary>Grace period after a campaign ends during which Twitch still allows claiming.</summary>
    public static readonly TimeSpan ClaimWindow = TimeSpan.FromHours(24);

    public static bool IsActive(Campaign campaign, DateTimeOffset now) =>
        campaign.Status != CampaignStatus.Expired && campaign.StartsAt <= now && now < campaign.EndsAt;

    public static bool IsUpcoming(Campaign campaign, DateTimeOffset now) =>
        campaign.Status != CampaignStatus.Expired && now < campaign.StartsAt;

    public static bool IsExpired(Campaign campaign, DateTimeOffset now) =>
        campaign.Status == CampaignStatus.Expired || campaign.EndsAt <= now;

    /// <summary>
    /// The account can receive the rewards: it is linked to the game, or the campaign grants
    /// Twitch badges/emotes (which need no linking) and the user wants those too.
    /// </summary>
    public static bool IsEligible(Campaign campaign, WatchPreferences preferences) =>
        campaign.IsLinked || (preferences.IncludeBadgesAndEmotes && campaign.HasBadgeOrEmote);

    public static bool PreconditionsMet(Campaign campaign, Drop drop)
    {
        foreach (var id in drop.PreconditionIds)
        {
            if (campaign.FindDrop(id) is { IsClaimed: false })
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The drop is a precondition of another drop that has not been claimed yet.</summary>
    private static bool UnlocksAnother(Campaign campaign, Drop drop)
    {
        foreach (var other in campaign.Drops)
        {
            if (!other.IsClaimed && other.PreconditionIds.Contains(drop.Id))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Minutes left, counting the chain of unclaimed preconditions.</summary>
    public static int TotalRemainingMinutes(Campaign campaign, Drop drop) =>
        TotalRemainingMinutes(campaign, drop, depth: 0);

    private static int TotalRemainingMinutes(Campaign campaign, Drop drop, int depth)
    {
        if (drop.IsClaimed)
        {
            return 0;
        }

        var chain = 0;
        if (depth < 16)
        {
            foreach (var id in drop.PreconditionIds)
            {
                if (campaign.FindDrop(id) is { } previous)
                {
                    chain = Math.Max(chain, TotalRemainingMinutes(campaign, previous, depth + 1));
                }
            }
        }

        return drop.RemainingMinutes + chain;
    }

    /// <summary>There is still enough time before the drop closes to complete its minutes.</summary>
    public static bool IsReachable(Campaign campaign, Drop drop, DateTimeOffset now) =>
        TotalRemainingMinutes(campaign, drop) <= (drop.EndsAt - now).TotalMinutes;

    /// <summary>Watching a stream right now would advance this drop.</summary>
    public static bool NeedsWatching(Campaign campaign, Drop drop, DateTimeOffset now) =>
        !drop.IsClaimed &&
        drop.RequiredMinutes > 0 &&
        !drop.IsWatchComplete &&
        drop.StartsAt <= now && now < drop.EndsAt &&
        (drop.Benefits.Count > 0 || UnlocksAnother(campaign, drop)) &&
        PreconditionsMet(campaign, drop) &&
        IsReachable(campaign, drop, now);

    public static bool CanEarn(Campaign campaign, DateTimeOffset now, WatchPreferences preferences)
    {
        if (!IsActive(campaign, now) || !IsEligible(campaign, preferences))
        {
            return false;
        }

        foreach (var drop in campaign.Drops)
        {
            if (NeedsWatching(campaign, drop, now))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The campaign can be earned on that stream: the channel is allowed and it is streaming the
    /// campaign's game (special categories count for any game).
    /// </summary>
    public static bool CanEarnOn(Campaign campaign, LiveStream stream) =>
        campaign.AllowsChannel(stream.ChannelId) &&
        (campaign.Game.IsSpecial || string.Equals(stream.GameId, campaign.Game.Id, StringComparison.Ordinal));

    /// <summary>Among the drops advancing right now, the one that will complete first.</summary>
    public static Drop? ActiveDrop(Campaign campaign, DateTimeOffset now)
    {
        Drop? best = null;
        foreach (var drop in campaign.Drops)
        {
            if (!NeedsWatching(campaign, drop, now))
            {
                continue;
            }

            if (best is null ||
                drop.RemainingMinutes < best.RemainingMinutes ||
                (drop.RemainingMinutes == best.RemainingMinutes && drop.RequiredMinutes < best.RequiredMinutes))
            {
                best = drop;
            }
        }

        return best;
    }

    /// <summary>Watch minutes left to finish everything still reachable in the campaign.</summary>
    public static int RemainingMinutes(Campaign campaign, DateTimeOffset now)
    {
        var remaining = 0;
        foreach (var drop in campaign.Drops)
        {
            if (!drop.IsClaimed && drop.RequiredMinutes > 0 && now < drop.EndsAt && IsReachable(campaign, drop, now))
            {
                remaining = Math.Max(remaining, TotalRemainingMinutes(campaign, drop));
            }
        }

        return remaining;
    }

    /// <summary>
    /// Slack of the campaign: time left divided by the minutes still needed.
    /// The closer to 1, the less room there is to finish it.
    /// </summary>
    public static double Availability(Campaign campaign, DateTimeOffset now)
    {
        var remaining = RemainingMinutes(campaign, now);
        if (remaining <= 0 || now >= campaign.EndsAt)
        {
            return double.PositiveInfinity;
        }

        return (campaign.EndsAt - now).TotalMinutes / remaining;
    }

    /// <summary>A claim can be attempted: it is complete (or Twitch already sent the id) and still in time.</summary>
    public static bool IsClaimable(Campaign campaign, Drop drop, DateTimeOffset now) =>
        !drop.IsClaimed &&
        (drop.ClaimId is not null || drop.IsWatchComplete) &&
        now < campaign.EndsAt + ClaimWindow;

    /// <summary>
    /// Next moment at which what can be earned changes (a campaign or a drop of an eligible
    /// campaign starts or ends). Used to wake up right on time instead of polling.
    /// </summary>
    public static DateTimeOffset? NextBoundary(IEnumerable<Campaign> campaigns, DateTimeOffset now, WatchPreferences preferences)
    {
        DateTimeOffset? next = null;

        void Consider(DateTimeOffset moment)
        {
            if (moment > now && (next is null || moment < next))
            {
                next = moment;
            }
        }

        foreach (var campaign in campaigns)
        {
            if (IsExpired(campaign, now) || !IsEligible(campaign, preferences) || preferences.IsExcluded(campaign.Game.Name))
            {
                continue;
            }

            Consider(campaign.StartsAt);
            Consider(campaign.EndsAt);
            foreach (var drop in campaign.Drops)
            {
                if (!drop.IsClaimed)
                {
                    Consider(drop.StartsAt);
                    Consider(drop.EndsAt);
                }
            }
        }

        return next;
    }
}
