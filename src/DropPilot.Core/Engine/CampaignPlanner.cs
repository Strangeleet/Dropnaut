using DropPilot.Core.Config;
using DropPilot.Core.Model;
using DropPilot.Core.Twitch;

namespace DropPilot.Core.Engine;

/// <summary>
/// Decides which campaigns to watch and in which order, from the priority list, the exclusions
/// and the priority mode. It is a pure function: same inventory and time, same plan.
/// </summary>
public static class CampaignPlanner
{
    /// <summary>
    /// Returns the campaigns that can be earned now, from highest to lowest priority.
    /// Campaigns that were "set aside" (for example, those that made no progress after several
    /// attempts) are kept, but at the end of the queue.
    /// </summary>
    public static IReadOnlyList<Campaign> Plan(
        IEnumerable<Campaign> campaigns,
        WatchPreferences preferences,
        DateTimeOffset now,
        Func<Campaign, bool>? isSetAside = null)
    {
        var candidates = new List<(Campaign Campaign, bool SetAside, int Rank, double ModeKey, int Remaining)>();
        foreach (var campaign in campaigns)
        {
            var gameName = campaign.Game.Name;
            if (preferences.IsExcluded(gameName))
            {
                continue;
            }

            var index = preferences.PriorityIndex(gameName);
            if (index < 0 && preferences.Mode == PriorityMode.PriorityOnly)
            {
                continue;
            }

            if (!CampaignRules.CanEarn(campaign, now, preferences))
            {
                continue;
            }

            // Games without a priority go after the whole list.
            var rank = index < 0 ? int.MaxValue : index;
            var modeKey = preferences.Mode == PriorityMode.LowAvailabilityFirst
                ? CampaignRules.Availability(campaign, now)
                : (campaign.EndsAt - now).TotalMinutes;
            candidates.Add((
                campaign,
                isSetAside?.Invoke(campaign) ?? false,
                rank,
                modeKey,
                CampaignRules.RemainingMinutes(campaign, now)));
        }

        candidates.Sort(static (a, b) =>
        {
            var result = a.SetAside.CompareTo(b.SetAside);
            if (result != 0)
            {
                return result;
            }

            result = a.Rank.CompareTo(b.Rank);
            if (result != 0)
            {
                return result;
            }

            result = a.ModeKey.CompareTo(b.ModeKey);
            if (result != 0)
            {
                return result;
            }

            result = a.Remaining.CompareTo(b.Remaining);
            return result != 0 ? result : string.CompareOrdinal(a.Campaign.Id, b.Campaign.Id);
        });

        return candidates.ConvertAll(static c => c.Campaign);
    }
}

/// <summary>Chooses which stream to watch for a campaign.</summary>
public static class ChannelPicker
{
    /// <summary>
    /// Streams valid for the campaign, best first: those that do not qualify (channel not allowed
    /// or another game) and those set aside are dropped, and bigger audiences are preferred,
    /// since they tend to last longer and cut out less.
    /// </summary>
    public static IReadOnlyList<LiveStream> Rank(
        IEnumerable<LiveStream> streams,
        Campaign campaign,
        Func<string, bool>? isSetAside = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var valid = new List<LiveStream>();
        foreach (var stream in streams)
        {
            if (CampaignRules.CanEarnOn(campaign, stream) &&
                !(isSetAside?.Invoke(stream.ChannelId) ?? false) &&
                seen.Add(stream.ChannelId))
            {
                valid.Add(stream);
            }
        }

        valid.Sort(static (a, b) =>
        {
            var result = b.Viewers.CompareTo(a.Viewers);
            return result != 0 ? result : string.CompareOrdinal(a.ChannelId, b.ChannelId);
        });
        return valid;
    }

    /// <summary>
    /// Live streams where the campaign can be earned right now, best first. A campaign limited to
    /// certain channels that do not show up in the game directory is asked about directly.
    /// </summary>
    /// <param name="directory">Already known directory of the campaign's game, to avoid asking again.</param>
    public static async Task<IReadOnlyList<LiveStream>> FindLiveAsync(
        ITwitchApi api,
        Campaign campaign,
        EngineOptions options,
        CancellationToken cancellationToken,
        IReadOnlyList<LiveStream>? directory = null,
        Func<string, bool>? isSetAside = null)
    {
        directory ??= campaign.Game.IsSpecial
            ? []
            : await api.GetDropsStreamsAsync(campaign.Game, options.DirectoryLimit, cancellationToken).ConfigureAwait(false);
        var ranked = Rank(directory, campaign, isSetAside);
        if (ranked.Count == 0 && campaign.IsRestricted)
        {
            var allowed = campaign.AllowedChannels.Take(options.RestrictedProbeLimit).ToList();
            var live = await api.GetLiveStreamsAsync(allowed, cancellationToken).ConfigureAwait(false);
            ranked = Rank(live, campaign, isSetAside);
        }

        return ranked;
    }

    /// <summary>
    /// Tells whether it is worth leaving the current stream for another campaign: only when the new
    /// one comes strictly earlier in the plan. A "better" channel of the same campaign is never a reason.
    /// </summary>
    public static bool ShouldSwitch(IReadOnlyList<Campaign> plan, Campaign? current, Campaign candidate)
    {
        var candidateRank = IndexOf(plan, candidate);
        if (candidateRank < 0)
        {
            return false;
        }

        var currentRank = current is null ? -1 : IndexOf(plan, current);
        return currentRank < 0 || candidateRank < currentRank;
    }

    private static int IndexOf(IReadOnlyList<Campaign> plan, Campaign campaign)
    {
        for (var i = 0; i < plan.Count; i++)
        {
            if (string.Equals(plan[i].Id, campaign.Id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
