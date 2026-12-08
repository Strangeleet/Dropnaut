using System.Text;
using System.Text.Json;
using Dropnaut.Core.Model;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

public class ResponseParsingTests
{
    private static List<Campaign> BuildCampaigns(InventoryBodyDto? inventoryOverride = null, bool useInventory = true)
    {
        var inventory = Fixture.Data("inventory.json", TwitchJsonContext.Default.InventoryData).CurrentUser!.Inventory;
        var dashboard = Fixture.Data("dashboard.json", TwitchJsonContext.Default.DashboardData);
        var details = Fixture.Batch("details.json", TwitchJsonContext.Default.CampaignDetailsData)
            .Select(d => d!.User!.DropCampaign!)
            .ToDictionary(c => c.Id!, StringComparer.Ordinal);
        return CampaignMapper.Build(
            useInventory ? inventoryOverride ?? inventory : null,
            dashboard.CurrentUser!.DropCampaigns!,
            details);
    }

    [Fact]
    public void Dashboard_lists_every_campaign_with_its_status()
    {
        var dashboard = Fixture.Data("dashboard.json", TwitchJsonContext.Default.DashboardData);
        var campaigns = dashboard.CurrentUser!.DropCampaigns!;
        Assert.Equal(9, campaigns.Count);
        Assert.Equal(7, campaigns.Count(c => c.Status == "ACTIVE"));
        Assert.Equal(2, campaigns.Count(c => c.Status == "EXPIRED"));
        Assert.All(campaigns, c => Assert.False(string.IsNullOrEmpty(c.Game?.DisplayName)));
        Assert.Equal(3, campaigns.Count(c => c.Self?.IsAccountConnected == true));
    }

    [Fact]
    public void A_badge_campaign_whose_link_is_the_front_page_of_Twitch_has_nothing_to_link()
    {
        // Twitch fills the link address of such campaigns with "https://www.twitch.tv/".
        var badge = Assert.Single(BuildCampaigns(), c => c.Name == "Fast53");

        Assert.False(badge.IsLinked);
        Assert.True(badge.HasBadgeOrEmote);
        Assert.Null(badge.LinkUrl);
        Assert.True(badge.NeedsNoLink);
    }

    private static Campaign Listed(string id, string? detailsUrl) =>
        Assert.Single(CampaignMapper.Build(
            null,
            [
                new CampaignDto
                {
                    Id = id,
                    Name = "Campaign",
                    Status = "ACTIVE",
                    StartAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
                    EndAt = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero),
                    DetailsURL = detailsUrl,
                    Game = new GameDto { Id = "1", DisplayName = "Game" },
                },
            ],
            new Dictionary<string, CampaignDto>()));

    [Theory]
    [InlineData("https://www.twitch.tv/drops/campaigns")]
    [InlineData("https://www.twitch.tv/drops/campaigns/")]
    [InlineData("https://twitch.tv/drops/campaigns")]
    [InlineData("https://www.twitch.tv/")]
    [InlineData("https://www.twitch.tv")]
    public void A_campaign_whose_details_are_a_general_page_of_Twitch_opens_on_its_own_entry(string given)
    {
        // Twitch's own pages link to a campaign this way, with the campaign's id as "dropID".
        Assert.Equal("https://www.twitch.tv/drops/campaigns?dropID=abc-123", Listed("abc-123", given).DetailsUrl);
    }

    [Theory]
    [InlineData("https://www.fortnite.com/news/some-event")]
    [InlineData("https://help.twitch.tv/s/article/twitch-chat-badges-guide")]
    [InlineData("https://www.twitch.tv/somechannel")]
    public void A_campaign_with_a_details_page_of_its_own_keeps_it(string given)
    {
        Assert.Equal(given, Listed("abc-123", given).DetailsUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_campaign_without_a_details_page_has_none(string? given)
    {
        Assert.Null(Listed("abc-123", given).DetailsUrl);
    }

    [Theory]
    [InlineData("https://www.twitch.tv/drops/campaigns", true)]
    [InlineData("https://www.twitch.tv/drops/campaigns?dropID=abc-123", true)]
    [InlineData("https://www.twitch.tv/drops/inventory", false)]
    [InlineData("https://example.com/drops/campaigns", false)]
    [InlineData("https://www.twitch.tv.example.com/drops/campaigns", false)]
    [InlineData("not an address", false)]
    [InlineData(null, false)]
    public void Twitch_s_list_of_campaigns_is_told_apart_from_other_pages(string? address, bool expected)
    {
        Assert.Equal(expected, TwitchPages.IsCampaignList(address));
    }

    [Fact]
    public void Campaigns_merge_dashboard_details_and_inventory()
    {
        var campaigns = BuildCampaigns();
        Assert.Equal(9, campaigns.Count);

        var fortnite = Assert.Single(campaigns, c => c.Name == "Golden Community Day");
        Assert.Equal("Fortnite", fortnite.Game.Name);
        Assert.Equal("33214", fortnite.Game.Id);
        Assert.Equal("fortnite", fortnite.Game.Slug);
        Assert.Equal(CampaignStatus.Active, fortnite.Status);
        Assert.True(fortnite.IsLinked);
        Assert.False(fortnite.IsRestricted);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 14, 0, 0, TimeSpan.Zero), fortnite.StartsAt);
        Assert.Equal("https://www.fortnite.com/twitch-drops", fortnite.LinkUrl);
        Assert.False(fortnite.NeedsNoLink);

        var drop = Assert.Single(fortnite.Drops);
        Assert.Equal("Golden Jonesy Outfit", drop.Name);
        Assert.Equal(fortnite.Id, drop.CampaignId);
        Assert.Equal(120, drop.RequiredMinutes);
        Assert.Equal(3, drop.CurrentMinutes);
        Assert.False(drop.IsClaimed);
        Assert.Null(drop.ClaimId);
        Assert.Equal(BenefitKind.DirectEntitlement, Assert.Single(drop.Benefits).Kind);
        Assert.StartsWith("https://", drop.ImageUrl);
    }

    [Fact]
    public void Box_art_url_is_normalised_and_resizable()
    {
        var fortnite = BuildCampaigns().Single(c => c.Name == "Golden Community Day");
        Assert.NotNull(fortnite.Game.BoxArtBaseUrl);
        Assert.DoesNotContain("285x380", fortnite.Game.BoxArtBaseUrl);
        Assert.EndsWith("33214-144x192.jpg", fortnite.Game.BoxArt(144, 192));
    }

    [Fact]
    public void Drops_are_ordered_by_required_minutes()
    {
        var legends = BuildCampaigns().Single(c => c.Name == "DRAGON BALL LEGEND: Vol.1");
        Assert.Equal(7, legends.Drops.Count);
        Assert.Equal([15, 30, 45, 60, 90, 120, 180], legends.Drops.Select(d => d.RequiredMinutes));
        Assert.All(legends.Drops, d => Assert.Equal(0, d.CurrentMinutes));
        Assert.False(legends.IsLinked);
    }

    [Fact]
    public void Badge_campaigns_are_recognised()
    {
        var badge = BuildCampaigns().Single(c => c.Name == "Fast53");
        Assert.True(badge.HasBadgeOrEmote);
        Assert.Equal(600, Assert.Single(badge.Drops).RequiredMinutes);
        Assert.False(BuildCampaigns().Single(c => c.Name == "Golden Community Day").HasBadgeOrEmote);
    }

    [Fact]
    public void Campaign_without_details_keeps_dashboard_data_and_has_no_drops()
    {
        var plain = BuildCampaigns().Single(c => c.Name == "V4.7 Honkai: Star Rail");
        Assert.True(plain.IsLinked);
        Assert.Empty(plain.Drops);
        Assert.Equal(CampaignStatus.Active, plain.Status);
    }

    [Fact]
    public void Without_inventory_progress_is_zero_and_nothing_is_claimed()
    {
        var fortnite = BuildCampaigns(useInventory: false).Single(c => c.Name == "Golden Community Day");
        var drop = Assert.Single(fortnite.Drops);
        Assert.Equal(0, drop.CurrentMinutes);
        Assert.False(drop.IsClaimed);
    }

    [Fact]
    public void Drop_is_inferred_claimed_when_its_reward_was_awarded_during_the_drop()
    {
        var details = Fixture.Batch("details.json", TwitchJsonContext.Default.CampaignDetailsData)
            .Select(d => d!.User!.DropCampaign!)
            .ToDictionary(c => c.Id!, StringComparer.Ordinal);
        var naraka = details.Values.Single(c => c.Name == "JS2 Weekly 11.30");
        var benefitId = naraka.TimeBasedDrops![0].BenefitEdges![0].Benefit!.Id!;
        var during = naraka.TimeBasedDrops[0].StartAt!.Value.AddHours(2);

        InventoryBodyDto Inventory(DateTimeOffset awardedAt) => new()
        {
            DropCampaignsInProgress = [],
            GameEventDrops = [new GameEventDropDto { Id = benefitId, LastAwardedAt = awardedAt }],
        };

        var claimed = BuildCampaigns(Inventory(during)).Single(c => c.Name == "JS2 Weekly 11.30").Drops[0];
        Assert.True(claimed.IsClaimed);
        Assert.Equal(claimed.RequiredMinutes, claimed.CurrentMinutes);

        // Awarded before this drop started: it belongs to an earlier campaign and does not count.
        var earlier = BuildCampaigns(Inventory(during.AddMonths(-2))).Single(c => c.Name == "JS2 Weekly 11.30").Drops[0];
        Assert.False(earlier.IsClaimed);
    }

    [Fact]
    public void Directory_maps_live_streams()
    {
        var streams = TwitchApi.MapDirectory(Fixture.Data("directory.json", TwitchJsonContext.Default.DirectoryData));
        Assert.Equal(6, streams.Count);
        var first = streams[0];
        Assert.Equal("typicalgamer", first.Channel.Login);
        Assert.Equal("7154733", first.ChannelId);
        Assert.Equal("TypicalGamer", first.Channel.Name);
        Assert.Equal(18970, first.Viewers);
        Assert.Equal("33214", first.GameId);
        Assert.All(streams, s => Assert.False(string.IsNullOrEmpty(s.BroadcastId)));
    }

    [Fact]
    public void Directory_gives_the_game_and_its_box_art()
    {
        var game = TwitchApi.MapDirectoryGame(Fixture.Data("directory.json", TwitchJsonContext.Default.DirectoryData), "fortnite");
        Assert.NotNull(game);
        Assert.Equal("33214", game.Id);
        Assert.Equal("Fortnite", game.Name);
        Assert.Equal("fortnite", game.Slug);
        Assert.Equal("https://static-cdn.jtvnw.net/ttv-boxart/33214-144x192.jpg", game.BoxArt(144, 192));
    }

    [Fact]
    public void Directory_builds_the_box_art_address_when_nobody_is_live()
    {
        var data = new DirectoryData { Game = new DirectoryGameDto { Id = "516575", DisplayName = "VALORANT" } };
        var game = TwitchApi.MapDirectoryGame(data, "valorant");
        Assert.NotNull(game);
        Assert.Equal("VALORANT", game.Name);
        Assert.Equal("https://static-cdn.jtvnw.net/ttv-boxart/516575-144x192.jpg", game.BoxArt(144, 192));
        Assert.Null(TwitchApi.MapDirectoryGame(new DirectoryData(), "nothing"));
        Assert.Null(TwitchApi.MapDirectoryGame(null, "nothing"));
    }

    [Fact]
    public void A_game_looked_up_by_name_brings_its_own_address_and_box_art()
    {
        using var document = JsonDocument.Parse(
            """
            {"data":{"game":{"id":"1901865180","name":"NTE: Neverness to Everness","displayName":"NTE: Neverness to Everness",
            "slug":"neverness-to-everness","boxArtURL":"https://static-cdn.jtvnw.net/ttv-boxart/1901865180_IGDB-285x380.jpg"}}}
            """);
        var data = document.RootElement.GetProperty("data").Deserialize(TwitchJsonContext.Default.DirectoryData);

        var game = TwitchApi.MapDirectoryGame(data, Game.MakeSlug("NTE: Neverness to Everness"));
        Assert.NotNull(game);
        Assert.Equal("1901865180", game.Id);
        Assert.Equal("neverness-to-everness", game.Slug);
        Assert.Equal("https://static-cdn.jtvnw.net/ttv-boxart/1901865180_IGDB-72x96.jpg", game.BoxArt(72, 96));

        using var missing = JsonDocument.Parse("""{"data":{"game":null}}""");
        Assert.Null(TwitchApi.MapDirectoryGame(missing.RootElement.GetProperty("data").Deserialize(TwitchJsonContext.Default.DirectoryData), "nothing"));
    }

    [Fact]
    public void A_lookup_by_name_is_sent_as_query_text_with_the_name_as_a_variable()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            GqlOperations.GameByName("Pokémon GO").WriteTo(writer);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var root = document.RootElement;
        Assert.Equal("GameByName", root.GetProperty("operationName").GetString());
        Assert.Contains("game(name: $name)", root.GetProperty("query").GetString(), StringComparison.Ordinal);
        Assert.Equal("Pokémon GO", root.GetProperty("variables").GetProperty("name").GetString());
        Assert.False(root.TryGetProperty("extensions", out _));
    }

    [Fact]
    public void Stream_info_distinguishes_live_offline_and_missing_channels()
    {
        var batch = Fixture.Batch("streaminfo.json", TwitchJsonContext.Default.StreamInfoData);
        Assert.Equal(3, batch.Count);

        var live = TwitchApi.MapStream(batch[0]);
        Assert.NotNull(live);
        Assert.Equal("typicalgamer", live.Channel.Login);
        Assert.Equal("33214", live.GameId);
        Assert.True(live.Viewers > 0);

        Assert.Null(TwitchApi.MapStream(batch[1]));
        Assert.Null(TwitchApi.MapStream(batch[2]));
        Assert.Null(TwitchApi.MapStream(null));
    }

    [Fact]
    public void Available_drops_lists_campaign_ids_of_the_channel()
    {
        var ids = TwitchApi.MapAvailable(Fixture.Data("availabledrops.json", TwitchJsonContext.Default.AvailableDropsData));
        Assert.NotNull(ids);
        Assert.Contains("25190902-6dea-486d-831b-d39cfb8d0fd1", ids);

        // Without channel data nothing can be asserted: null, not "empty list".
        Assert.Null(TwitchApi.MapAvailable(new AvailableDropsData()));
        Assert.Empty(TwitchApi.MapAvailable(new AvailableDropsData { Channel = new AvailableChannelDto { Id = "1" } })!);
    }

    [Fact]
    public void Current_drop_session_reports_real_minutes()
    {
        var session = TwitchApi.MapSession(Fixture.Data("currentdrop.json", TwitchJsonContext.Default.CurrentDropData));
        Assert.NotNull(session);
        Assert.Equal("81b95aa7-edcf-11f1-a31f-0a58a9feac02", session.DropId);
        Assert.Equal(6, session.CurrentMinutes);
        Assert.Equal(120, session.RequiredMinutes);
        Assert.Equal("7154733", session.ChannelId);

        Assert.Null(TwitchApi.MapSession(new CurrentDropData { CurrentUser = new CurrentDropUserDto() }));
    }

    [Theory]
    [InlineData("ELIGIBLE_FOR_ALL", ClaimResult.Claimed)]
    [InlineData("DROP_INSTANCE_ALREADY_CLAIMED", ClaimResult.AlreadyClaimed)]
    [InlineData("SOMETHING_ELSE", ClaimResult.Failed)]
    [InlineData(null, ClaimResult.Failed)]
    public void Claim_status_is_mapped(string? status, ClaimResult expected)
    {
        var data = new ClaimData { ClaimDropRewards = status is null ? null : new ClaimRewardsDto { Status = status } };
        Assert.Equal(expected, TwitchApi.MapClaim(data));
    }

    [Fact]
    public void Numbers_sent_as_text_are_accepted()
    {
        const string json = """{"currentUser":{"dropCurrentSession":{"dropID":"x","currentMinutesWatched":"7","requiredMinutesWatched":"30"}}}""";
        var session = TwitchApi.MapSession(JsonSerializer.Deserialize(json, TwitchJsonContext.Default.CurrentDropData));
        Assert.Equal(7, session!.CurrentMinutes);
        Assert.Equal(30, session.RequiredMinutes);
    }

    // ───────────── GQL response classification ─────────────

    private static GqlVerdictKind Inspect(string json, bool batch = false)
    {
        using var document = JsonDocument.Parse(json);
        return GqlClient.Inspect(document.RootElement, batch).Kind;
    }

    [Theory]
    [InlineData("""{"data":{"currentUser":{"id":"1"}}}""", GqlVerdictKind.Ok)]
    [InlineData("""{"data":{"user":null}}""", GqlVerdictKind.Ok)]
    [InlineData("""{"data":{},"extensions":{"durationMilliseconds":5}}""", GqlVerdictKind.Retry)]
    [InlineData("""{"extensions":{}}""", GqlVerdictKind.Retry)]
    [InlineData("""{"errors":[{"message":"service timeout"}],"data":{"a":null}}""", GqlVerdictKind.Retry)]
    [InlineData("""{"errors":[{"message":"service unavailable"}]}""", GqlVerdictKind.Retry)]
    [InlineData("""{"errors":[{"message":"PersistedQueryNotFound"}]}""", GqlVerdictKind.RetryOnce)]
    [InlineData("""{"errors":[{"message":"service error"}],"data":{"a":1}}""", GqlVerdictKind.RetryOnce)]
    [InlineData("""{"errors":[{"message":"server error"}],"data":{"a":1}}""", GqlVerdictKind.Ok)]
    [InlineData("""{"errors":[{"message":"failed integrity check"}],"data":{"a":1}}""", GqlVerdictKind.Fatal)]
    [InlineData("""{"error":"Unauthorized","status":401,"message":"The \"Authorization\" token is invalid."}""", GqlVerdictKind.Unauthorized)]
    [InlineData("""{"error":"Bad Request","status":400,"message":"nope"}""", GqlVerdictKind.Fatal)]
    public void Single_responses_are_classified(string json, GqlVerdictKind expected) =>
        Assert.Equal(expected, Inspect(json));

    [Fact]
    public void Batch_fails_as_a_whole_when_any_item_fails()
    {
        Assert.Equal(GqlVerdictKind.Ok, Inspect("""[{"data":{"a":1}},{"data":{"b":null}}]""", batch: true));
        Assert.Equal(GqlVerdictKind.Retry, Inspect("""[{"data":{"a":1}},{"errors":[{"message":"service timeout"}]}]""", batch: true));
        Assert.Equal(GqlVerdictKind.Unauthorized, Inspect("""{"error":"Unauthorized","status":401,"message":"x"}""", batch: true));
        Assert.Equal(GqlVerdictKind.Retry, Inspect("\"texto\"", batch: true));
    }

    [Fact]
    public void Operations_serialise_as_persisted_queries()
    {
        var single = Encoding.UTF8.GetString(GqlClient.Serialize([GqlOperations.Inventory()], batch: false));
        using (var document = JsonDocument.Parse(single))
        {
            var root = document.RootElement;
            Assert.Equal("Inventory", root.GetProperty("operationName").GetString());
            var query = root.GetProperty("extensions").GetProperty("persistedQuery");
            Assert.Equal(1, query.GetProperty("version").GetInt32());
            Assert.Equal(64, query.GetProperty("sha256Hash").GetString()!.Length);
            Assert.False(root.GetProperty("variables").GetProperty("fetchRewardCampaigns").GetBoolean());
        }

        var batch = Encoding.UTF8.GetString(GqlClient.Serialize(
            [GqlOperations.CampaignDetails("42", "abc"), GqlOperations.StreamInfo("somechannel")], batch: true));
        using (var document = JsonDocument.Parse(batch))
        {
            Assert.Equal(2, document.RootElement.GetArrayLength());
            var variables = document.RootElement[0].GetProperty("variables");
            Assert.Equal("42", variables.GetProperty("channelLogin").GetString());
            Assert.Equal("abc", variables.GetProperty("dropID").GetString());
            Assert.Equal("somechannel", document.RootElement[1].GetProperty("variables").GetProperty("channel").GetString());
        }
    }

    [Fact]
    public void Token_is_only_attached_to_twitch_hosts_over_https()
    {
        using var allowed = new HttpRequestMessage(HttpMethod.Post, "https://gql.twitch.tv/gql");
        TwitchHttp.Authorize(allowed, "abc");
        Assert.Equal("OAuth", allowed.Headers.Authorization!.Scheme);

        using var foreign = new HttpRequestMessage(HttpMethod.Get, "https://example.com/");
        Assert.Throws<InvalidOperationException>(() => TwitchHttp.Authorize(foreign, "abc"));
        Assert.Null(foreign.Headers.Authorization);

        using var lookalike = new HttpRequestMessage(HttpMethod.Get, "https://gql.twitch.tv.example.com/");
        Assert.Throws<InvalidOperationException>(() => TwitchHttp.Authorize(lookalike, "abc"));

        using var insecure = new HttpRequestMessage(HttpMethod.Get, "http://gql.twitch.tv/gql");
        Assert.Throws<InvalidOperationException>(() => TwitchHttp.Authorize(insecure, "abc"));
    }
}
