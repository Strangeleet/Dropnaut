using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dropnaut.Core.Config;
using Dropnaut.Core.Model;
using Dropnaut.Core.Twitch;

namespace Dropnaut.App.Services;

/// <summary>
/// A made-up Twitch for the <c>--demo</c> option: invented games, campaigns, channels and past
/// rewards, with pictures drawn here. It stands in for everything the watch engine talks to, so
/// the app can be shown working without an account and without sending anything anywhere. One
/// watched minute passes every minute, as on Twitch.
/// <para>
/// A file given after the option replaces the invented campaigns with the ones it lists, which
/// is how the pictures in the README show real campaigns next to an invented account. Only then
/// does the demo fetch anything: the pictures the file points to.
/// </para>
/// </summary>
internal sealed class DemoWorld : ITwitchApi, IRealtimeFeed, IStreamWatcher
{
    public const string Login = "dropnaut";
    public const string UserId = "demo";

    private const string ArtHost = "demo.invalid";
    private const string CampaignsPage = "https://www.twitch.tv/drops/campaigns";
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static readonly GameSpec Starfall = new("starfall", "Starfall Odyssey", "#6C7BFF", "#1C1A66", "M12 1 L14.6 9.4 L23 12 L14.6 14.6 L12 23 L9.4 14.6 L1 12 L9.4 9.4 Z");
    private static readonly GameSpec Emberwake = new("emberwake", "Emberwake Legends", "#FF9A4A", "#A82020", "M12 2 C13 6 18 8.5 18 14 A6 6 0 0 1 6 14 C6 11 8 9.5 9 7.5 C10 9.5 11 10 11.5 10 C12.5 8 12.5 5 12 2 Z");
    private static readonly GameSpec Velocity = new("velocity", "Neon Velocity", "#13D6C6", "#6A25E0", "M13.5 1.5 L4 13.5 H11 L9.5 22.5 L20 9.5 H13 Z");
    private static readonly GameSpec Tidecallers = new("tidecallers", "Tidecallers", "#3BA4FF", "#0B3A8C", "M2 9 C5 5 8 5 11 9 C14 13 17 13 22 8 V13 C17 18 14 18 11 14 C8 10 5 10 2 14 Z");
    private static readonly GameSpec Mecha = new("mecha", "Mecha Circuit Zero", "#A9B6C8", "#333B4C", "M12 2 L20.66 7 V17 L12 22 L3.34 17 V7 Z M12 7.5 A4.5 4.5 0 1 0 12 16.5 A4.5 4.5 0 1 0 12 7.5 Z");
    private static readonly GameSpec Arcana = new("arcana", "Pocket Arcana", "#F7C95A", "#C0503A", "M12 2 L20 12 L12 22 L4 12 Z");
    private static readonly GameSpec Skyhaven = new("skyhaven", "Skyhaven Chronicles", "#86D6FF", "#5566DD", "M2 19 L9 6 L13 13 L16 9 L22 19 Z");
    private static readonly GameSpec Frostline = new("frostline", "Frostline Tactics", "#C4ECFF", "#4683C4", "M12 2 L20 5 V11 C20 16.5 16.5 20.5 12 22 C7.5 20.5 4 16.5 4 11 V5 Z");

    // Days are counted from the moment the demo starts; a negative end is a campaign that is over.
    private static readonly CampaignSpec[] BuiltInCampaigns =
    [
        new("launch", "Launch Week Drops", Starfall, -1, 6.2, Linked: true, Watched: 89,
        [
            new("Pilot Helmet", 60, ClaimedHoursAgo: 1.4),
            new("Nebula Ship Skin", 120),
            new("Founder's Emblem", 240),
        ]),
        new("season3", "Season 3 Kickoff", Emberwake, -2, 2.4, Linked: true, Watched: 0,
        [
            new("Ember Charm", 30),
            new("Cinder Cloak", 60),
            new("Ashen Blade", 120),
            new("Phoenix Mount", 180),
        ]),
        new("finals", "Championship Finals", Velocity, -0.5, 0.6, Linked: true, Watched: 0,
        [
            new("Finalist Decal", 45),
            new("Neon Underglow", 90),
        ], OnlyChannels: ["velocity_league", "TurboTanuki"]),
        new("pitstop", "Pit Stop Rewards", Mecha, -3, 4.1, Linked: true, Watched: 0,
        [
            new("Chrome Plating", 60),
            new("Servo Upgrade", 120),
            new("Prototype Core", 180),
        ]),
        new("anniversary", "Second Anniversary", Arcana, -4, 1.3, Linked: true, Watched: 45,
        [
            new("Anniversary Badge", 30, ClaimedHoursAgo: 4.6, Kind: BenefitKind.Badge),
            new("Golden Card Back", 90),
        ]),
        new("community", "Community Day", Tidecallers, -1, 3.5, Linked: false, Watched: 0,
        [
            new("Sailor's Compass", 60),
            new("Stormglass Lantern", 120),
            new("Leviathan Figurehead", 240),
        ]),
        new("winter", "Winter Offensive", Frostline, -2, 8.8, Linked: false, Watched: 0,
        [
            new("Snow Camo", 60),
            new("Icebreaker Banner", 150),
        ]),
        new("beta", "Open Beta Weekend", Skyhaven, 2.1, 5.1, Linked: true, Watched: 0,
        [
            new("Beta Tester Title", 60),
            new("Cloudstrider Glider", 180),
        ]),
        new("warmup", "Pre-Season Warm-up", Velocity, -9, -1.2, Linked: true, Watched: 95,
        [
            new("Starter Decal", 30, ClaimedHoursAgo: 31),
            new("Racing Gloves", 90, ClaimedHoursAgo: 29.5),
            new("Carbon Spoiler", 180),
        ]),
        new("founders", "Founders Week", Skyhaven, -14, -5.3, Linked: true, Watched: 240,
        [
            new("Founder's Cape", 60, ClaimedHoursAgo: 152),
            new("Sky Lantern", 120, ClaimedHoursAgo: 150),
            new("Windrunner Pet", 240, ClaimedHoursAgo: 146),
        ]),
    ];

    private static readonly ChannelSpec[] BuiltInChannels =
    [
        new("PixelPilot", Starfall, 1284, "Road to the outer rim | drops on"),
        new("LunaPlays", Starfall, 962, "Chill exploration night"),
        new("QuietQuasar", Starfall, 311, "First playthrough, no spoilers"),
        new("CaptainBrew", Emberwake, 2140, "Season 3 day one"),
        new("MellowMarsh", Emberwake, 508, "Raid prep and coffee"),
        new("velocity_league", Velocity, 8730, "Championship Finals - day 2"),
        new("TurboTanuki", Velocity, 1105, "Finals watch party"),
        new("NovaNine", Mecha, 640, "Tuning builds with chat"),
        new("RiftRunner", Mecha, 275, "Ranked climb"),
        new("DeckDoctor", Arcana, 890, "Anniversary pack opening"),
        new("SaltySails", Tidecallers, 432, "Community Day voyage"),
        new("ColdFront", Frostline, 367, "Winter Offensive, hard mode"),
    ];

    private static readonly World BuiltIn = new(
        BuiltInCampaigns,
        BuiltInChannels,
        Priority: [Starfall.Name, Emberwake.Name, Velocity.Name, Arcana.Name, Skyhaven.Name],
        Exclude: [Frostline.Name]);

    // Colours for the cover of a game that comes from a file without a picture of its own.
    private static readonly (string From, string To)[] Palette =
    [
        ("#6C7BFF", "#1C1A66"), ("#FF9A4A", "#A82020"), ("#13D6C6", "#6A25E0"),
        ("#3BA4FF", "#0B3A8C"), ("#F7C95A", "#C0503A"), ("#86D6FF", "#5566DD"),
    ];

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock = TimeProvider.System;
    private readonly DateTimeOffset _startedAt;
    private readonly string _artDirectory;
    private readonly World _world;
    private readonly GameSpec[] _games;
    private readonly Dictionary<string, int> _watched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _claimedAt = new(StringComparer.Ordinal);
    private string? _watchingLogin;
    private DateTimeOffset _watchedAt;

    public DemoWorld(string dataDirectory, string? file = null)
    {
        _startedAt = _clock.GetUtcNow();
        _artDirectory = Path.Combine(dataDirectory, "art");
        _world = file is null ? BuiltIn : Read(file) ?? BuiltIn;
        IsFromFile = !ReferenceEquals(_world, BuiltIn);
        _games = [.. Campaigns.Select(static c => c.Game).Concat(Channels.Select(static c => c.Game)).Distinct()];
        foreach (var campaign in Campaigns)
        {
            _watched[campaign.Id] = campaign.Watched;
            for (var i = 0; i < campaign.Drops.Length; i++)
            {
                if (campaign.Drops[i].ClaimedHoursAgo is { } hours)
                {
                    _claimedAt[DropId(campaign, i)] = _startedAt - TimeSpan.FromHours(hours);
                }
            }
        }
    }

    public event Action<PubSubEvent>? EventReceived;

    public event Action<bool>? ConnectionChanged;

    // Never raised: there is no session here that Twitch could turn down.
    public event Action? AuthorizationRejected
    {
        add { }
        remove { }
    }

    public bool IsConnected { get; private set; }

    /// <summary>Whether the campaigns come from a file instead of being the invented ones.</summary>
    public bool IsFromFile { get; }

    private CampaignSpec[] Campaigns => _world.Campaigns;

    private ChannelSpec[] Channels => _world.Channels;

    /// <summary>Empties the demo's folder, so that every run starts the same.</summary>
    public static void ClearFolder(string dataDirectory)
    {
        try
        {
            if (Directory.Exists(dataDirectory))
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Something in it is in use: the demo simply carries on with what is there.
        }
    }

    /// <summary>The preferences the demo starts with: a short list and one excluded game.</summary>
    public void Prepare(AppSettings settings)
    {
        settings.Priority = [.. _world.Priority];
        settings.Exclude = [.. _world.Exclude];
        settings.PriorityMode = PriorityMode.EndingSoonest;
        settings.AutoImportSession = false;
        settings.PreferencesImported = true;
    }

    /// <summary>The file that holds a demo picture, for the image loader; null for any other address.</summary>
    public string? FindArt(Uri uri) => uri.Host == ArtHost
        ? Path.Combine(_artDirectory, Game.NormalizeBoxArt(uri.AbsolutePath.Trim('/').Replace('/', '-'))!)
        : null;

    /// <summary>Draws every picture the demo shows. Has to run on the interface thread.</summary>
    public void DrawArt()
    {
        Directory.CreateDirectory(_artDirectory);
        foreach (var game in _games.Where(static g => g.BoxArt is null))
        {
            Save(Path.Combine(_artDirectory, $"box-{game.Id}.png"), 300, 400, context => DrawBoxArt(context, game));
        }

        foreach (var campaign in Campaigns)
        {
            for (var i = 0; i < campaign.Drops.Length; i++)
            {
                if (campaign.Drops[i].Image is not null)
                {
                    continue;
                }

                var index = i;
                Save(Path.Combine(_artDirectory, $"item-{DropId(campaign, i)}.png"), 160, 160, context => DrawItem(context, campaign.Game, index));
            }
        }
    }

    // ───────────────────────────── What the engine asks ─────────────────────────────

    public Task<IReadOnlyList<Campaign>> GetCampaignsAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            return Task.FromResult<IReadOnlyList<Campaign>>([.. Campaigns.Where(c => EndOf(c) > now).Select(Build)]);
        }
    }

    public Task<IReadOnlyList<LiveStream>> GetDropsStreamsAsync(Game game, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<LiveStream>>(
            [.. Channels.Where(c => c.Game.Id == game.Id).OrderByDescending(static c => c.Viewers).Take(limit).Select(Live)]);

    public Task<IReadOnlyList<LiveStream>> GetLiveStreamsAsync(IReadOnlyList<ChannelRef> channels, CancellationToken cancellationToken)
    {
        var ids = channels.Select(static c => c.Id).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<LiveStream>>([.. Channels.Where(c => ids.Contains(c.Id)).Select(Live)]);
    }

    public Task<IReadOnlySet<string>?> GetAvailableCampaignIdsAsync(string channelId, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var offered = Channels.FirstOrDefault(c => c.Id == channelId) is { } channel
            ? Offered(channel, now).Select(static c => c.Id)
            : [];
        return Task.FromResult<IReadOnlySet<string>?>(offered.ToHashSet(StringComparer.Ordinal));
    }

    public Task<PlaybackToken?> GetPlaybackTokenAsync(string channelLogin, CancellationToken cancellationToken) =>
        Task.FromResult<PlaybackToken?>(null);

    public Task<DropSession?> GetCurrentDropAsync(string channelId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (Channels.FirstOrDefault(c => c.Id == channelId) is not { } channel)
            {
                return Task.FromResult<DropSession?>(null);
            }

            var next = Offered(channel, now)
                .Where(static c => c.Linked)
                .SelectMany(c => c.Drops.Select((drop, i) => (Campaign: c, Drop: drop, Index: i)))
                .Where(x => _watched[x.Campaign.Id] < x.Drop.Minutes)
                .OrderBy(x => x.Drop.Minutes - _watched[x.Campaign.Id])
                .FirstOrDefault();
            return Task.FromResult(next.Campaign is null
                ? null
                : new DropSession(DropId(next.Campaign, next.Index), _watched[next.Campaign.Id], next.Drop.Minutes, channel.Id, channel.Name));
        }
    }

    public Task<ClaimResult> ClaimDropAsync(string dropInstanceId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var dropId = dropInstanceId.StartsWith(ClaimPrefix, StringComparison.Ordinal) ? dropInstanceId[ClaimPrefix.Length..] : dropInstanceId;
            return Task.FromResult(_claimedAt.TryAdd(dropId, _clock.GetUtcNow()) ? ClaimResult.Claimed : ClaimResult.AlreadyClaimed);
        }
    }

    public Task<Game?> FindGameAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(_games.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.ToGame());

    public Task<TwitchHistory> GetHistoryAsync(IReadOnlySet<string> knownCampaignIds, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var rewards = new List<AwardedReward>();
            foreach (var campaign in Campaigns)
            {
                for (var i = 0; i < campaign.Drops.Length; i++)
                {
                    if (_claimedAt.TryGetValue(DropId(campaign, i), out var at))
                    {
                        rewards.Add(new AwardedReward(BenefitId(campaign, i), campaign.Drops[i].Reward, ItemArt(campaign, i), at, 1));
                    }
                }
            }

            return Task.FromResult(new TwitchHistory(
                rewards,
                [.. Campaigns.Where(c => EndOf(c) <= now && !knownCampaignIds.Contains(c.Id)).Select(Build)]));
        }
    }

    // ───────────────────────────── Playback and live updates ─────────────────────────────

    public Task<WatchResult> WatchOnceAsync(string channelLogin, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _watchingLogin = channelLogin;
            _watchedAt = _clock.GetUtcNow();
        }

        return Task.FromResult(new WatchResult(WatchStatus.Ok, Segments: 3));
    }

    public void Reset()
    {
    }

    public void SetTopics(IEnumerable<string> topics)
    {
    }

    public void RequestReconnect()
    {
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        IsConnected = true;
        ConnectionChanged?.Invoke(true);
        try
        {
            using var timer = new PeriodicTimer(Minute);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                foreach (var update in CountMinute())
                {
                    EventReceived?.Invoke(update);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsConnected = false;
            ConnectionChanged?.Invoke(false);
        }
    }

    /// <summary>Adds a minute to what the watched channel offers, as Twitch does once a minute.</summary>
    private List<PubSubEvent> CountMinute()
    {
        var updates = new List<PubSubEvent>();
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (now - _watchedAt > Minute
                || Channels.FirstOrDefault(c => c.Login.Equals(_watchingLogin, StringComparison.OrdinalIgnoreCase)) is not { } channel)
            {
                return updates;
            }

            foreach (var campaign in Offered(channel, now).Where(static c => c.Linked))
            {
                var minutes = _watched[campaign.Id] + 1;
                if (minutes > campaign.Drops.Max(static d => d.Minutes))
                {
                    continue;
                }

                _watched[campaign.Id] = minutes;
                for (var i = 0; i < campaign.Drops.Length; i++)
                {
                    var required = campaign.Drops[i].Minutes;
                    if (minutes > required)
                    {
                        continue;
                    }

                    var dropId = DropId(campaign, i);
                    updates.Add(new DropProgressEvent(dropId, minutes, required));
                    if (minutes == required)
                    {
                        updates.Add(new DropClaimReadyEvent(dropId, ClaimPrefix + dropId));
                    }
                }
            }
        }

        return updates;
    }

    // ───────────────────────────── The made-up data ─────────────────────────────

    private const string ClaimPrefix = "claim-";

    private static string DropId(CampaignSpec campaign, int index) => $"{campaign.Id}-{index + 1}";

    private static string BenefitId(CampaignSpec campaign, int index) => DropId(campaign, index) + "-reward";

    private static string ItemArt(CampaignSpec campaign, int index) =>
        campaign.Drops[index].Image ?? $"https://{ArtHost}/item/{DropId(campaign, index)}.png";

    private DateTimeOffset StartOf(CampaignSpec campaign) => _startedAt + TimeSpan.FromDays(campaign.StartsInDays);

    private DateTimeOffset EndOf(CampaignSpec campaign) => _startedAt + TimeSpan.FromDays(campaign.EndsInDays);

    private IEnumerable<CampaignSpec> Offered(ChannelSpec channel, DateTimeOffset now) => Campaigns.Where(c =>
        c.Game == channel.Game && StartOf(c) <= now && EndOf(c) > now
        && (c.OnlyChannels is null || c.OnlyChannels.Contains(channel.Name)));

    private static LiveStream Live(ChannelSpec channel) =>
        new(channel.ToRef(), "broadcast-" + channel.Id, channel.Game.Id, channel.Game.Name, channel.Viewers, channel.Title);

    private Campaign Build(CampaignSpec spec)
    {
        var now = _clock.GetUtcNow();
        var starts = StartOf(spec);
        var ends = EndOf(spec);
        var watched = _watched[spec.Id];
        return new Campaign
        {
            Id = spec.Id,
            Name = spec.Name,
            Game = spec.Game.ToGame(),
            Status = ends <= now ? CampaignStatus.Expired : starts > now ? CampaignStatus.Upcoming : CampaignStatus.Active,
            StartsAt = starts,
            EndsAt = ends,
            IsLinked = spec.Linked,
            // As on Twitch: a campaign of badges or emotes has no page to link an account on.
            LinkUrl = !spec.Linked && spec.Drops.All(static drop => drop.Kind is BenefitKind.Badge or BenefitKind.Emote)
                ? null
                : CampaignsPage,
            DetailsUrl = CampaignsPage,
            ImageUrl = spec.Game.ToGame().BoxArtBaseUrl,
            Owner = spec.Game.Name,
            AllowedChannels = spec.OnlyChannels is null
                ? []
                : [.. Channels.Where(c => spec.OnlyChannels.Contains(c.Name)).Select(static c => c.ToRef())],
            Drops = [.. spec.Drops.Select((drop, i) =>
            {
                var id = DropId(spec, i);
                var claimed = _claimedAt.ContainsKey(id);
                var minutes = Math.Min(watched, drop.Minutes);
                return new Drop
                {
                    Id = id,
                    Name = drop.Reward,
                    CampaignId = spec.Id,
                    Benefits = [new Benefit(BenefitId(spec, i), drop.Reward, drop.Kind, ItemArt(spec, i))],
                    StartsAt = starts,
                    EndsAt = ends,
                    RequiredMinutes = drop.Minutes,
                    CurrentMinutes = claimed ? drop.Minutes : minutes,
                    IsClaimed = claimed,
                    ClaimId = !claimed && minutes >= drop.Minutes ? ClaimPrefix + id : null,
                };
            })],
        };
    }

    private sealed record World(CampaignSpec[] Campaigns, ChannelSpec[] Channels, string[] Priority, string[] Exclude);

    private sealed record GameSpec(string Id, string Name, string From, string To, string Emblem, string? BoxArt = null)
    {
        public Game ToGame() => new(Id, Name, Game.MakeSlug(Name), Game.NormalizeBoxArt(BoxArt) ?? $"https://{ArtHost}/box/{Id}.png");
    }

    private sealed record DropSpec(
        string Reward, int Minutes, double? ClaimedHoursAgo = null, BenefitKind Kind = BenefitKind.DirectEntitlement, string? Image = null);

    private sealed record CampaignSpec(
        string Id, string Name, GameSpec Game, double StartsInDays, double EndsInDays, bool Linked, int Watched, DropSpec[] Drops, string[]? OnlyChannels = null);

    private sealed record ChannelSpec(string Name, GameSpec Game, int Viewers, string Title)
    {
        public string Login => Name.ToLowerInvariant();

        public string Id => "channel-" + Login;

        public ChannelRef ToRef() => new(Id, Login, Name);
    }

    // ───────────────────────────── Campaigns from a file ─────────────────────────────

    /// <summary>Reads the campaigns to show from a file; null when it cannot be used.</summary>
    private static World? Read(string path)
    {
        DemoFile? file;
        try
        {
            using var stream = File.OpenRead(path);
            file = JsonSerializer.Deserialize(stream, DemoFileContext.Default.DemoFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }

        if (file?.Campaigns is not { Count: > 0 } listed)
        {
            return null;
        }

        var games = new Dictionary<string, GameSpec>(StringComparer.OrdinalIgnoreCase);
        GameSpec GameOf(string name, string? id = null, string? boxArt = null)
        {
            if (!games.TryGetValue(name, out var game))
            {
                var (from, to) = Palette[games.Count % Palette.Length];
                games[name] = game = new GameSpec(id ?? "game-" + Game.MakeSlug(name), name, from, to, Starfall.Emblem, Https(boxArt));
            }

            return game;
        }

        var campaigns = new List<CampaignSpec>();
        foreach (var campaign in listed)
        {
            if (string.IsNullOrWhiteSpace(campaign.Name) || string.IsNullOrWhiteSpace(campaign.Game) || campaign.Drops is not { Count: > 0 } drops)
            {
                continue;
            }

            campaigns.Add(new CampaignSpec(
                $"campaign-{campaigns.Count + 1}",
                campaign.Name,
                GameOf(campaign.Game, campaign.GameId, campaign.BoxArt),
                campaign.StartsInDays,
                campaign.EndsInDays,
                campaign.Linked,
                Math.Max(0, campaign.Watched),
                [.. drops.Select(static d => new DropSpec(d.Reward ?? string.Empty, Math.Max(1, d.Minutes), d.ClaimedHoursAgo, d.Kind, Https(d.Image)))],
                campaign.OnlyChannels is { Count: > 0 } only ? [.. only] : null));
        }

        if (campaigns.Count == 0)
        {
            return null;
        }

        var channels = (file.Channels ?? [])
            .Where(static c => !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Game))
            .Select(c => new ChannelSpec(c.Name!, GameOf(c.Game!), c.Viewers, c.Title ?? string.Empty));
        return new World([.. campaigns], [.. channels], [.. file.Priority ?? []], [.. file.Exclude ?? []]);
    }

    /// <summary>A picture's address, only if it is one the app would fetch.</summary>
    private static string? Https(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host != ArtHost ? address : null;

    // ───────────────────────────── The pictures ─────────────────────────────

    private static void Save(string path, int width, int height, Action<DrawingContext> draw)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
        using (var context = bitmap.CreateDrawingContext())
        {
            draw(context);
        }

        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static LinearGradientBrush Fade(string from, string to) => new()
    {
        StartPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse(from), 0), new GradientStop(Color.Parse(to), 1) },
    };

    /// <summary>Draws a shape given on a 24×24 grid, centred on a point and scaled.</summary>
    private static void DrawEmblem(DrawingContext context, string path, Point centre, double size, IBrush brush)
    {
        var scale = size / 24;
        using (context.PushTransform(Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(centre.X, centre.Y)))
        {
            context.DrawGeometry(brush, null, StreamGeometry.Parse(path));
        }
    }

    /// <summary>A game's cover: its colours, its emblem and its name.</summary>
    private static void DrawBoxArt(DrawingContext context, GameSpec game)
    {
        var area = new Rect(0, 0, 300, 400);
        context.DrawRectangle(Fade(game.From, game.To), null, area);
        context.DrawEllipse(new SolidColorBrush(Colors.White, 0.10), null, new Point(250, 60), 170, 170);
        context.DrawEllipse(new SolidColorBrush(Colors.White, 0.08), null, new Point(30, 330), 120, 120);
        DrawEmblem(context, game.Emblem, new Point(153, 163), 170, new SolidColorBrush(Colors.Black, 0.22));
        DrawEmblem(context, game.Emblem, new Point(150, 158), 170, Brushes.White);

        var shade = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(150, 0, 0, 0), 1) },
        };
        context.DrawRectangle(shade, null, new Rect(0, 250, 300, 150));
        var title = new FormattedText(
            game.Name.ToUpperInvariant(),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.ExtraBold),
            30,
            Brushes.White)
        {
            MaxTextWidth = 260,
            LineHeight = 32,
        };
        context.DrawText(title, new Point(20, 380 - title.Height));
    }

    /// <summary>A reward: a token in the game's colours, told apart from its siblings by its rim.</summary>
    private static void DrawItem(DrawingContext context, GameSpec game, int index)
    {
        string[] rims = ["#FFFFFF", "#FFD86B", "#8CF0C8", "#FF9DB0"];
        var centre = new Point(80, 80);
        context.DrawEllipse(new SolidColorBrush(Colors.Black, 0.25), null, new Point(80, 86), 66, 66);
        context.DrawEllipse(new SolidColorBrush(Color.Parse(rims[index % rims.Length])), null, centre, 68, 68);
        context.DrawEllipse(Fade(game.From, game.To), null, centre, 60, 60);
        context.DrawEllipse(new SolidColorBrush(Colors.White, 0.14), null, new Point(100, 56), 34, 34);
        DrawEmblem(context, game.Emblem, centre, 70 - (index % 3) * 8, Brushes.White);
    }
}

/// <summary>What a file given to <c>--demo</c> holds. Days count from the moment the demo starts.</summary>
internal sealed class DemoFile
{
    public List<string>? Priority { get; set; }

    public List<string>? Exclude { get; set; }

    public List<DemoFileCampaign>? Campaigns { get; set; }

    public List<DemoFileChannel>? Channels { get; set; }
}

internal sealed class DemoFileCampaign
{
    public string? Name { get; set; }

    public string? Game { get; set; }

    public string? GameId { get; set; }

    public string? BoxArt { get; set; }

    public double StartsInDays { get; set; }

    public double EndsInDays { get; set; }

    public bool Linked { get; set; } = true;

    /// <summary>Minutes already watched.</summary>
    public int Watched { get; set; }

    /// <summary>Names of the only channels that count, when not every channel does.</summary>
    public List<string>? OnlyChannels { get; set; }

    public List<DemoFileDrop>? Drops { get; set; }
}

internal sealed class DemoFileDrop
{
    public string? Reward { get; set; }

    public int Minutes { get; set; }

    public string? Image { get; set; }

    public double? ClaimedHoursAgo { get; set; }

    public BenefitKind Kind { get; set; } = BenefitKind.DirectEntitlement;
}

internal sealed class DemoFileChannel
{
    public string? Name { get; set; }

    public string? Game { get; set; }

    public int Viewers { get; set; }

    public string? Title { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(DemoFile))]
internal sealed partial class DemoFileContext : JsonSerializerContext;
