using Dropnaut.Core.Model;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

public sealed class GameCatalogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dropnaut-tests-" + Guid.NewGuid().ToString("N"));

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

    private string CatalogFile => Path.Combine(_directory, "cache", "games.json");

    private static Game Sample(string id, string name) =>
        new(id, name, Game.MakeSlug(name), $"https://static-cdn.jtvnw.net/ttv-boxart/{id}.jpg");

    private sealed class LookupApi : ITwitchApi
    {
        public Dictionary<string, Game?> Known { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public Exception? Failure { get; set; }

        /// <summary>Games whose lookup fails on its own, while the others keep working.</summary>
        public Dictionary<string, Exception> Failures { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<Game?> FindGameAsync(string name, CancellationToken cancellationToken)
        {
            Asked.Add(name);
            var failure = Failure ?? Failures.GetValueOrDefault(name);
            return failure is null ? Task.FromResult(Known.GetValueOrDefault(name)) : Task.FromException<Game?>(failure);
        }

        public Task<IReadOnlyList<Campaign>> GetCampaignsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<LiveStream>> GetDropsStreamsAsync(Game game, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<LiveStream>> GetLiveStreamsAsync(IReadOnlyList<ChannelRef> channels, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlySet<string>?> GetAvailableCampaignIdsAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PlaybackToken?> GetPlaybackTokenAsync(string channelLogin, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DropSession?> GetCurrentDropAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ClaimResult> ClaimDropAsync(string dropInstanceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TwitchHistory> GetHistoryAsync(IReadOnlySet<string> knownCampaignIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public void Remembers_the_games_of_the_campaigns_across_restarts()
    {
        var catalog = new GameCatalog(CatalogFile);
        Assert.Null(catalog.BoxArt("Fortnite", 72, 96));
        Assert.True(catalog.Remember([Sample("33214", "Fortnite")]));
        Assert.False(catalog.Remember([Sample("33214", "Fortnite")]));

        var reopened = new GameCatalog(CatalogFile);
        Assert.Equal("https://static-cdn.jtvnw.net/ttv-boxart/33214-72x96.jpg", reopened.BoxArt("fortnite", 72, 96));
    }

    [Fact]
    public async Task Looks_up_unknown_games_once_and_keeps_the_answer()
    {
        var api = new LookupApi();
        api.Known["VALORANT"] = Sample("516575", "VALORANT");
        var catalog = new GameCatalog(CatalogFile, pause: TimeSpan.Zero);
        catalog.Remember([Sample("33214", "Fortnite")]);
        var announced = 0;
        catalog.Changed += () => announced++;

        await catalog.ResolveAsync(api, ["Fortnite", "VALORANT", "valorant", "Not A Real Game"], TestContext.Current.CancellationToken);

        Assert.Equal(["VALORANT", "Not A Real Game"], api.Asked);
        Assert.Equal(1, announced);
        Assert.NotNull(catalog.BoxArt("VALORANT", 72, 96));
        Assert.Null(catalog.BoxArt("Not A Real Game", 72, 96));

        // Neither the found game nor the missing one is asked about again, even after a restart.
        var reopened = new GameCatalog(CatalogFile, pause: TimeSpan.Zero);
        await reopened.ResolveAsync(api, ["VALORANT", "Not A Real Game"], TestContext.Current.CancellationToken);
        Assert.Equal(2, api.Asked.Count);
    }

    [Fact]
    public async Task A_network_problem_stops_the_lookups_without_recording_a_miss()
    {
        var api = new LookupApi { Failure = new TwitchUnavailableException("offline") };
        var catalog = new GameCatalog(CatalogFile, pause: TimeSpan.Zero);

        await catalog.ResolveAsync(api, ["VALORANT", "Rust"], TestContext.Current.CancellationToken);
        Assert.Equal(["VALORANT"], api.Asked);

        api.Failure = null;
        api.Known["VALORANT"] = Sample("516575", "VALORANT");
        await catalog.ResolveAsync(api, ["VALORANT"], TestContext.Current.CancellationToken);
        Assert.NotNull(catalog.BoxArt("VALORANT", 72, 96));
    }

    [Fact]
    public async Task A_game_Twitch_cannot_answer_for_does_not_hold_up_the_others()
    {
        var api = new LookupApi();
        api.Failures["Broken"] = new GqlException("DirectoryPage_Game: service error");
        api.Known["Rust"] = Sample("263490", "Rust");
        var catalog = new GameCatalog(CatalogFile, pause: TimeSpan.Zero);

        await catalog.ResolveAsync(api, ["Broken", "Rust"], TestContext.Current.CancellationToken);
        Assert.Equal(["Broken", "Rust"], api.Asked);
        Assert.NotNull(catalog.BoxArt("Rust", 72, 96));

        // No miss was remembered for the failed one: it is asked again on the next pass.
        await catalog.ResolveAsync(api, ["Broken", "Rust"], TestContext.Current.CancellationToken);
        Assert.Equal(["Broken", "Rust", "Broken"], api.Asked);
    }

    [Theory]
    [InlineData("Fortnite", "fortnite")]
    [InlineData("Pokémon Trading Card Game Live", "pokemon-trading-card-game-live")]
    [InlineData("Tom Clancy's Rainbow Six Siege X", "tom-clancys-rainbow-six-siege-x")]
    [InlineData("PUBG: BATTLEGROUNDS", "pubg-battlegrounds")]
    [InlineData("Counter-Strike", "counter-strike")]
    [InlineData("  Señor  Ñandú — 2 ", "senor-nandu-2")]
    public void A_slug_is_plain_lower_case_ascii_with_single_dashes(string name, string slug)
    {
        Assert.Equal(slug, Game.MakeSlug(name));
    }

    [Fact]
    public void Ignores_a_damaged_file_and_foreign_image_addresses()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CatalogFile)!);
        File.WriteAllText(CatalogFile, "{ not json");
        Assert.Null(new GameCatalog(CatalogFile).BoxArt("Fortnite", 72, 96));

        File.WriteAllText(CatalogFile, """{ "Fortnite": { "id": "1", "art": "https://example.com/a.jpg", "at": "2026-01-01T00:00:00Z" } }""");
        Assert.Null(new GameCatalog(CatalogFile).BoxArt("Fortnite", 72, 96));
    }
}
