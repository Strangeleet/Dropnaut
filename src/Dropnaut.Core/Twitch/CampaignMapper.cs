using Dropnaut.Core.Model;

namespace Dropnaut.Core.Twitch;

/// <summary>
/// Merges the three Twitch sources into the campaign model:
/// the dashboard (list and status), the details (drops, rewards, allowed channels) and the inventory
/// (minutes watched and claim status of the campaigns in progress).
/// </summary>
internal static class CampaignMapper
{
    public static List<Campaign> Build(
        InventoryBodyDto? inventory,
        IReadOnlyList<CampaignDto> dashboard,
        IReadOnlyDictionary<string, CampaignDto> details)
    {
        // Rewards already awarded: they let us infer whether a drop was claimed when the campaign
        // does not appear in the inventory.
        var awarded = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var reward in inventory?.GameEventDrops ?? [])
        {
            if (reward.Id is { Length: > 0 } id && reward.LastAwardedAt is { } when)
            {
                awarded[id] = when;
            }
        }

        var inProgress = new Dictionary<string, CampaignDto>(StringComparer.Ordinal);
        foreach (var campaign in inventory?.DropCampaignsInProgress ?? [])
        {
            if (campaign.Id is { Length: > 0 } id)
            {
                inProgress[id] = campaign;
            }
        }

        var listed = new Dictionary<string, CampaignDto>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var campaign in dashboard)
        {
            if (campaign.Id is { Length: > 0 } id && listed.TryAdd(id, campaign))
            {
                order.Add(id);
            }
        }

        foreach (var id in inProgress.Keys)
        {
            if (!listed.ContainsKey(id))
            {
                order.Add(id);
            }
        }

        var result = new List<Campaign>(order.Count);
        foreach (var id in order)
        {
            listed.TryGetValue(id, out var fromList);
            details.TryGetValue(id, out var fromDetails);
            inProgress.TryGetValue(id, out var fromInventory);
            var campaign = BuildCampaign(id, fromList, fromDetails, fromInventory, awarded);
            if (campaign is not null)
            {
                result.Add(campaign);
            }
        }

        return result;
    }

    private static Campaign? BuildCampaign(
        string id,
        CampaignDto? list,
        CampaignDto? details,
        CampaignDto? inventory,
        Dictionary<string, DateTimeOffset> awarded)
    {
        var game = BuildGame(details?.Game, inventory?.Game, list?.Game);
        if (game is null)
        {
            return null;
        }

        var startsAt = details?.StartAt ?? inventory?.StartAt ?? list?.StartAt;
        var endsAt = details?.EndAt ?? inventory?.EndAt ?? list?.EndAt;
        if (startsAt is null || endsAt is null)
        {
            return null;
        }

        var acl = details?.Allow ?? inventory?.Allow;
        var allowed = new List<ChannelRef>();
        if (acl?.Channels is { Count: > 0 } channels && acl.IsEnabled != false)
        {
            foreach (var channel in channels)
            {
                if (channel.Id is { Length: > 0 } channelId && channel.Name is { Length: > 0 } login)
                {
                    allowed.Add(new ChannelRef(channelId, login, channel.DisplayName));
                }
            }
        }

        return new Campaign
        {
            Id = id,
            Name = details?.Name ?? inventory?.Name ?? list?.Name ?? id,
            Game = game,
            Status = ParseStatus(list?.Status ?? details?.Status ?? inventory?.Status),
            StartsAt = startsAt.Value,
            EndsAt = endsAt.Value,
            IsLinked = (list?.Self ?? details?.Self ?? inventory?.Self)?.IsAccountConnected ?? false,
            LinkUrl = LinkPage(details?.AccountLinkURL ?? inventory?.AccountLinkURL ?? list?.AccountLinkURL),
            DetailsUrl = DetailsPage(id, details?.DetailsURL ?? inventory?.DetailsURL ?? list?.DetailsURL),
            ImageUrl = NullIfEmpty(details?.ImageURL ?? inventory?.ImageURL),
            Owner = (details?.Owner ?? list?.Owner)?.Name,
            AllowedChannels = allowed,
            Drops = BuildDrops(id, details?.TimeBasedDrops, inventory?.TimeBasedDrops, awarded),
        };
    }

    private static List<Drop> BuildDrops(
        string campaignId,
        List<TimeBasedDropDto>? details,
        List<TimeBasedDropDto>? inventory,
        Dictionary<string, DateTimeOffset> awarded)
    {
        var progress = new Dictionary<string, TimeBasedDropDto>(StringComparer.Ordinal);
        foreach (var drop in inventory ?? [])
        {
            if (drop.Id is { Length: > 0 } id)
            {
                progress[id] = drop;
            }
        }

        var result = new List<Drop>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in (details ?? []).Concat(inventory ?? []))
        {
            if (definition.Id is not { Length: > 0 } id || !seen.Add(id))
            {
                continue;
            }

            progress.TryGetValue(id, out var owned);
            var drop = BuildDrop(campaignId, definition, owned, awarded);
            if (drop is not null)
            {
                result.Add(drop);
            }
        }

        // Natural campaign order: by required minutes, then by start time.
        result.Sort(static (a, b) =>
        {
            var byMinutes = a.RequiredMinutes.CompareTo(b.RequiredMinutes);
            return byMinutes != 0 ? byMinutes : a.StartsAt.CompareTo(b.StartsAt);
        });
        return result;
    }

    private static Drop? BuildDrop(
        string campaignId,
        TimeBasedDropDto definition,
        TimeBasedDropDto? owned,
        Dictionary<string, DateTimeOffset> awarded)
    {
        var startsAt = definition.StartAt ?? owned?.StartAt;
        var endsAt = definition.EndAt ?? owned?.EndAt;
        if (startsAt is null || endsAt is null)
        {
            return null;
        }

        var benefits = new List<Benefit>();
        foreach (var edge in definition.BenefitEdges ?? owned?.BenefitEdges ?? [])
        {
            if (edge.Benefit is { Id: { Length: > 0 } benefitId } benefit)
            {
                benefits.Add(new Benefit(
                    benefitId,
                    benefit.Name ?? definition.Name ?? benefitId,
                    ParseKind(benefit.DistributionType),
                    NullIfEmpty(benefit.ImageAssetURL)));
            }
        }

        var required = definition.RequiredMinutesWatched ?? owned?.RequiredMinutesWatched ?? 0;
        var self = owned?.Self ?? definition.Self;
        bool claimed;
        var minutes = 0;
        string? claimId = null;
        if (self is not null)
        {
            claimed = self.IsClaimed ?? false;
            minutes = Math.Max(0, self.CurrentMinutesWatched ?? 0);
            claimId = NullIfEmpty(self.DropInstanceID);
        }
        else
        {
            // No data of its own: treated as claimed if all of its known rewards
            // were awarded while the drop was active.
            var dates = benefits.Where(b => awarded.ContainsKey(b.Id)).Select(b => awarded[b.Id]).ToList();
            claimed = dates.Count > 0 && dates.All(d => d >= startsAt.Value && d < endsAt.Value);
        }

        if (claimed)
        {
            // Claimed drops sometimes report inconsistent minutes.
            minutes = required;
        }

        return new Drop
        {
            Id = definition.Id!,
            Name = definition.Name ?? owned?.Name ?? definition.Id!,
            CampaignId = campaignId,
            Benefits = benefits,
            StartsAt = startsAt.Value,
            EndsAt = endsAt.Value,
            RequiredMinutes = Math.Max(0, required),
            RequiredSubs = definition.RequiredSubs ?? owned?.RequiredSubs ?? 0,
            PreconditionIds = [.. (definition.PreconditionDrops ?? owned?.PreconditionDrops ?? [])
                .Select(static p => p.Id)
                .Where(static p => !string.IsNullOrEmpty(p))
                .Select(static p => p!)],
            CurrentMinutes = Math.Min(minutes, Math.Max(required, 0)),
            IsClaimed = claimed,
            ClaimId = claimId,
        };
    }

    internal static Game? BuildGame(params GameDto?[] sources)
    {
        string? id = null, name = null, slug = null, boxArt = null;
        foreach (var source in sources)
        {
            if (source is null)
            {
                continue;
            }

            id ??= NullIfEmpty(source.Id);
            name ??= NullIfEmpty(source.DisplayName) ?? NullIfEmpty(source.Name);
            slug ??= NullIfEmpty(source.Slug);
            boxArt ??= NullIfEmpty(source.BoxArtURL);
        }

        if (id is null || name is null)
        {
            return null;
        }

        return new Game(id, name, slug ?? Game.MakeSlug(name), Game.NormalizeBoxArt(boxArt));
    }

    private static CampaignStatus ParseStatus(string? status) => status switch
    {
        "ACTIVE" => CampaignStatus.Active,
        "UPCOMING" => CampaignStatus.Upcoming,
        "EXPIRED" => CampaignStatus.Expired,
        _ => CampaignStatus.Unknown,
    };

    private static BenefitKind ParseKind(string? kind) => kind switch
    {
        "BADGE" => BenefitKind.Badge,
        "EMOTE" => BenefitKind.Emote,
        "DIRECT_ENTITLEMENT" => BenefitKind.DirectEntitlement,
        _ => BenefitKind.Unknown,
    };

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// The page to link the account on, or null when there is none. Campaigns with nothing to link
    /// (their rewards are Twitch badges or emotes) come with Twitch's own front page in this field,
    /// which is no place to link anything.
    /// </summary>
    private static string? LinkPage(string? address) =>
        string.IsNullOrWhiteSpace(address) || TwitchPages.IsFrontPage(address) ? null : address;

    /// <summary>
    /// The page that tells about the campaign, or null when there is none. Some campaigns give
    /// Twitch's list of every campaign as theirs, or its front page: their page is then their own
    /// entry in that list.
    /// </summary>
    private static string? DetailsPage(string campaignId, string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        return TwitchPages.IsFrontPage(address) || TwitchPages.IsCampaignList(address)
            ? TwitchPages.Campaign(campaignId)
            : address;
    }
}
