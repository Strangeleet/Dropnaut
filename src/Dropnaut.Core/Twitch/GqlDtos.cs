using System.Text.Json.Serialization;

namespace Dropnaut.Core.Twitch;

// Shape of the GQL responses the app consumes. Only the fields in use are declared;
// everything is nullable because Twitch often omits or nulls fields.

internal sealed class GameDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? DisplayName { get; init; }

    public string? Slug { get; init; }

    public string? BoxArtURL { get; init; }
}

internal sealed class CampaignSelfDto
{
    public bool? IsAccountConnected { get; init; }
}

internal sealed class OwnerDto
{
    public string? Name { get; init; }
}

internal sealed class AclChannelDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? DisplayName { get; init; }
}

internal sealed class AclDto
{
    public List<AclChannelDto>? Channels { get; init; }

    public bool? IsEnabled { get; init; }
}

internal sealed class BenefitDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? ImageAssetURL { get; init; }

    public string? DistributionType { get; init; }
}

internal sealed class BenefitEdgeDto
{
    public BenefitDto? Benefit { get; init; }
}

internal sealed class DropRefDto
{
    public string? Id { get; init; }
}

internal sealed class DropSelfDto
{
    public int? CurrentMinutesWatched { get; init; }

    public bool? IsClaimed { get; init; }

    public string? DropInstanceID { get; init; }

    public bool? HasPreconditionsMet { get; init; }
}

internal sealed class TimeBasedDropDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public DateTimeOffset? StartAt { get; init; }

    public DateTimeOffset? EndAt { get; init; }

    public int? RequiredMinutesWatched { get; init; }

    public int? RequiredSubs { get; init; }

    public List<DropRefDto>? PreconditionDrops { get; init; }

    public List<BenefitEdgeDto>? BenefitEdges { get; init; }

    public DropSelfDto? Self { get; init; }
}

internal sealed class CampaignDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? Status { get; init; }

    public DateTimeOffset? StartAt { get; init; }

    public DateTimeOffset? EndAt { get; init; }

    public string? AccountLinkURL { get; init; }

    public string? DetailsURL { get; init; }

    public string? ImageURL { get; init; }

    public CampaignSelfDto? Self { get; init; }

    public GameDto? Game { get; init; }

    public OwnerDto? Owner { get; init; }

    public AclDto? Allow { get; init; }

    public List<TimeBasedDropDto>? TimeBasedDrops { get; init; }
}

internal sealed class GameEventDropDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? ImageURL { get; init; }

    public DateTimeOffset? LastAwardedAt { get; init; }

    public int? TotalCount { get; init; }
}

// Inventory
internal sealed class InventoryBodyDto
{
    public List<CampaignDto>? DropCampaignsInProgress { get; init; }

    public List<GameEventDropDto>? GameEventDrops { get; init; }

    public InventoryBodyDto WithRewards(List<GameEventDropDto> rewards) => new()
    {
        DropCampaignsInProgress = DropCampaignsInProgress,
        GameEventDrops = rewards,
    };
}

internal sealed class InventoryUserDto
{
    public InventoryBodyDto? Inventory { get; init; }
}

internal sealed class InventoryData
{
    public InventoryUserDto? CurrentUser { get; init; }
}

// ViewerDropsDashboard
internal sealed class DashboardUserDto
{
    public List<CampaignDto>? DropCampaigns { get; init; }
}

internal sealed class DashboardData
{
    public DashboardUserDto? CurrentUser { get; init; }
}

// DropCampaignDetails
internal sealed class CampaignDetailsUserDto
{
    public CampaignDto? DropCampaign { get; init; }
}

internal sealed class CampaignDetailsData
{
    public CampaignDetailsUserDto? User { get; init; }
}

// VideoPlayerStreamInfoOverlayChannel
internal sealed class BroadcastSettingsDto
{
    public string? Title { get; init; }

    public GameDto? Game { get; init; }
}

internal sealed class StreamDto
{
    public string? Id { get; init; }

    public int? ViewersCount { get; init; }
}

internal sealed class StreamUserDto
{
    public string? Id { get; init; }

    public string? Login { get; init; }

    public string? DisplayName { get; init; }

    public BroadcastSettingsDto? BroadcastSettings { get; init; }

    public StreamDto? Stream { get; init; }
}

internal sealed class StreamInfoData
{
    public StreamUserDto? User { get; init; }
}

// DropsHighlightService_AvailableDrops
internal sealed class AvailableCampaignDto
{
    public string? Id { get; init; }
}

internal sealed class AvailableChannelDto
{
    public string? Id { get; init; }

    public List<AvailableCampaignDto>? ViewerDropCampaigns { get; init; }
}

internal sealed class AvailableDropsData
{
    public AvailableChannelDto? Channel { get; init; }
}

// PlaybackAccessToken
internal sealed class PlaybackTokenDto
{
    public string? Value { get; init; }

    public string? Signature { get; init; }
}

internal sealed class PlaybackTokenData
{
    public PlaybackTokenDto? StreamPlaybackAccessToken { get; init; }
}

// DirectoryPage_Game
internal sealed class BroadcasterDto
{
    public string? Id { get; init; }

    public string? Login { get; init; }

    public string? DisplayName { get; init; }
}

internal sealed class DirectoryStreamDto
{
    public string? Id { get; init; }

    public string? Title { get; init; }

    public int? ViewersCount { get; init; }

    public BroadcasterDto? Broadcaster { get; init; }

    public GameDto? Game { get; init; }
}

internal sealed class DirectoryEdgeDto
{
    public DirectoryStreamDto? Node { get; init; }
}

internal sealed class DirectoryStreamsDto
{
    public List<DirectoryEdgeDto>? Edges { get; init; }
}

internal sealed class DirectoryGameDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? DisplayName { get; init; }

    public string? Slug { get; init; }

    public string? BoxArtURL { get; init; }

    public DirectoryStreamsDto? Streams { get; init; }
}

internal sealed class DirectoryData
{
    public DirectoryGameDto? Game { get; init; }
}

// DropCurrentSessionContext
internal sealed class DropSessionChannelDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? DisplayName { get; init; }
}

internal sealed class DropSessionDto
{
    public DropSessionChannelDto? Channel { get; init; }

    public int? CurrentMinutesWatched { get; init; }

    public int? RequiredMinutesWatched { get; init; }

    public string? DropID { get; init; }
}

internal sealed class CurrentDropUserDto
{
    public DropSessionDto? DropCurrentSession { get; init; }
}

internal sealed class CurrentDropData
{
    public CurrentDropUserDto? CurrentUser { get; init; }
}

// DropsPage_ClaimDropRewards
internal sealed class ClaimRewardsDto
{
    public string? Status { get; init; }
}

internal sealed class ClaimData
{
    public ClaimRewardsDto? ClaimDropRewards { get; init; }
}

// id.twitch.tv/oauth2/validate
internal sealed class ValidateDto
{
    [JsonPropertyName("client_id")]
    public string? ClientId { get; init; }

    [JsonPropertyName("login")]
    public string? Login { get; init; }

    [JsonPropertyName("user_id")]
    public string? UserId { get; init; }

    [JsonPropertyName("expires_in")]
    public long? ExpiresIn { get; init; }
}

// id.twitch.tv/oauth2/device
internal sealed class DeviceCodeDto
{
    [JsonPropertyName("device_code")]
    public string? DeviceCode { get; init; }

    [JsonPropertyName("user_code")]
    public string? UserCode { get; init; }

    [JsonPropertyName("verification_uri")]
    public string? VerificationUri { get; init; }

    [JsonPropertyName("interval")]
    public double? Interval { get; init; }

    [JsonPropertyName("expires_in")]
    public double? ExpiresIn { get; init; }
}

// id.twitch.tv/oauth2/token
internal sealed class TokenDto
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; init; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; init; }
}

// What id.twitch.tv answers when it says no.
internal sealed class OAuthErrorDto
{
    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(InventoryData))]
[JsonSerializable(typeof(DashboardData))]
[JsonSerializable(typeof(CampaignDetailsData))]
[JsonSerializable(typeof(StreamInfoData))]
[JsonSerializable(typeof(AvailableDropsData))]
[JsonSerializable(typeof(PlaybackTokenData))]
[JsonSerializable(typeof(DirectoryData))]
[JsonSerializable(typeof(CurrentDropData))]
[JsonSerializable(typeof(ClaimData))]
[JsonSerializable(typeof(ValidateDto))]
[JsonSerializable(typeof(DeviceCodeDto))]
[JsonSerializable(typeof(TokenDto))]
[JsonSerializable(typeof(OAuthErrorDto))]
internal sealed partial class TwitchJsonContext : JsonSerializerContext;
