using Dropnaut.Core.Model;

namespace Dropnaut.Core.Twitch;

/// <summary>Single-use token for requesting a channel's HLS playlist.</summary>
public sealed record PlaybackToken(string Value, string Signature);

/// <summary>What Twitch says it is currently counting for the user.</summary>
public sealed record DropSession(string DropId, int CurrentMinutes, int RequiredMinutes, string? ChannelId, string? ChannelName);

public enum ClaimResult
{
    Claimed,
    AlreadyClaimed,
    Failed,
}

/// <summary>Twitch operations the watch engine needs.</summary>
public interface ITwitchApi
{
    /// <summary>Active and upcoming campaigns (plus any in progress), with the user's progress.</summary>
    Task<IReadOnlyList<Campaign>> GetCampaignsAsync(CancellationToken cancellationToken);

    /// <summary>Live streams of a game that have drops enabled.</summary>
    Task<IReadOnlyList<LiveStream>> GetDropsStreamsAsync(Game game, int limit, CancellationToken cancellationToken);

    /// <summary>Returns which of the given channels are live.</summary>
    Task<IReadOnlyList<LiveStream>> GetLiveStreamsAsync(IReadOnlyList<ChannelRef> channels, CancellationToken cancellationToken);

    /// <summary>Ids of the campaigns the channel offers right now; null if Twitch could not tell.</summary>
    Task<IReadOnlySet<string>?> GetAvailableCampaignIdsAsync(string channelId, CancellationToken cancellationToken);

    Task<PlaybackToken?> GetPlaybackTokenAsync(string channelLogin, CancellationToken cancellationToken);

    Task<DropSession?> GetCurrentDropAsync(string channelId, CancellationToken cancellationToken);

    Task<ClaimResult> ClaimDropAsync(string dropInstanceId, CancellationToken cancellationToken);

    /// <summary>
    /// Looks a game up by name, for games that are in no campaign right now (their box art is
    /// not part of the inventory). Returns null when Twitch has no category with that name.
    /// </summary>
    Task<Game?> FindGameAsync(string name, CancellationToken cancellationToken);

    /// <summary>
    /// What Twitch still tells about the past: the rewards it awarded and the campaigns that ended
    /// in about the last day.
    /// </summary>
    /// <param name="knownCampaignIds">Ended campaigns the caller already has; they are left out.</param>
    Task<TwitchHistory> GetHistoryAsync(IReadOnlySet<string> knownCampaignIds, CancellationToken cancellationToken);
}

public sealed class TwitchApi : ITwitchApi
{
    private static readonly TimeSpan DetailsLifetime = TimeSpan.FromHours(3);
    private const int InventoryAttempts = 3;

    private readonly GqlClient _gql;
    private readonly TwitchSession _session;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, (CampaignDto Details, DateTimeOffset FetchedAt)> _detailsCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CampaignDto> _endedDetails = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private volatile List<GameEventDropDto>? _lastRewards;
    private volatile List<CampaignDto>? _lastListed;

    public TwitchApi(GqlClient gql, TwitchSession session, TimeProvider? clock = null)
    {
        _gql = gql;
        _session = session;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<Campaign>> GetCampaignsAsync(CancellationToken cancellationToken)
    {
        var inventoryTask = GetInventoryAsync(cancellationToken);
        var dashboardTask = _gql.QueryAsync(GqlOperations.Campaigns(), TwitchJsonContext.Default.DashboardData, cancellationToken);
        await Task.WhenAll(inventoryTask, dashboardTask).ConfigureAwait(false);

        var inventory = await inventoryTask.ConfigureAwait(false);
        var listed = (await dashboardTask.ConfigureAwait(false))?.CurrentUser?.DropCampaigns
            ?? throw new GqlException("Twitch did not return the campaign list.");
        _lastListed = listed;
        var dashboard = listed.Where(static c => c.Status is "ACTIVE" or "UPCOMING").ToList();

        var details = await GetDetailsAsync(dashboard, cancellationToken).ConfigureAwait(false);
        return CampaignMapper.Build(inventory, dashboard, details);
    }

    /// <summary>
    /// What Twitch still tells about the past, taken from the answers of the last campaign load
    /// (or asked for now, if nothing was loaded yet): the rewards awarded to the user and the
    /// campaigns that ended recently. Ended campaigns carry no progress: Twitch no longer reports
    /// it, so whether their drops were claimed has to be worked out from the rewards.
    /// </summary>
    /// <param name="knownCampaignIds">Ended campaigns the caller already has; they are left out.</param>
    public async Task<TwitchHistory> GetHistoryAsync(IReadOnlySet<string> knownCampaignIds, CancellationToken cancellationToken)
    {
        await _historyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var rewards = _lastRewards;
            var listed = _lastListed;
            if (rewards is null || listed is null)
            {
                var inventoryTask = GetInventoryAsync(cancellationToken);
                var dashboardTask = _gql.QueryAsync(GqlOperations.Campaigns(), TwitchJsonContext.Default.DashboardData, cancellationToken);
                await Task.WhenAll(inventoryTask, dashboardTask).ConfigureAwait(false);
                rewards = (await inventoryTask.ConfigureAwait(false)).GameEventDrops ?? [];
                listed = (await dashboardTask.ConfigureAwait(false))?.CurrentUser?.DropCampaigns ?? [];
                _lastListed = listed;
            }

            var ended = listed
                .Where(c => c.Status == "EXPIRED" && c.Id is { Length: > 0 } id && !knownCampaignIds.Contains(id))
                .ToList();

            // The details of a campaign that is over never change: each one is asked for once.
            var missing = ended.Select(static c => c.Id!).Where(id => !_endedDetails.ContainsKey(id)).Distinct().ToList();
            if (missing.Count > 0)
            {
                var operations = missing.Select(id => GqlOperations.CampaignDetails(_session.UserId, id)).ToList();
                var responses = await _gql
                    .QueryManyAsync(operations, TwitchJsonContext.Default.CampaignDetailsData, cancellationToken)
                    .ConfigureAwait(false);
                foreach (var response in responses)
                {
                    if (response?.User?.DropCampaign is { Id: { Length: > 0 } id } campaign)
                    {
                        _endedDetails[id] = campaign;
                    }
                }
            }

            var stillListed = ended.Select(static c => c.Id!).ToHashSet(StringComparer.Ordinal);
            foreach (var stale in _endedDetails.Keys.Where(id => !stillListed.Contains(id)).ToList())
            {
                _endedDetails.Remove(stale);
            }

            return new TwitchHistory(MapRewards(rewards), CampaignMapper.Build(null, ended, _endedDetails));
        }
        finally
        {
            _historyGate.Release();
        }
    }

    internal static List<AwardedReward> MapRewards(IEnumerable<GameEventDropDto> rewards)
    {
        var result = new List<AwardedReward>();
        foreach (var reward in rewards)
        {
            if (reward.Id is { Length: > 0 } id && reward.LastAwardedAt is { } when)
            {
                result.Add(new AwardedReward(
                    id,
                    string.IsNullOrWhiteSpace(reward.Name) ? id : reward.Name.Trim(),
                    string.IsNullOrWhiteSpace(reward.ImageURL) ? null : reward.ImageURL,
                    when,
                    Math.Max(1, reward.TotalCount ?? 1)));
            }
        }

        return result;
    }

    /// <summary>
    /// The user's inventory. Twitch sometimes returns it incomplete: without the user section or
    /// without the list of rewards already awarded. The former invalidates the load (with no
    /// inventory all progress would look like zero); the latter is retried and, if it persists,
    /// filled in with the last known list, since knowing which drops were already claimed depends on it.
    /// </summary>
    private async Task<InventoryBodyDto> GetInventoryAsync(CancellationToken cancellationToken)
    {
        InventoryBodyDto? inventory = null;
        for (var attempt = 1; attempt <= InventoryAttempts; attempt++)
        {
            var data = await _gql
                .QueryAsync(GqlOperations.Inventory(), TwitchJsonContext.Default.InventoryData, cancellationToken)
                .ConfigureAwait(false);
            inventory = data?.CurrentUser?.Inventory ?? inventory;
            if (inventory?.GameEventDrops is not null)
            {
                _lastRewards = inventory.GameEventDrops;
                return inventory;
            }

            if (attempt < InventoryAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        if (inventory is null)
        {
            throw new GqlException("Twitch did not return the inventory.");
        }

        return _lastRewards is null ? inventory : inventory.WithRewards(_lastRewards);
    }

    /// <summary>
    /// Campaign details almost never change, so they are kept for a few hours and each reload
    /// only requests campaigns that are new or whose cache entry has expired.
    /// </summary>
    private async Task<Dictionary<string, CampaignDto>> GetDetailsAsync(List<CampaignDto> dashboard, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var campaign in dashboard)
        {
            if (campaign.Id is not { Length: > 0 } id || !wanted.Add(id))
            {
                continue;
            }

            if (!_detailsCache.TryGetValue(id, out var cached) || now - cached.FetchedAt > DetailsLifetime)
            {
                missing.Add(id);
            }
        }

        if (missing.Count > 0)
        {
            var operations = missing.Select(id => GqlOperations.CampaignDetails(_session.UserId, id)).ToList();
            var responses = await _gql
                .QueryManyAsync(operations, TwitchJsonContext.Default.CampaignDetailsData, cancellationToken)
                .ConfigureAwait(false);
            foreach (var response in responses)
            {
                if (response?.User?.DropCampaign is { Id: { Length: > 0 } id } campaign)
                {
                    _detailsCache[id] = (campaign, now);
                }
            }
        }

        foreach (var stale in _detailsCache.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            _detailsCache.Remove(stale);
        }

        return _detailsCache.ToDictionary(static p => p.Key, static p => p.Value.Details, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<LiveStream>> GetDropsStreamsAsync(Game game, int limit, CancellationToken cancellationToken)
    {
        var data = await _gql
            .QueryAsync(GqlOperations.GameDirectory(game.Slug, limit, dropsEnabledOnly: true), TwitchJsonContext.Default.DirectoryData, cancellationToken)
            .ConfigureAwait(false);
        return MapDirectory(data);
    }

    public async Task<Game?> FindGameAsync(string name, CancellationToken cancellationToken)
    {
        var slug = Game.MakeSlug(name);
        if (string.IsNullOrWhiteSpace(name) || slug.Length == 0)
        {
            return null;
        }

        // By name first: that is how the game is written in the lists, and its directory address
        // cannot always be worked out from it ("NTE: Neverness to Everness" lives at
        // "neverness-to-everness"). The directory is the second try.
        var named = await _gql
            .QueryAsync(GqlOperations.GameByName(name.Trim()), TwitchJsonContext.Default.DirectoryData, cancellationToken)
            .ConfigureAwait(false);
        if (MapDirectoryGame(named, slug) is { } found)
        {
            return found;
        }

        var data = await _gql
            .QueryAsync(GqlOperations.GameDirectory(slug, limit: 1, dropsEnabledOnly: false), TwitchJsonContext.Default.DirectoryData, cancellationToken)
            .ConfigureAwait(false);
        return MapDirectoryGame(data, slug);
    }

    internal static Game? MapDirectoryGame(DirectoryData? data, string slug)
    {
        if (data?.Game is not { Id: { Length: > 0 } id } game)
        {
            return null;
        }

        // A lookup by name carries the image itself. In a directory answer the category has none,
        // but a live stream of it does; with nobody live the address is built from the id, which
        // is how the image server names its files.
        var boxArt = !string.IsNullOrWhiteSpace(game.BoxArtURL)
            ? game.BoxArtURL
            : game.Streams?.Edges?
                .Select(edge => edge.Node?.Game)
                .FirstOrDefault(candidate => candidate?.Id == id && !string.IsNullOrWhiteSpace(candidate.BoxArtURL))
                ?.BoxArtURL;
        return new Game(
            id,
            game.DisplayName ?? game.Name ?? slug,
            string.IsNullOrWhiteSpace(game.Slug) ? slug : game.Slug,
            Game.NormalizeBoxArt(boxArt) ?? $"https://static-cdn.jtvnw.net/ttv-boxart/{id}.jpg");
    }

    internal static List<LiveStream> MapDirectory(DirectoryData? data)
    {
        var result = new List<LiveStream>();
        foreach (var edge in data?.Game?.Streams?.Edges ?? [])
        {
            var node = edge.Node;
            if (node?.Broadcaster is not { Id: { Length: > 0 } channelId, Login: { Length: > 0 } login } broadcaster ||
                node.Id is not { Length: > 0 } broadcastId)
            {
                continue;
            }

            result.Add(new LiveStream(
                new ChannelRef(channelId, login, broadcaster.DisplayName),
                broadcastId,
                node.Game?.Id,
                node.Game?.DisplayName ?? node.Game?.Name,
                node.ViewersCount ?? 0,
                node.Title));
        }

        return result;
    }

    public async Task<IReadOnlyList<LiveStream>> GetLiveStreamsAsync(IReadOnlyList<ChannelRef> channels, CancellationToken cancellationToken)
    {
        if (channels.Count == 0)
        {
            return [];
        }

        var operations = channels.Select(static c => GqlOperations.StreamInfo(c.Login)).ToList();
        var responses = await _gql
            .QueryManyAsync(operations, TwitchJsonContext.Default.StreamInfoData, cancellationToken)
            .ConfigureAwait(false);
        var result = new List<LiveStream>();
        foreach (var response in responses)
        {
            if (MapStream(response) is { } stream)
            {
                result.Add(stream);
            }
        }

        return result;
    }

    internal static LiveStream? MapStream(StreamInfoData? data)
    {
        if (data?.User is not { Id: { Length: > 0 } channelId, Login: { Length: > 0 } login } user ||
            user.Stream is not { Id: { Length: > 0 } broadcastId } stream)
        {
            return null;
        }

        var game = user.BroadcastSettings?.Game;
        return new LiveStream(
            new ChannelRef(channelId, login, user.DisplayName),
            broadcastId,
            game?.Id,
            game?.DisplayName ?? game?.Name,
            stream.ViewersCount ?? 0,
            user.BroadcastSettings?.Title);
    }

    public async Task<IReadOnlySet<string>?> GetAvailableCampaignIdsAsync(string channelId, CancellationToken cancellationToken)
    {
        AvailableDropsData? data;
        try
        {
            data = await _gql
                .QueryAsync(GqlOperations.AvailableDrops(channelId), TwitchJsonContext.Default.AvailableDropsData, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (GqlException)
        {
            return null;
        }

        return MapAvailable(data);
    }

    internal static HashSet<string>? MapAvailable(AvailableDropsData? data)
    {
        if (data?.Channel is null)
        {
            return null;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var campaign in data.Channel.ViewerDropCampaigns ?? [])
        {
            if (campaign.Id is { Length: > 0 } id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    public async Task<PlaybackToken?> GetPlaybackTokenAsync(string channelLogin, CancellationToken cancellationToken)
    {
        var data = await _gql
            .QueryAsync(GqlOperations.PlaybackAccessToken(channelLogin), TwitchJsonContext.Default.PlaybackTokenData, cancellationToken)
            .ConfigureAwait(false);
        return data?.StreamPlaybackAccessToken is { Value: { Length: > 0 } value, Signature: { Length: > 0 } signature }
            ? new PlaybackToken(value, signature)
            : null;
    }

    public async Task<DropSession?> GetCurrentDropAsync(string channelId, CancellationToken cancellationToken)
    {
        var data = await _gql
            .QueryAsync(GqlOperations.CurrentDrop(channelId), TwitchJsonContext.Default.CurrentDropData, cancellationToken)
            .ConfigureAwait(false);
        return MapSession(data);
    }

    internal static DropSession? MapSession(CurrentDropData? data) =>
        data?.CurrentUser?.DropCurrentSession is { DropID: { Length: > 0 } dropId } session
            ? new DropSession(
                dropId,
                session.CurrentMinutesWatched ?? 0,
                session.RequiredMinutesWatched ?? 0,
                session.Channel?.Id,
                session.Channel?.DisplayName ?? session.Channel?.Name)
            : null;

    public async Task<ClaimResult> ClaimDropAsync(string dropInstanceId, CancellationToken cancellationToken)
    {
        ClaimData? data;
        try
        {
            data = await _gql
                .QueryAsync(GqlOperations.ClaimDrop(dropInstanceId), TwitchJsonContext.Default.ClaimData, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (GqlException)
        {
            // Whatever the error, assume the claim may not have gone through.
            return ClaimResult.Failed;
        }

        return MapClaim(data);
    }

    internal static ClaimResult MapClaim(ClaimData? data) => data?.ClaimDropRewards?.Status switch
    {
        "ELIGIBLE_FOR_ALL" => ClaimResult.Claimed,
        "DROP_INSTANCE_ALREADY_CLAIMED" => ClaimResult.AlreadyClaimed,
        _ => ClaimResult.Failed,
    };
}
