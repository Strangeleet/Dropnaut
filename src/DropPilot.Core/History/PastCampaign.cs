using System.Text.Json.Serialization;
using DropPilot.Core.Model;

namespace DropPilot.Core.History;

/// <summary>A drop of a campaign as the history remembers it.</summary>
public sealed record PastDrop
{
    public required string Id { get; init; }

    /// <summary>What the drop gives (the names of its rewards).</summary>
    public required string Name { get; init; }

    public string? ImageUrl { get; init; }

    /// <summary>Ids of the rewards it gives; they tie the drop to what Twitch says it awarded.</summary>
    public IReadOnlyList<string> BenefitIds { get; init; } = [];

    public int RequiredMinutes { get; init; }

    /// <summary>Minutes watched, as last known. Zero when the campaign was never seen while it ran.</summary>
    public int Minutes { get; init; }

    public DateTimeOffset StartsAt { get; init; }

    public DateTimeOffset EndsAt { get; init; }

    public bool IsClaimed { get; init; }

    /// <summary>When it was claimed, if that is known.</summary>
    public DateTimeOffset? ClaimedAt { get; init; }

    [JsonIgnore]
    public double Progress => IsClaimed
        ? 1.0
        : RequiredMinutes <= 0 ? 0.0 : Math.Clamp((double)Minutes / RequiredMinutes, 0.0, 1.0);
}

/// <summary>A campaign the user earned something in, kept after Twitch stops listing it.</summary>
public sealed record PastCampaign
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string GameName { get; init; }

    /// <summary>Box art address of the game, without the size.</summary>
    public string? GameArt { get; init; }

    public DateTimeOffset StartsAt { get; init; }

    public DateTimeOffset EndsAt { get; init; }

    public bool IsLinked { get; init; }

    public string? DetailsUrl { get; init; }

    public IReadOnlyList<PastDrop> Drops { get; init; } = [];

    [JsonIgnore]
    public int ClaimedDrops => Drops.Count(static d => d.IsClaimed);

    [JsonIgnore]
    public bool IsComplete => Drops.Count > 0 && Drops.All(static d => d.IsClaimed);

    /// <summary>Something was claimed or at least some minutes were watched.</summary>
    [JsonIgnore]
    public bool HasProgress => Drops.Any(static d => d.IsClaimed || d.Minutes > 0);

    public string? BoxArt(int width, int height) =>
        GameArt is null ? null : new Game(string.Empty, GameName, string.Empty, GameArt).BoxArt(width, height);
}

/// <summary>Which campaign a reward came from, when the history could tell.</summary>
public sealed record RewardLabel(string Game, string Campaign);

/// <summary>A reward Twitch awarded, with the campaign it came from when that is known.</summary>
public sealed record RewardEntry(AwardedReward Reward, string? GameName, string? CampaignName);

internal sealed class HistoryFile
{
    public int Version { get; set; } = 1;

    /// <summary>Twitch account the history belongs to.</summary>
    public string? UserId { get; set; }

    public List<PastCampaign> Campaigns { get; set; } = [];

    public List<AwardedReward> Rewards { get; set; } = [];

    public Dictionary<string, RewardLabel> Labels { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HistoryFile))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;
