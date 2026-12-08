using Dropnaut.Core.Config;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Engine;
using Dropnaut.Core.Model;

namespace Dropnaut.Tests;

public class CampaignRulesTests
{
    private static readonly DateTimeOffset Now = Make.Now;

    [Fact]
    public void Only_a_badge_or_emote_campaign_without_a_link_page_has_nothing_to_link()
    {
        Drop[] badge = [Make.Drop("b", 60, kind: BenefitKind.Badge)];
        Drop[] item = [Make.Drop("i", 60)];

        Assert.True(Make.Campaign("a", "Juego", linked: false, drops: badge).NeedsNoLink);
        Assert.False(Make.Campaign("b", "Juego", linked: false, drops: badge, linkUrl: "https://game.example/link").NeedsNoLink);
        Assert.False(Make.Campaign("c", "Juego", linked: false, drops: item).NeedsNoLink);
        Assert.False(Make.Campaign("d", "Juego", linked: true, drops: badge).NeedsNoLink);
    }

    [Fact]
    public void Campaign_window_decides_active_upcoming_and_expired()
    {
        var active = Make.Campaign("a", "Juego");
        var upcoming = Make.Campaign("b", "Juego", starts: Now.AddHours(1));
        var ended = Make.Campaign("c", "Juego", ends: Now.AddMinutes(-1));
        var flagged = Make.Campaign("d", "Juego", status: CampaignStatus.Expired);

        Assert.True(CampaignRules.IsActive(active, Now));
        Assert.False(CampaignRules.IsUpcoming(active, Now));
        Assert.True(CampaignRules.IsUpcoming(upcoming, Now));
        Assert.False(CampaignRules.IsActive(upcoming, Now));
        Assert.True(CampaignRules.IsExpired(ended, Now));
        Assert.False(CampaignRules.IsActive(ended, Now));
        Assert.True(CampaignRules.IsExpired(flagged, Now));
        Assert.False(CampaignRules.IsActive(flagged, Now));
    }

    [Fact]
    public void Unlinked_campaigns_cannot_be_earned_unless_they_give_badges_or_emotes()
    {
        var unlinked = Make.Campaign("a", "Juego", linked: false);
        var badge = Make.Campaign("b", "Juego", linked: false, drops: [Make.Drop("x", 60, kind: BenefitKind.Badge)]);

        Assert.False(CampaignRules.CanEarn(unlinked, Now, Make.Preferences()));
        Assert.True(CampaignRules.CanEarn(badge, Now, Make.Preferences(badges: true)));
        Assert.False(CampaignRules.CanEarn(badge, Now, Make.Preferences(badges: false)));
    }

    [Fact]
    public void Finished_campaign_has_nothing_to_earn()
    {
        var done = Make.Campaign("a", "Juego", drops: [Make.Drop("x", 60, claimed: true), Make.Drop("y", 120, claimed: true)]);
        Assert.False(CampaignRules.CanEarn(done, Now, Make.Preferences()));
        Assert.Null(CampaignRules.ActiveDrop(done, Now));
        Assert.Equal(0, CampaignRules.RemainingMinutes(done, Now));
    }

    [Fact]
    public void Drop_waiting_to_be_claimed_does_not_need_more_watching()
    {
        var campaign = Make.Campaign("a", "Juego", drops: [Make.Drop("x", 60, current: 60)]);
        Assert.False(CampaignRules.CanEarn(campaign, Now, Make.Preferences()));
        Assert.True(CampaignRules.IsClaimable(campaign, campaign.Drops[0], Now));
    }

    [Fact]
    public void Active_drop_is_the_one_that_completes_first()
    {
        var campaign = Make.Campaign("a", "Juego", drops:
        [
            Make.Drop("corto", 30, current: 10),
            Make.Drop("largo", 120, current: 10),
            Make.Drop("hecho", 15, claimed: true),
        ]);
        Assert.Equal("corto", CampaignRules.ActiveDrop(campaign, Now)!.Id);
        Assert.Equal(110, CampaignRules.RemainingMinutes(campaign, Now));
    }

    [Fact]
    public void Drops_with_unclaimed_preconditions_wait_their_turn()
    {
        var first = Make.Drop("uno", 30, current: 5);
        var second = Make.Drop("dos", 20, preconditions: ["uno"]);
        var campaign = Make.Campaign("a", "Juego", drops: [first, second]);

        Assert.False(CampaignRules.NeedsWatching(campaign, second, Now));
        Assert.Equal("uno", CampaignRules.ActiveDrop(campaign, Now)!.Id);
        Assert.Equal(45, CampaignRules.TotalRemainingMinutes(campaign, second));

        first.IsClaimed = true;
        Assert.True(CampaignRules.NeedsWatching(campaign, second, Now));
        Assert.Equal("dos", CampaignRules.ActiveDrop(campaign, Now)!.Id);
    }

    [Fact]
    public void Drop_that_cannot_finish_before_it_ends_is_skipped()
    {
        var tooLate = Make.Drop("tarde", 120, current: 10, ends: Now.AddMinutes(60));
        var fits = Make.Drop("cabe", 120, current: 70, ends: Now.AddMinutes(60));
        Assert.False(CampaignRules.IsReachable(Make.Campaign("a", "Juego", drops: [tooLate]), tooLate, Now));
        Assert.True(CampaignRules.IsReachable(Make.Campaign("b", "Juego", drops: [fits]), fits, Now));
        Assert.False(CampaignRules.CanEarn(Make.Campaign("c", "Juego", drops: [tooLate]), Now, Make.Preferences()));
    }

    [Fact]
    public void Drop_outside_its_own_window_does_not_advance()
    {
        var later = Make.Drop("luego", 30, starts: Now.AddHours(2));
        var campaign = Make.Campaign("a", "Juego", drops: [later]);
        Assert.False(CampaignRules.CanEarn(campaign, Now, Make.Preferences()));
        Assert.True(CampaignRules.CanEarn(campaign, Now.AddHours(3), Make.Preferences()));
    }

    [Fact]
    public void Drop_without_rewards_only_matters_if_it_unlocks_another()
    {
        var empty = Make.Drop("vacio", 30, withBenefit: false);
        Assert.False(CampaignRules.CanEarn(Make.Campaign("a", "Juego", drops: [empty]), Now, Make.Preferences()));

        var gate = Make.Drop("puerta", 30, withBenefit: false);
        var prize = Make.Drop("premio", 30, preconditions: ["puerta"]);
        Assert.True(CampaignRules.CanEarn(Make.Campaign("b", "Juego", drops: [gate, prize]), Now, Make.Preferences()));
    }

    [Fact]
    public void Campaign_is_earned_only_on_allowed_channels_playing_its_game()
    {
        var open = Make.Campaign("a", "Fortnite");
        var restricted = Make.Campaign("b", "Fortnite", allowed: [Make.Channel("1"), Make.Channel("2")]);

        Assert.True(CampaignRules.CanEarnOn(open, Make.Stream("9", "Fortnite")));
        Assert.False(CampaignRules.CanEarnOn(open, Make.Stream("9", "Otro")));
        Assert.True(CampaignRules.CanEarnOn(restricted, Make.Stream("2", "Fortnite")));
        Assert.False(CampaignRules.CanEarnOn(restricted, Make.Stream("9", "Fortnite")));
        Assert.True(restricted.IsRestricted);
        Assert.False(open.IsRestricted);
    }

    [Fact]
    public void Special_categories_are_earned_whatever_the_stream_plays()
    {
        var special = Make.Campaign("a", "Especial", gameId: "509663", allowed: [Make.Channel("1")]);
        Assert.True(CampaignRules.CanEarnOn(special, Make.Stream("1", "Cualquier Juego")));
        Assert.False(CampaignRules.CanEarnOn(special, Make.Stream("2", "Cualquier Juego")));
    }

    [Fact]
    public void Claim_stays_possible_for_a_day_after_the_campaign_ends()
    {
        var campaign = Make.Campaign("a", "Juego", ends: Now.AddHours(-2), drops: [Make.Drop("x", 60, current: 60, ends: Now.AddHours(-2))]);
        var drop = campaign.Drops[0];
        Assert.True(CampaignRules.IsClaimable(campaign, drop, Now));
        Assert.False(CampaignRules.IsClaimable(campaign, drop, Now.AddHours(23)));

        drop.IsClaimed = true;
        Assert.False(CampaignRules.IsClaimable(campaign, drop, Now));
    }

    [Fact]
    public void Claim_id_from_twitch_makes_a_drop_claimable_even_if_minutes_lag_behind()
    {
        var campaign = Make.Campaign("a", "Juego", drops: [Make.Drop("x", 60, current: 58, claimId: "id")]);
        Assert.True(CampaignRules.IsClaimable(campaign, campaign.Drops[0], Now));
    }

    [Fact]
    public void Next_boundary_is_the_nearest_start_or_end_of_something_eligible()
    {
        var campaigns = new[]
        {
            Make.Campaign("a", "Juego", ends: Now.AddHours(5)),
            Make.Campaign("b", "Juego", starts: Now.AddHours(2), ends: Now.AddDays(3), drops: [Make.Drop("x", 30, starts: Now.AddHours(2))]),
            Make.Campaign("c", "Juego", linked: false, starts: Now.AddMinutes(10)),
            Make.Campaign("d", "Excluido", starts: Now.AddMinutes(20)),
        };
        var boundary = CampaignRules.NextBoundary(campaigns, Now, Make.Preferences(exclude: ["excluido"]));
        Assert.Equal(Now.AddHours(2), boundary);
        Assert.Null(CampaignRules.NextBoundary([], Now, Make.Preferences()));
    }

    [Fact]
    public void Availability_is_tighter_when_less_slack_remains()
    {
        var tight = Make.Campaign("a", "Juego", ends: Now.AddMinutes(120), drops: [Make.Drop("x", 100, ends: Now.AddMinutes(120))]);
        var loose = Make.Campaign("b", "Juego", ends: Now.AddMinutes(1000), drops: [Make.Drop("y", 100, ends: Now.AddMinutes(1000))]);
        Assert.True(CampaignRules.Availability(tight, Now) < CampaignRules.Availability(loose, Now));
        Assert.Equal(1.2, CampaignRules.Availability(tight, Now), 3);
    }
}

public class CampaignPlannerTests
{
    private static readonly DateTimeOffset Now = Make.Now;

    private static string[] Ids(IEnumerable<Campaign> plan) => [.. plan.Select(c => c.Id)];

    [Fact]
    public void Priority_list_order_wins_over_everything_else()
    {
        var campaigns = new[]
        {
            Make.Campaign("pal", "Palworld", ends: Now.AddHours(2)),
            Make.Campaign("fort", "Fortnite", ends: Now.AddDays(5)),
            Make.Campaign("lol", "League of Legends", ends: Now.AddDays(1)),
        };
        var plan = CampaignPlanner.Plan(campaigns, Make.Preferences(["Fortnite", "League of Legends", "Palworld"], mode: PriorityMode.PriorityOnly), Now);
        Assert.Equal(["fort", "lol", "pal"], Ids(plan));
    }

    [Fact]
    public void Priority_only_mode_ignores_games_outside_the_list()
    {
        var campaigns = new[] { Make.Campaign("fort", "Fortnite"), Make.Campaign("otro", "Otro Juego") };
        Assert.Equal(["fort"], Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(["Fortnite"], mode: PriorityMode.PriorityOnly), Now)));
        Assert.Empty(CampaignPlanner.Plan(campaigns, Make.Preferences(mode: PriorityMode.PriorityOnly), Now));
    }

    [Fact]
    public void Other_modes_watch_unlisted_games_after_the_list()
    {
        var campaigns = new[]
        {
            Make.Campaign("otro-pronto", "Otro Juego", ends: Now.AddHours(3)),
            Make.Campaign("otro-tarde", "Tercer Juego", ends: Now.AddDays(4)),
            Make.Campaign("fort", "Fortnite", ends: Now.AddDays(6)),
        };
        var plan = CampaignPlanner.Plan(campaigns, Make.Preferences(["Fortnite"], mode: PriorityMode.EndingSoonest), Now);
        Assert.Equal(["fort", "otro-pronto", "otro-tarde"], Ids(plan));
    }

    [Fact]
    public void Same_game_campaigns_go_by_end_date()
    {
        var campaigns = new[]
        {
            Make.Campaign("tarde", "Fortnite", ends: Now.AddDays(6)),
            Make.Campaign("pronto", "Fortnite", ends: Now.AddDays(1)),
        };
        Assert.Equal(["pronto", "tarde"], Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(["Fortnite"]), Now)));
    }

    [Fact]
    public void Low_availability_mode_puts_the_tightest_campaign_first()
    {
        var campaigns = new[]
        {
            Make.Campaign("holgada", "A", ends: Now.AddMinutes(600), drops: [Make.Drop("x", 60, ends: Now.AddMinutes(600))]),
            Make.Campaign("justa", "B", ends: Now.AddMinutes(900), drops: [Make.Drop("y", 600, ends: Now.AddMinutes(900))]),
        };
        Assert.Equal(["justa", "holgada"], Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(mode: PriorityMode.LowAvailabilityFirst), Now)));
        Assert.Equal(["holgada", "justa"], Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(mode: PriorityMode.EndingSoonest), Now)));
    }

    [Fact]
    public void Excluded_games_are_never_planned_even_if_prioritised()
    {
        var campaigns = new[] { Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld") };
        var plan = CampaignPlanner.Plan(campaigns, Make.Preferences(["Fortnite", "Palworld"], exclude: ["FORTNITE"]), Now);
        Assert.Equal(["pal"], Ids(plan));
    }

    [Fact]
    public void Only_campaigns_that_can_be_earned_now_are_planned()
    {
        var campaigns = new[]
        {
            Make.Campaign("ok", "Juego"),
            Make.Campaign("sin-vincular", "Juego", linked: false),
            Make.Campaign("futura", "Juego", starts: Now.AddHours(1)),
            Make.Campaign("pasada", "Juego", ends: Now.AddHours(-1)),
            Make.Campaign("terminada", "Juego", drops: [Make.Drop("x", 30, claimed: true)]),
            Make.Campaign("sin-drops", "Juego", drops: []),
        };
        Assert.Equal(["ok"], Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(), Now)));
    }

    [Fact]
    public void Set_aside_campaigns_go_to_the_end_but_stay_in_the_plan()
    {
        var campaigns = new[] { Make.Campaign("fort", "Fortnite"), Make.Campaign("pal", "Palworld") };
        var preferences = Make.Preferences(["Fortnite", "Palworld"]);
        Assert.Equal(["pal", "fort"], Ids(CampaignPlanner.Plan(campaigns, preferences, Now, c => c.Id == "fort")));
    }

    [Fact]
    public void Priority_matching_ignores_case()
    {
        var plan = CampaignPlanner.Plan([Make.Campaign("a", "Pokémon GO")], Make.Preferences(["pokémon go"], mode: PriorityMode.PriorityOnly), Now);
        Assert.Single(plan);
    }

    [Fact]
    public void Plan_is_deterministic()
    {
        var campaigns = new[] { Make.Campaign("b", "Juego"), Make.Campaign("a", "Juego"), Make.Campaign("c", "Juego") };
        var first = Ids(CampaignPlanner.Plan(campaigns, Make.Preferences(), Now));
        var second = Ids(CampaignPlanner.Plan(campaigns.Reverse(), Make.Preferences(), Now));
        Assert.Equal(first, second);
        Assert.Equal(["a", "b", "c"], first);
    }
}

public class ChannelPickerTests
{
    [Fact]
    public void Streams_are_ranked_by_audience()
    {
        var campaign = Make.Campaign("a", "Fortnite");
        var ranked = ChannelPicker.Rank(
            [Make.Stream("1", "Fortnite", 50), Make.Stream("2", "Fortnite", 5000), Make.Stream("3", "Fortnite", 700)],
            campaign);
        Assert.Equal(["2", "3", "1"], ranked.Select(s => s.ChannelId));
    }

    [Fact]
    public void Streams_of_another_game_or_not_allowed_are_dropped()
    {
        var campaign = Make.Campaign("a", "Fortnite", allowed: [Make.Channel("1"), Make.Channel("2")]);
        var ranked = ChannelPicker.Rank(
            [Make.Stream("1", "Otro", 900), Make.Stream("2", "Fortnite", 10), Make.Stream("3", "Fortnite", 9000)],
            campaign);
        Assert.Equal(["2"], ranked.Select(s => s.ChannelId));
    }

    [Fact]
    public void Set_aside_channels_and_duplicates_are_skipped()
    {
        var campaign = Make.Campaign("a", "Fortnite");
        var ranked = ChannelPicker.Rank(
            [Make.Stream("1", "Fortnite", 900), Make.Stream("2", "Fortnite", 100), Make.Stream("2", "Fortnite", 100)],
            campaign,
            id => id == "1");
        Assert.Equal(["2"], ranked.Select(s => s.ChannelId));
    }

    [Fact]
    public void Switching_only_happens_for_a_strictly_better_campaign()
    {
        var first = Make.Campaign("1", "A");
        var second = Make.Campaign("2", "B");
        var outside = Make.Campaign("3", "C");
        Campaign[] plan = [first, second];

        Assert.True(ChannelPicker.ShouldSwitch(plan, second, first));
        Assert.False(ChannelPicker.ShouldSwitch(plan, first, second));
        Assert.False(ChannelPicker.ShouldSwitch(plan, first, first));
        Assert.True(ChannelPicker.ShouldSwitch(plan, null, second));
        Assert.True(ChannelPicker.ShouldSwitch(plan, outside, second));
        Assert.False(ChannelPicker.ShouldSwitch(plan, first, outside));
    }
}

public class StallWatchdogTests
{
    private static readonly DateTimeOffset Start = Make.Now;
    private static readonly StallOptions Options = new()
    {
        RefreshAfter = TimeSpan.FromMinutes(3),
        SwitchAfter = TimeSpan.FromMinutes(6),
        MaxStalledChannels = 2,
    };

    [Fact]
    public void Nothing_happens_while_progress_keeps_coming()
    {
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);
        for (var minute = 1; minute <= 30; minute++)
        {
            watchdog.Progressed(Start.AddMinutes(minute));
            Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddMinutes(minute).AddSeconds(50)));
        }
    }

    [Fact]
    public void A_stall_escalates_in_stages_and_each_stage_fires_once()
    {
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);

        Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddMinutes(2)));
        Assert.Equal(StallAction.RefreshStream, watchdog.Evaluate(Start.AddMinutes(3)));
        Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddMinutes(4)));
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddMinutes(6)));
        Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddMinutes(20)));
        Assert.Equal(1, watchdog.StalledChannels);
    }

    [Fact]
    public void A_second_stalled_channel_escalates_to_a_full_reload()
    {
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddMinutes(7)));

        var second = Start.AddMinutes(7);
        watchdog.WatchStarted(second);
        Assert.Equal(StallAction.RefreshStream, watchdog.Evaluate(second.AddMinutes(3)));
        Assert.Equal(StallAction.Escalate, watchdog.Evaluate(second.AddMinutes(6)));
        Assert.Equal(0, watchdog.StalledChannels);
    }

    [Fact]
    public void Real_progress_clears_the_stall_and_the_strikes()
    {
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddMinutes(7)));

        var second = Start.AddMinutes(7);
        watchdog.WatchStarted(second);
        watchdog.Progressed(second.AddMinutes(1));
        Assert.Equal(0, watchdog.StalledChannels);
        Assert.Equal(StallAction.None, watchdog.Evaluate(second.AddMinutes(3)));
        Assert.Equal(StallAction.RefreshStream, watchdog.Evaluate(second.AddMinutes(4)));
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(second.AddMinutes(7)));
    }

    [Fact]
    public void Changing_campaign_forgets_previous_strikes()
    {
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddMinutes(6)));
        watchdog.ResetStrikes();
        watchdog.WatchStarted(Start.AddMinutes(6));
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddMinutes(12)));
    }

    [Fact]
    public void A_stopped_watchdog_stays_quiet()
    {
        var watchdog = new StallWatchdog(Options);
        Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddHours(5)));
        watchdog.WatchStarted(Start);
        watchdog.WatchStopped();
        Assert.False(watchdog.IsArmed);
        Assert.Equal(StallAction.None, watchdog.Evaluate(Start.AddHours(5)));
        Assert.Equal(TimeSpan.Zero, watchdog.IdleFor(Start.AddHours(5)));
    }

    [Fact]
    public void A_long_gap_skips_straight_to_switching()
    {
        // For example, the machine was suspended: there is no point in "refreshing" first.
        var watchdog = new StallWatchdog(Options);
        watchdog.WatchStarted(Start);
        Assert.Equal(StallAction.SwitchChannel, watchdog.Evaluate(Start.AddHours(2)));
    }
}

public class BackoffTests
{
    [Fact]
    public void Delays_grow_up_to_the_maximum_and_reset()
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(8), jitter: 0);
        Assert.Equal([1, 2, 4, 8, 8, 8], Enumerable.Range(0, 6).Select(_ => backoff.Next().TotalSeconds));
        Assert.Equal(6, backoff.Attempt);
        backoff.Reset();
        Assert.Equal(1, backoff.Next().TotalSeconds);
    }

    [Fact]
    public void Jitter_stays_within_bounds_and_never_exceeds_the_maximum()
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(40), jitter: 0.2, random: new Random(7));
        var first = backoff.Next().TotalSeconds;
        Assert.InRange(first, 8, 12);
        for (var i = 0; i < 100; i++)
        {
            Assert.InRange(backoff.Next().TotalSeconds, 0.001, 40);
        }
    }

    [Fact]
    public async Task Rate_gate_never_lets_more_than_its_capacity_through_per_window()
    {
        var gate = new RateGate(3, TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;
        var stamps = new List<TimeSpan>();
        for (var i = 0; i < 7; i++)
        {
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            stamps.Add(DateTime.UtcNow - started);
        }

        // 7 passes with 3 per window need at least two full windows.
        Assert.True(stamps[^1] >= TimeSpan.FromMilliseconds(550), $"finished too early: {stamps[^1]}");
        for (var i = 3; i < stamps.Count; i++)
        {
            Assert.True(stamps[i] - stamps[i - 3] >= TimeSpan.FromMilliseconds(250), "more than 3 passes within one window");
        }
    }
}
