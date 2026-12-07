namespace DropPilot.Core.Model;

/// <summary>
/// A reward Twitch has awarded to the user, as the inventory lists it. A reward awarded several
/// times appears once, with the moment of the last award and how many times it was given.
/// </summary>
public sealed record AwardedReward(string Id, string Name, string? ImageUrl, DateTimeOffset AwardedAt, int Count);

/// <summary>
/// What Twitch still tells about the past: every reward it awarded to the user, and the campaigns
/// that ended recently (it keeps listing them for about a day), without any progress of the user.
/// </summary>
public sealed record TwitchHistory(IReadOnlyList<AwardedReward> Rewards, IReadOnlyList<Campaign> EndedCampaigns)
{
    public static TwitchHistory Empty { get; } = new([], []);
}
