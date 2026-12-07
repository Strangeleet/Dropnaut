using System.Text.Json;
using DropPilot.Core.Infra;
using DropPilot.Core.Model;

namespace DropPilot.Core.Twitch;

/// <summary>
/// Box art of games by name, kept on disk. The inventory only describes games that have a
/// campaign right now, so a game the user listed that is between campaigns would have no image.
/// Every game seen in a campaign is remembered here, and the rest are asked for once, slowly.
/// </summary>
public sealed class GameCatalog
{
    /// <summary>How long "Twitch does not know this game" is trusted before asking again.</summary>
    private static readonly TimeSpan MissLifetime = TimeSpan.FromDays(7);

    private readonly string? _path;
    private readonly IActivityLog? _log;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _pause;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">File the catalog is kept in; null keeps it in memory only.</param>
    /// <param name="pause">Wait between two lookups, so a long list never becomes a burst of requests.</param>
    public GameCatalog(string? path = null, IActivityLog? log = null, TimeProvider? clock = null, TimeSpan? pause = null)
    {
        _path = path;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        _pause = pause ?? TimeSpan.FromMilliseconds(700);
        Load();
    }

    /// <summary>A game got its image. Raised on the thread that found it.</summary>
    public event Action? Changed;

    /// <summary>Box art address at the requested size, or null when the game is not known (yet).</summary>
    public string? BoxArt(string name, int width, int height)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(name, out var entry) && entry.BoxArtBaseUrl is not null
                ? new Game(entry.Id ?? string.Empty, name, string.Empty, entry.BoxArtBaseUrl).BoxArt(width, height)
                : null;
        }
    }

    /// <summary>Records the games of the campaigns just loaded. Returns true if anything was new.</summary>
    public bool Remember(IEnumerable<Game> games)
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var game in games)
            {
                if (game.BoxArtBaseUrl is null)
                {
                    continue;
                }

                if (!_entries.TryGetValue(game.Name, out var known) || known.BoxArtBaseUrl != game.BoxArtBaseUrl)
                {
                    _entries[game.Name] = new Entry(game.Id, game.BoxArtBaseUrl, _clock.GetUtcNow());
                    changed = true;
                }
            }
        }

        if (changed)
        {
            Save();
        }

        return changed;
    }

    /// <summary>
    /// Asks Twitch about the games that are still unknown, one at a time. Stops quietly at the
    /// first network problem: the remaining ones are asked for the next time.
    /// </summary>
    public async Task ResolveAsync(ITwitchApi api, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var changed = false;
        try
        {
            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (string.IsNullOrWhiteSpace(name) || !Claim(name))
                {
                    continue;
                }

                try
                {
                    var game = await api.FindGameAsync(name, cancellationToken).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _entries[name] = new Entry(game?.Id, game?.BoxArtBaseUrl, _clock.GetUtcNow());
                    }

                    changed = true;
                    if (game?.BoxArtBaseUrl is not null)
                    {
                        Changed?.Invoke();
                    }
                }
                catch (GqlException exception)
                {
                    // Twitch answered, but not for this game: the others are still worth asking.
                    // Nothing is remembered, so this one is asked again on a later pass.
                    _log?.Debug($"Could not look up the game \"{name}\": {exception.Message}");
                }
                catch (Exception exception) when (exception is TwitchUnavailableException or TwitchAuthException)
                {
                    _log?.Debug($"Stopped looking up games at \"{name}\": {exception.Message}");
                    return;
                }
                finally
                {
                    lock (_gate)
                    {
                        _inFlight.Remove(name);
                    }
                }

                await Task.Delay(_pause, _clock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (changed)
            {
                Save();
            }
        }
    }

    /// <summary>Reserves a name for lookup unless it is already known, recently missed or being asked.</summary>
    private bool Claim(string name)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(name, out var entry) &&
                (entry.BoxArtBaseUrl is not null || _clock.GetUtcNow() - entry.CheckedAt < MissLifetime))
            {
                return false;
            }

            return _inFlight.Add(name);
        }
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            using var stream = File.OpenRead(_path);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = Text(property.Value, "id");
                var art = Text(property.Value, "art");
                var at = property.Value.TryGetProperty("at", out var moment) && moment.TryGetDateTimeOffset(out var parsed)
                    ? parsed
                    : DateTimeOffset.MinValue;
                _entries[property.Name] = new Entry(id, IsImageAddress(art) ? art : null, at);
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // A damaged catalog is only a cache: it is rebuilt as games are seen again.
            _entries.Clear();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                lock (_gate)
                {
                    foreach (var (name, entry) in _entries.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        writer.WriteStartObject(name);
                        if (entry.Id is not null)
                        {
                            writer.WriteString("id", entry.Id);
                        }

                        if (entry.BoxArtBaseUrl is not null)
                        {
                            writer.WriteString("art", entry.BoxArtBaseUrl);
                        }

                        writer.WriteString("at", entry.CheckedAt);
                        writer.WriteEndObject();
                    }
                }

                writer.WriteEndObject();
            }

            if (Path.GetDirectoryName(_path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = _path + ".tmp";
            File.WriteAllBytes(temporary, buffer.ToArray());
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log?.Debug($"Could not save the game catalog: {exception.Message}");
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Only addresses of Twitch's image server are accepted from the file.</summary>
    private static bool IsImageAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".jtvnw.net", StringComparison.OrdinalIgnoreCase);

    private sealed record Entry(string? Id, string? BoxArtBaseUrl, DateTimeOffset CheckedAt);
}
