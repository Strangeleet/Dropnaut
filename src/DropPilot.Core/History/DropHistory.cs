using System.Text.Json;
using DropPilot.Core.Infra;
using DropPilot.Core.Model;

namespace DropPilot.Core.History;

/// <summary>
/// What the user earned, kept on disk. Twitch remembers every reward it awarded, but it stops
/// listing a campaign about a day after it ends and never tells the minutes of one that is over.
/// So every campaign the user made progress in is remembered here while it runs, and ended
/// campaigns stay visible for a while with the state each drop was left in.
/// </summary>
public sealed class DropHistory
{
    /// <summary>How long an ended campaign is kept.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(45);

    /// <summary>Twitch lets a finished drop be claimed for a day after its campaign ends.</summary>
    public static readonly TimeSpan ClaimGrace = TimeSpan.FromHours(24);

    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);

    private readonly string? _path;
    private readonly IActivityLog? _log;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Lock _saveGate = new();
    private readonly Dictionary<string, PastCampaign> _campaigns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AwardedReward> _rewards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RewardLabel> _labels = new(StringComparer.Ordinal);
    private string? _userId;
    private bool _dirty;
    private DateTimeOffset _savedAt;

    /// <param name="path">File the history is kept in; null keeps it in memory only.</param>
    public DropHistory(string? path = null, IActivityLog? log = null, TimeProvider? clock = null)
    {
        _path = path;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        _savedAt = _clock.GetUtcNow();
        Load();
    }

    /// <summary>
    /// Says whose history this is. The history of another account is discarded: it must never be
    /// shown as this one's. Returns true when something was discarded.
    /// </summary>
    public bool SetAccount(string userId)
    {
        bool discarded;
        lock (_gate)
        {
            if (_userId == userId)
            {
                return false;
            }

            discarded = _userId is not null && (_campaigns.Count > 0 || _rewards.Count > 0 || _labels.Count > 0);
            if (_userId is not null)
            {
                _campaigns.Clear();
                _rewards.Clear();
                _labels.Clear();
            }

            _userId = userId;
            _dirty = true;
        }

        Save();
        return discarded;
    }

    /// <summary>Ids of the campaigns already remembered.</summary>
    public IReadOnlySet<string> KnownIds()
    {
        lock (_gate)
        {
            return _campaigns.Keys.ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Campaigns that are settled: the ones the user completed (even if they are still running)
    /// and the ones that ended with some progress. The most recently settled comes first.
    /// </summary>
    public IReadOnlyList<PastCampaign> Finished()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            return [.. _campaigns.Values
                .Where(c => c.EndsAt <= now || c.IsComplete)
                .OrderByDescending(c => SettledAt(c, now))
                .ThenByDescending(static c => c.EndsAt)];
        }
    }

    /// <summary>When a campaign was settled: its last claim if it was completed, its end otherwise.</summary>
    private static DateTimeOffset SettledAt(PastCampaign campaign, DateTimeOffset now)
    {
        var settled = campaign.IsComplete
            ? campaign.Drops.Max(static d => d.ClaimedAt) ?? campaign.EndsAt
            : campaign.EndsAt;
        return settled <= now ? settled : now;
    }

    /// <summary>Every reward Twitch awarded, most recent first.</summary>
    public IReadOnlyList<RewardEntry> Rewards()
    {
        lock (_gate)
        {
            return [.. _rewards.Values
                .OrderByDescending(static r => r.AwardedAt)
                .Select(r => _labels.TryGetValue(r.Id, out var label)
                    ? new RewardEntry(r, label.Game, label.Campaign)
                    : new RewardEntry(r, null, null))];
        }
    }

    /// <summary>
    /// Takes in a fresh view of Twitch: the campaigns it lists (running ones with the user's
    /// progress, and ended ones without it) and the rewards it awarded. Campaigns with progress
    /// are remembered, claims are worked out from the rewards, and old entries are dropped.
    /// Returns true when the history changed.
    /// </summary>
    public bool Record(IEnumerable<Campaign> campaigns, IReadOnlyList<AwardedReward>? rewards = null)
    {
        bool changed;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();

            // Twitch sometimes answers without the rewards: an empty list then means "unknown".
            changed = rewards is { Count: > 0 } && ReplaceRewards(rewards);

            var listed = new Dictionary<string, Campaign>(StringComparer.Ordinal);
            foreach (var campaign in campaigns)
            {
                listed[campaign.Id] = campaign;
            }

            var offers = BuildOffers(listed.Values);
            foreach (var campaign in listed.Values)
            {
                _campaigns.TryGetValue(campaign.Id, out var known);
                var candidate = Infer(Merge(known, campaign), offers);
                if (known is null ? candidate.HasProgress : !Same(known, candidate))
                {
                    _campaigns[campaign.Id] = candidate;
                    changed = true;
                }
            }

            // Campaigns Twitch no longer lists: a late claim can still turn up among the rewards.
            foreach (var known in _campaigns.Values.Where(c => !listed.ContainsKey(c.Id)).ToList())
            {
                var inferred = Infer(known, offers);
                if (!Same(known, inferred))
                {
                    _campaigns[known.Id] = inferred;
                    changed = true;
                }
            }

            changed |= LabelRewards(offers);
            changed |= Prune(now);
            _dirty |= changed;
        }

        if (changed)
        {
            Save();
        }

        return changed;
    }

    /// <summary>
    /// Refreshes one campaign from its live state (minutes move while it is being watched).
    /// Cheap enough to call on every progress report: the file is written only now and then.
    /// </summary>
    public bool Touch(Campaign campaign)
    {
        bool changed;
        bool due;
        lock (_gate)
        {
            _campaigns.TryGetValue(campaign.Id, out var known);
            var merged = Merge(known, campaign);
            changed = known is null ? merged.HasProgress : !Same(known, merged);
            if (changed)
            {
                _campaigns[campaign.Id] = merged;
                _dirty = true;
            }

            due = _dirty && _clock.GetUtcNow() - _savedAt >= SaveInterval;
        }

        if (due)
        {
            Save();
        }

        return changed;
    }

    /// <summary>
    /// Records that a drop was claimed just now. Its rewards join the list at once, without
    /// waiting for Twitch to be asked again; the next answer from Twitch replaces them.
    /// </summary>
    public void MarkClaimed(Campaign campaign, Drop drop)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var benefit in drop.Benefits)
            {
                var count = _rewards.TryGetValue(benefit.Id, out var before) ? before.Count + 1 : 1;
                _rewards[benefit.Id] = new AwardedReward(benefit.Id, benefit.Name, benefit.ImageUrl ?? before?.ImageUrl, now, count);
                _labels[benefit.Id] = new RewardLabel(campaign.Game.Name, campaign.Name);
            }

            _campaigns.TryGetValue(campaign.Id, out var known);
            var merged = Merge(known, campaign);
            _campaigns[campaign.Id] = merged with
            {
                Drops = [.. merged.Drops.Select(d => d.Id != drop.Id
                    ? d
                    : d with
                    {
                        IsClaimed = true,
                        ClaimedAt = d.ClaimedAt ?? now,
                        Minutes = Math.Max(d.Minutes, d.RequiredMinutes),
                    })],
            };
            _dirty = true;
        }

        Save();
    }

    /// <summary>Writes pending changes, if there are any.</summary>
    public void Flush() => Save();

    // ───────────────────────────── Merging ─────────────────────────────

    /// <summary>
    /// Brings what is remembered up to date with what Twitch says now. Nothing is ever lost:
    /// minutes only grow and a claimed drop stays claimed, because an ended campaign comes back
    /// from Twitch with no progress at all.
    /// </summary>
    private static PastCampaign Merge(PastCampaign? known, Campaign campaign)
    {
        var old = known?.Drops.ToDictionary(static d => d.Id, StringComparer.Ordinal)
            ?? new Dictionary<string, PastDrop>(StringComparer.Ordinal);
        var drops = new List<PastDrop>(campaign.Drops.Count);
        foreach (var drop in campaign.Drops)
        {
            old.Remove(drop.Id, out var before);
            var required = Math.Max(0, drop.RequiredMinutes);
            var claimed = drop.IsClaimed || before?.IsClaimed == true;
            var minutes = Math.Max(drop.CurrentMinutes, before?.Minutes ?? 0);
            minutes = claimed ? Math.Max(minutes, required) : Math.Min(minutes, required);
            drops.Add(new PastDrop
            {
                Id = drop.Id,
                Name = drop.RewardText,
                ImageUrl = drop.ImageUrl ?? before?.ImageUrl,
                BenefitIds = [.. drop.Benefits.Select(static b => b.Id)],
                RequiredMinutes = required,
                Minutes = Math.Max(0, minutes),
                StartsAt = drop.StartsAt,
                EndsAt = drop.EndsAt,
                IsClaimed = claimed,
                ClaimedAt = before?.ClaimedAt,
            });
        }

        // Drops Twitch stopped listing are kept as they were.
        drops.AddRange(old.Values);

        return new PastCampaign
        {
            Id = campaign.Id,
            Name = campaign.Name,
            GameName = campaign.Game.Name,
            GameArt = campaign.Game.BoxArtBaseUrl ?? known?.GameArt,
            StartsAt = campaign.StartsAt,
            EndsAt = campaign.EndsAt,
            IsLinked = campaign.IsLinked || known?.IsLinked == true,
            DetailsUrl = campaign.DetailsUrl ?? known?.DetailsUrl,
            Drops = drops,
        };
    }

    private static bool Same(PastCampaign a, PastCampaign b)
    {
        if (a.Name != b.Name || a.GameName != b.GameName || a.GameArt != b.GameArt ||
            a.StartsAt != b.StartsAt || a.EndsAt != b.EndsAt || a.IsLinked != b.IsLinked ||
            a.DetailsUrl != b.DetailsUrl || a.Drops.Count != b.Drops.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Drops.Count; i++)
        {
            var x = a.Drops[i];
            var y = b.Drops[i];
            if (x.Id != y.Id || x.Name != y.Name || x.ImageUrl != y.ImageUrl ||
                x.RequiredMinutes != y.RequiredMinutes || x.Minutes != y.Minutes ||
                x.StartsAt != y.StartsAt || x.EndsAt != y.EndsAt ||
                x.IsClaimed != y.IsClaimed || x.ClaimedAt != y.ClaimedAt ||
                !x.BenefitIds.SequenceEqual(y.BenefitIds, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // ───────────────────────────── Rewards ─────────────────────────────

    /// <summary>A campaign that gives a certain reward, and when its drop could be earned.</summary>
    private sealed record Offer(string CampaignId, string Game, string Campaign, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    private bool ReplaceRewards(IReadOnlyList<AwardedReward> rewards)
    {
        var fresh = new Dictionary<string, AwardedReward>(StringComparer.Ordinal);
        foreach (var reward in rewards)
        {
            fresh[reward.Id] = reward;
        }

        if (fresh.Count == _rewards.Count && fresh.All(pair => _rewards.TryGetValue(pair.Key, out var old) && old == pair.Value))
        {
            return false;
        }

        _rewards.Clear();
        foreach (var (id, reward) in fresh)
        {
            _rewards[id] = reward;
        }

        foreach (var orphan in _labels.Keys.Where(id => !_rewards.ContainsKey(id)).ToList())
        {
            _labels.Remove(orphan);
        }

        return true;
    }

    /// <summary>Every known campaign that gives each reward: the listed ones and the remembered ones.</summary>
    private Dictionary<string, List<Offer>> BuildOffers(IEnumerable<Campaign> listed)
    {
        var offers = new Dictionary<string, List<Offer>>(StringComparer.Ordinal);
        void Add(string benefitId, Offer offer)
        {
            if (!offers.TryGetValue(benefitId, out var list))
            {
                offers[benefitId] = list = [];
            }

            list.Add(offer);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var campaign in listed)
        {
            seen.Add(campaign.Id);
            foreach (var drop in campaign.Drops)
            {
                foreach (var benefit in drop.Benefits)
                {
                    Add(benefit.Id, new Offer(campaign.Id, campaign.Game.Name, campaign.Name, drop.StartsAt, drop.EndsAt));
                }
            }
        }

        foreach (var campaign in _campaigns.Values)
        {
            if (seen.Contains(campaign.Id))
            {
                continue;
            }

            foreach (var drop in campaign.Drops)
            {
                foreach (var benefitId in drop.BenefitIds)
                {
                    Add(benefitId, new Offer(campaign.Id, campaign.GameName, campaign.Name, drop.StartsAt, drop.EndsAt));
                }
            }
        }

        return offers;
    }

    /// <summary>
    /// Whether an award is this drop's. It is when it happened while the drop could be earned.
    /// In the day after, it still is (a finished drop can be claimed late), unless another
    /// campaign that gives the same reward was running at that moment: then it is that one's.
    /// </summary>
    private static bool Belongs(AwardedReward reward, string campaignId, PastDrop drop, Dictionary<string, List<Offer>> offers)
    {
        var at = reward.AwardedAt;
        if (at < drop.StartsAt || at >= drop.EndsAt + ClaimGrace)
        {
            return false;
        }

        if (at < drop.EndsAt)
        {
            return true;
        }

        return !offers.TryGetValue(reward.Id, out var others)
            || !others.Any(o => o.CampaignId != campaignId && at >= o.StartsAt && at < o.EndsAt);
    }

    /// <summary>
    /// Works out claims from the rewards Twitch awarded: an unclaimed drop whose reward was awarded
    /// in its time is claimed, and a claimed drop with no date gets the date of the award.
    /// </summary>
    private PastCampaign Infer(PastCampaign campaign, Dictionary<string, List<Offer>> offers)
    {
        if (_rewards.Count == 0)
        {
            return campaign;
        }

        // A reward shared by several drops counts only as many times as Twitch awarded it.
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var drop in campaign.Drops.Where(static d => d.IsClaimed))
        {
            foreach (var benefitId in drop.BenefitIds)
            {
                used[benefitId] = used.GetValueOrDefault(benefitId) + 1;
            }
        }

        PastDrop[]? updated = null;
        for (var i = 0; i < campaign.Drops.Count; i++)
        {
            var drop = campaign.Drops[i];
            if (drop.IsClaimed && drop.ClaimedAt is not null)
            {
                continue;
            }

            var awards = new List<AwardedReward>();
            foreach (var benefitId in drop.BenefitIds)
            {
                if (_rewards.TryGetValue(benefitId, out var reward))
                {
                    awards.Add(reward);
                }
            }

            if (awards.Count == 0 || !awards.All(a => Belongs(a, campaign.Id, drop, offers)))
            {
                continue;
            }

            var when = awards.Max(static a => a.AwardedAt);
            PastDrop result;
            if (drop.IsClaimed)
            {
                result = drop with { ClaimedAt = when };
            }
            else
            {
                if (awards.Any(a => used.GetValueOrDefault(a.Id) >= a.Count))
                {
                    continue;
                }

                foreach (var award in awards)
                {
                    used[award.Id] = used.GetValueOrDefault(award.Id) + 1;
                }

                result = drop with
                {
                    IsClaimed = true,
                    ClaimedAt = when,
                    Minutes = Math.Max(drop.Minutes, drop.RequiredMinutes),
                };
            }

            updated ??= [.. campaign.Drops];
            updated[i] = result;
        }

        return updated is null ? campaign : campaign with { Drops = updated };
    }

    /// <summary>Notes which campaign each reward came from, so the list of rewards can say it.</summary>
    private bool LabelRewards(Dictionary<string, List<Offer>> offers)
    {
        var changed = false;
        foreach (var reward in _rewards.Values)
        {
            if (!offers.TryGetValue(reward.Id, out var list))
            {
                continue;
            }

            var at = reward.AwardedAt;
            var source = Pick(list.Where(o => at >= o.StartsAt && at < o.EndsAt))
                ?? Pick(list.Where(o => at >= o.EndsAt && at < o.EndsAt + ClaimGrace).OrderByDescending(static o => o.EndsAt));
            if (source is null)
            {
                continue;
            }

            var label = new RewardLabel(source.Game, source.Campaign);
            if (!_labels.TryGetValue(reward.Id, out var old) || old != label)
            {
                _labels[reward.Id] = label;
                changed = true;
            }
        }

        return changed;

        // Among several candidates, a campaign the user made progress in is the likely source.
        Offer? Pick(IEnumerable<Offer> candidates)
        {
            Offer? first = null;
            foreach (var candidate in candidates)
            {
                if (_campaigns.ContainsKey(candidate.CampaignId))
                {
                    return candidate;
                }

                first ??= candidate;
            }

            return first;
        }
    }

    private bool Prune(DateTimeOffset now)
    {
        var old = _campaigns.Values.Where(c => c.EndsAt + Retention < now).Select(static c => c.Id).ToList();
        foreach (var id in old)
        {
            _campaigns.Remove(id);
        }

        return old.Count > 0;
    }

    // ───────────────────────────── File ─────────────────────────────

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            HistoryFile? file;
            using (var stream = File.OpenRead(_path))
            {
                file = JsonSerializer.Deserialize(stream, HistoryJsonContext.Default.HistoryFile);
            }

            if (file is null)
            {
                return;
            }

            _userId = file.UserId;
            foreach (var campaign in file.Campaigns ?? [])
            {
                if (campaign is { Id.Length: > 0 })
                {
                    _campaigns[campaign.Id] = campaign with
                    {
                        GameArt = Https(campaign.GameArt),
                        DetailsUrl = Https(campaign.DetailsUrl),
                        Drops = [.. (campaign.Drops ?? []).Select(static d => d with
                        {
                            ImageUrl = Https(d.ImageUrl),
                            BenefitIds = d.BenefitIds ?? [],
                        })],
                    };
                }
            }

            foreach (var reward in file.Rewards ?? [])
            {
                if (reward is { Id.Length: > 0 })
                {
                    _rewards[reward.Id] = reward with { ImageUrl = Https(reward.ImageUrl) };
                }
            }

            foreach (var (id, label) in file.Labels ?? [])
            {
                if (label is not null)
                {
                    _labels[id] = label;
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged file is not worth stopping for: what Twitch still lists is recorded again.
            _campaigns.Clear();
            _rewards.Clear();
            _labels.Clear();
            _log?.Debug($"Could not read the history: {exception.Message}");
        }
    }

    private void Save()
    {
        lock (_saveGate)
        {
            HistoryFile file;
            lock (_gate)
            {
                if (!_dirty)
                {
                    return;
                }

                _dirty = false;
                _savedAt = _clock.GetUtcNow();
                file = new HistoryFile
                {
                    UserId = _userId,
                    Campaigns = [.. _campaigns.Values.OrderByDescending(static c => c.EndsAt)],
                    Rewards = [.. _rewards.Values.OrderByDescending(static r => r.AwardedAt)],
                    Labels = new Dictionary<string, RewardLabel>(_labels, StringComparer.Ordinal),
                };
            }

            if (_path is null)
            {
                return;
            }

            try
            {
                if (Path.GetDirectoryName(_path) is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                }

                var temporary = _path + ".tmp";
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(file, HistoryJsonContext.Default.HistoryFile));
                File.Move(temporary, _path, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                lock (_gate)
                {
                    _dirty = true;
                }

                _log?.Debug($"Could not save the history: {exception.Message}");
            }
        }
    }

    /// <summary>Addresses read from the file are only used when they are plain https ones.</summary>
    private static string? Https(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? address : null;
}
