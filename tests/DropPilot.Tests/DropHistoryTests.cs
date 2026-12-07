using System.Text.Json;
using DropPilot.Core.History;
using DropPilot.Core.Model;
using DropPilot.Core.Twitch;

namespace DropPilot.Tests;

public sealed class DropHistoryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "droppilot-tests-" + Guid.NewGuid().ToString("N"));
    private readonly MovableClock _clock = new(Make.Now);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string HistoryPath => Path.Combine(_directory, "history.json");

    private DropHistory Open() => new(HistoryPath, clock: _clock);

    /// <summary>A reward as Twitch lists it for the drop the test helpers build.</summary>
    private static AwardedReward Award(string dropId, DateTimeOffset at, int count = 1) =>
        new("benefit-" + dropId, "Reward " + dropId, null, at, count);

    /// <summary>The same campaign as Twitch lists it once it is over: no progress at all.</summary>
    private static Campaign AsEnded(Campaign campaign) => new()
    {
        Id = campaign.Id,
        Name = campaign.Name,
        Game = campaign.Game,
        Status = CampaignStatus.Expired,
        StartsAt = campaign.StartsAt,
        EndsAt = campaign.EndsAt,
        IsLinked = campaign.IsLinked,
        Drops = [.. campaign.Drops.Select(d => Make.Drop(d.Id, d.RequiredMinutes, campaignId: campaign.Id, starts: d.StartsAt, ends: d.EndsAt))],
    };

    [Fact]
    public void A_campaign_with_progress_is_remembered_after_it_ends_with_the_state_of_each_drop()
    {
        var history = Open();
        var campaign = Make.Campaign("c1", "Fortnite", ends: Make.Now.AddHours(2), drops:
        [
            Make.Drop("a", 60, claimed: true, campaignId: "c1", ends: Make.Now.AddHours(2)),
            Make.Drop("b", 120, current: 45, campaignId: "c1", ends: Make.Now.AddHours(2)),
        ]);

        Assert.True(history.Record([campaign]));
        Assert.Empty(history.Finished());

        _clock.Now = Make.Now.AddHours(3);
        var ended = Assert.Single(history.Finished());
        Assert.Equal("Fortnite", ended.GameName);
        Assert.Equal(1, ended.ClaimedDrops);
        Assert.False(ended.IsComplete);
        Assert.Equal(60, ended.Drops[0].Minutes);
        Assert.True(ended.Drops[0].IsClaimed);
        Assert.Equal(45, ended.Drops[1].Minutes);
        Assert.False(ended.Drops[1].IsClaimed);
    }

    [Fact]
    public void A_completed_campaign_is_listed_while_it_is_still_running_and_the_latest_settled_comes_first()
    {
        var history = Open();
        var done = Make.Campaign("done", "Diablo IV", ends: Make.Now.AddDays(8), drops:
            [Make.Drop("blade", 120, claimed: true, campaignId: "done", ends: Make.Now.AddDays(8))]);
        var ended = Make.Campaign("ended", "Fortnite", ends: Make.Now.AddHours(-4), drops:
            [Make.Drop("outfit", 120, current: 30, campaignId: "ended", ends: Make.Now.AddHours(-4))]);
        var running = Make.Campaign("running", "WAKFU", drops:
            [Make.Drop("x", 60, current: 3, campaignId: "running")]);

        history.Record([done, ended, running], [Award("blade", Make.Now.AddHours(-1))]);

        Assert.Equal(["done", "ended"], history.Finished().Select(static c => c.Id));
    }

    [Fact]
    public void Campaigns_without_any_progress_are_not_kept()
    {
        var history = Open();

        Assert.False(history.Record([Make.Campaign("idle", "Game")]));
        Assert.Empty(history.KnownIds());
    }

    [Fact]
    public void What_was_known_survives_when_twitch_lists_the_ended_campaign_without_progress()
    {
        var history = Open();
        var campaign = Make.Campaign("c1", "Game", ends: Make.Now.AddHours(1), drops:
        [
            Make.Drop("a", 60, claimed: true, campaignId: "c1", ends: Make.Now.AddHours(1)),
            Make.Drop("b", 120, current: 80, campaignId: "c1", ends: Make.Now.AddHours(1)),
        ]);
        history.Record([campaign]);

        _clock.Now = Make.Now.AddHours(2);
        history.Record([AsEnded(campaign)]);

        var ended = Assert.Single(history.Finished());
        Assert.True(ended.Drops[0].IsClaimed);
        Assert.Equal(80, ended.Drops[1].Minutes);
    }

    [Fact]
    public void An_ended_campaign_never_seen_running_is_kept_when_its_reward_was_awarded_in_its_time()
    {
        var history = Open();
        var starts = Make.Now.AddDays(-2);
        var ends = Make.Now.AddHours(-3);
        var claimed = AsEnded(Make.Campaign("golden", "Fortnite", starts: starts, ends: ends, drops:
            [Make.Drop("outfit", 120, campaignId: "golden", starts: starts, ends: ends)]));
        var missed = AsEnded(Make.Campaign("other", "Arkheron", starts: starts, ends: ends, drops:
            [Make.Drop("mask", 30, campaignId: "other", starts: starts, ends: ends)]));
        var awardedAt = Make.Now.AddHours(-10);

        Assert.True(history.Record([claimed, missed], [Award("outfit", awardedAt)]));

        var ended = Assert.Single(history.Finished());
        Assert.Equal("golden", ended.Id);
        Assert.True(ended.IsComplete);
        Assert.Equal(awardedAt, ended.Drops[0].ClaimedAt);
        Assert.Equal(120, ended.Drops[0].Minutes);

        var reward = Assert.Single(history.Rewards());
        Assert.Equal("Fortnite", reward.GameName);
        Assert.Equal("Campaign golden", reward.CampaignName);
    }

    [Fact]
    public void An_award_from_before_the_campaign_or_long_after_it_is_not_taken_as_a_claim()
    {
        var history = Open();
        var starts = Make.Now.AddDays(-2);
        var ends = Make.Now.AddDays(-1);
        Campaign Ended(string id, string drop) => AsEnded(Make.Campaign(id, "Game", starts: starts, ends: ends, drops:
            [Make.Drop(drop, 60, campaignId: id, starts: starts, ends: ends)]));

        history.Record(
            [Ended("early", "x"), Ended("late", "y"), Ended("grace", "z")],
            [
                Award("x", starts.AddHours(-1)),
                Award("y", ends + DropHistory.ClaimGrace + TimeSpan.FromMinutes(1)),
                Award("z", ends.AddHours(5)),
            ]);

        // Only the one claimed in the day after the end counts.
        var kept = Assert.Single(history.Finished());
        Assert.Equal("grace", kept.Id);
    }

    [Fact]
    public void A_late_award_belongs_to_the_campaign_that_was_running_then_not_to_the_one_that_ended()
    {
        var history = Open();
        var firstEnds = Make.Now.AddHours(-6);
        Benefit shared = new("weekly-reward", "Weekly chest", BenefitKind.DirectEntitlement, null);
        Drop Weekly(string id, string campaignId, DateTimeOffset starts, DateTimeOffset ends, int current = 0) => new()
        {
            Id = id,
            Name = "Weekly",
            CampaignId = campaignId,
            Benefits = [shared],
            StartsAt = starts,
            EndsAt = ends,
            RequiredMinutes = 60,
            CurrentMinutes = current,
        };

        var first = Make.Campaign("week1", "Game", starts: Make.Now.AddDays(-7), ends: firstEnds, status: CampaignStatus.Expired,
            drops: [Weekly("w1", "week1", Make.Now.AddDays(-7), firstEnds)]);
        var second = Make.Campaign("week2", "Game", starts: firstEnds, ends: Make.Now.AddDays(7),
            drops: [Weekly("w2", "week2", firstEnds, Make.Now.AddDays(7))]);

        history.Record([first, second], [new AwardedReward("weekly-reward", "Weekly chest", null, Make.Now.AddHours(-1), 1)]);

        Assert.DoesNotContain("week1", history.KnownIds());
        Assert.Contains("week2", history.KnownIds());
    }

    [Fact]
    public void A_reward_shared_by_several_drops_counts_as_many_times_as_it_was_awarded()
    {
        var history = Open();
        var starts = Make.Now.AddDays(-2);
        var ends = Make.Now.AddHours(-1);
        Benefit bundle = new("bundle", "Drop bundle", BenefitKind.DirectEntitlement, null);
        Drop Step(string id, int minutes) => new()
        {
            Id = id,
            Name = "Bundle",
            CampaignId = "steps",
            Benefits = [bundle],
            StartsAt = starts,
            EndsAt = ends,
            RequiredMinutes = minutes,
        };

        var campaign = Make.Campaign("steps", "Game", starts: starts, ends: ends, status: CampaignStatus.Expired,
            drops: [Step("s1", 90), Step("s2", 180), Step("s3", 270)]);

        history.Record([campaign], [new AwardedReward("bundle", "Drop bundle", null, Make.Now.AddHours(-5), 2)]);

        var ended = Assert.Single(history.Finished());
        Assert.Equal([true, true, false], ended.Drops.Select(static d => d.IsClaimed));
    }

    [Fact]
    public void A_claim_made_now_is_dated_and_live_minutes_are_followed()
    {
        var history = Open();
        var drop = Make.Drop("a", 60, current: 10, campaignId: "c1");
        var campaign = Make.Campaign("c1", "Game", drops: [drop]);
        history.Record([campaign]);

        drop.CurrentMinutes = 35;
        Assert.True(history.Touch(campaign));
        Assert.False(history.Touch(campaign));

        drop.CurrentMinutes = 60;
        drop.IsClaimed = true;
        _clock.Now = Make.Now.AddMinutes(30);
        history.MarkClaimed(campaign, drop);

        // The reward shows up at once, before Twitch is asked again.
        var reward = Assert.Single(history.Rewards());
        Assert.Equal("Reward a", reward.Reward.Name);
        Assert.Equal(Make.Now.AddMinutes(30), reward.Reward.AwardedAt);
        Assert.Equal("Game", reward.GameName);

        _clock.Now = Make.Now.AddDays(8);
        var ended = Assert.Single(history.Finished());
        Assert.True(ended.IsComplete);
        Assert.Equal(Make.Now.AddMinutes(30), ended.Drops[0].ClaimedAt);
    }

    [Fact]
    public void The_history_is_read_back_from_disk_and_old_campaigns_are_dropped_but_rewards_keep_their_source()
    {
        var ends = Make.Now.AddHours(1);
        var campaign = Make.Campaign("c1", "Diablo IV", ends: ends, drops:
            [Make.Drop("blade", 120, claimed: true, campaignId: "c1", ends: ends)]);
        var first = Open();
        first.SetAccount("user-1");
        first.Record([campaign], [Award("blade", Make.Now)]);

        _clock.Now = Make.Now.AddDays(3);
        var reopened = Open();
        Assert.False(reopened.SetAccount("user-1"));
        var ended = Assert.Single(reopened.Finished());
        Assert.Equal(Make.Now, ended.Drops[0].ClaimedAt);
        Assert.Equal("Diablo IV", Assert.Single(reopened.Rewards()).GameName);

        // Long after: the campaign is gone, the reward still says where it came from.
        _clock.Now = ends + DropHistory.Retention + TimeSpan.FromDays(1);
        Assert.True(reopened.Record([], [Award("blade", Make.Now)]));
        Assert.Empty(reopened.Finished());
        Assert.Equal("Campaign c1", Assert.Single(Open().Rewards()).CampaignName);
    }

    [Fact]
    public void The_history_of_another_account_is_discarded()
    {
        var first = Open();
        first.SetAccount("user-1");
        first.Record(
            [Make.Campaign("c1", "Game", ends: Make.Now.AddHours(-1), drops: [Make.Drop("a", 60, claimed: true, campaignId: "c1")])],
            [Award("a", Make.Now.AddHours(-2))]);
        Assert.NotEmpty(first.Finished());

        var second = Open();
        Assert.True(second.SetAccount("user-2"));
        Assert.Empty(second.Finished());
        Assert.Empty(second.Rewards());
        Assert.Empty(Open().Finished());
    }

    [Fact]
    public void An_answer_without_rewards_does_not_wipe_the_ones_already_known_and_a_damaged_file_starts_empty()
    {
        var history = Open();
        history.Record([], [Award("a", Make.Now.AddDays(-3)), Award("b", Make.Now.AddDays(-1))]);

        history.Record([], []);
        Assert.Equal(["Reward b", "Reward a"], history.Rewards().Select(static r => r.Reward.Name));

        File.WriteAllText(HistoryPath, "{ not json");
        Assert.Empty(Open().Rewards());
    }

    [Fact]
    public void Rewards_are_read_from_the_inventory_with_name_image_and_count()
    {
        using var document = JsonDocument.Parse(
            """
            {"currentUser":{"inventory":{"dropCampaignsInProgress":[],"gameEventDrops":[
              {"game":null,"id":"org_CUSTOM_ID_1","imageURL":"https://static-cdn.jtvnw.net/twitch-quests-assets/REWARD/a.png",
               "isConnected":true,"lastAwardedAt":"2026-12-07T05:57:14.291Z","name":"Golden Outfit","totalCount":1},
              {"id":"org_CUSTOM_ID_2","imageURL":"","lastAwardedAt":"2026-09-01T21:09:00Z","name":" Archive ","totalCount":3},
              {"id":"never-awarded","name":"Ghost","lastAwardedAt":null,"totalCount":0}
            ]}}}
            """);
        var data = document.RootElement.Deserialize(TwitchJsonContext.Default.InventoryData);

        var rewards = TwitchApi.MapRewards(data!.CurrentUser!.Inventory!.GameEventDrops!);

        Assert.Equal(2, rewards.Count);
        Assert.Equal(new AwardedReward(
            "org_CUSTOM_ID_1",
            "Golden Outfit",
            "https://static-cdn.jtvnw.net/twitch-quests-assets/REWARD/a.png",
            new DateTimeOffset(2026, 12, 7, 5, 57, 14, 291, TimeSpan.Zero),
            1), rewards[0]);
        Assert.Equal("Archive", rewards[1].Name);
        Assert.Null(rewards[1].ImageUrl);
        Assert.Equal(3, rewards[1].Count);
    }

    [Fact]
    public void An_expired_campaign_is_built_from_the_list_and_its_details_without_progress()
    {
        using var listed = JsonDocument.Parse(
            """
            {"id":"camp-1","name":"Golden Community Day","status":"EXPIRED","startAt":"2026-12-05T14:00:00Z","endAt":"2026-12-07T13:59:59.999Z",
             "game":{"id":"33214","displayName":"Fortnite","boxArtURL":"https://static-cdn.jtvnw.net/ttv-boxart/33214-120x160.jpg"},
             "self":{"isAccountConnected":true}}
            """);
        using var details = JsonDocument.Parse(
            """
            {"user":{"dropCampaign":{"id":"camp-1","name":"Golden Community Day","status":"EXPIRED",
             "startAt":"2026-12-05T14:00:00Z","endAt":"2026-12-07T13:59:59.999Z",
             "game":{"id":"33214","displayName":"Fortnite"},
             "timeBasedDrops":[{"id":"drop-1","name":"Golden Jonesy","startAt":"2026-12-05T14:00:00Z","endAt":"2026-12-07T13:59:59.999Z",
               "requiredMinutesWatched":120,"benefitEdges":[{"benefit":{"id":"org_CUSTOM_ID_1","name":"Golden Jonesy Outfit",
               "imageAssetURL":"https://static-cdn.jtvnw.net/twitch-quests-assets/REWARD/a.png"}}],"self":null}]}}}
            """);
        var list = new List<CampaignDto> { listed.RootElement.Deserialize(TwitchJsonContext.Default.CampaignDto)! };
        var byId = new Dictionary<string, CampaignDto>
        {
            ["camp-1"] = details.RootElement.Deserialize(TwitchJsonContext.Default.CampaignDetailsData)!.User!.DropCampaign!,
        };

        var campaign = Assert.Single(CampaignMapper.Build(null, list, byId));

        Assert.Equal(CampaignStatus.Expired, campaign.Status);
        var drop = Assert.Single(campaign.Drops);
        Assert.False(drop.IsClaimed);
        Assert.Equal(0, drop.CurrentMinutes);
        Assert.Equal("org_CUSTOM_ID_1", Assert.Single(drop.Benefits).Id);

        // With the reward Twitch lists for it, the history shows it as claimed.
        var clock = new MovableClock(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero));
        var history = new DropHistory(clock: clock);
        var awardedAt = new DateTimeOffset(2026, 12, 7, 5, 57, 14, TimeSpan.Zero);
        history.Record([campaign], [new AwardedReward("org_CUSTOM_ID_1", "Golden Jonesy Outfit", null, awardedAt, 1)]);

        var ended = Assert.Single(history.Finished());
        Assert.True(ended.IsComplete);
        Assert.Equal(awardedAt, ended.Drops[0].ClaimedAt);
        Assert.Equal("https://static-cdn.jtvnw.net/ttv-boxart/33214-72x96.jpg", ended.BoxArt(72, 96));
    }
}
