using System.Net;

namespace DropPilot.Core.Twitch;

public enum WatchStatus
{
    /// <summary>The segments were requested: Twitch counts this interval as watched.</summary>
    Ok,

    /// <summary>The channel is no longer streaming.</summary>
    Offline,

    /// <summary>Transient failure; it will be retried on the next cycle.</summary>
    Failed,
}

public readonly record struct WatchResult(WatchStatus Status, int Segments = 0, string? Detail = null);

public interface IStreamWatcher
{
    /// <summary>Runs one "watch" cycle on the channel. Must be called every few seconds.</summary>
    Task<WatchResult> WatchOnceAsync(string channelLogin, CancellationToken cancellationToken);

    /// <summary>Discards the cached playlist so a new one is requested on the next cycle.</summary>
    void Reset();
}

/// <summary>
/// Simulates playback of a stream without downloading video: requests a playback token,
/// gets the lowest-quality HLS playlist and, on each cycle, reads the segment list and sends a
/// HEAD request for every new segment. This is what makes drop progress advance.
/// </summary>
public sealed class StreamWatcher : IStreamWatcher
{
    private const int RememberedSegments = 64;
    private const int MaxStaleCycles = 3;
    private static readonly TimeSpan PlaylistTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan SegmentTimeout = TimeSpan.FromSeconds(8);

    private readonly ITwitchApi _api;
    private readonly TwitchHttp _http;
    private readonly string _userAgent;
    private readonly Queue<string> _seenOrder = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private string? _login;
    private Uri? _playlist;
    private int _staleCycles;
    private bool _resetPending;

    public StreamWatcher(ITwitchApi api, TwitchHttp http, string userAgent)
    {
        _api = api;
        _http = http;
        _userAgent = userAgent;
    }

    /// <summary>May be called from another thread: the discard is applied when the next cycle starts.</summary>
    public void Reset() => Volatile.Write(ref _resetPending, true);

    private void Discard()
    {
        _playlist = null;
        _staleCycles = 0;
        _seen.Clear();
        _seenOrder.Clear();
    }

    public async Task<WatchResult> WatchOnceAsync(string channelLogin, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _resetPending, false) || !string.Equals(_login, channelLogin, StringComparison.Ordinal))
        {
            Discard();
            _login = channelLogin;
        }

        try
        {
            if (_playlist is null)
            {
                var resolved = await ResolvePlaylistAsync(channelLogin, cancellationToken).ConfigureAwait(false);
                if (resolved.Playlist is null)
                {
                    return resolved.Result;
                }

                _playlist = resolved.Playlist;
            }

            return await TouchSegmentsAsync(_playlist, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception) || exception is TwitchUnavailableException or GqlException)
        {
            return new WatchResult(WatchStatus.Failed, Detail: exception.Message);
        }
    }

    private async Task<(Uri? Playlist, WatchResult Result)> ResolvePlaylistAsync(string login, CancellationToken cancellationToken)
    {
        var token = await _api.GetPlaybackTokenAsync(login, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return (null, new WatchResult(WatchStatus.Failed, Detail: "Twitch did not provide the playback token"));
        }

        var master = new Uri(
            $"https://usher.ttvnw.net/api/channel/hls/{Uri.EscapeDataString(login)}.m3u8" +
            $"?sig={Uri.EscapeDataString(token.Signature)}&token={Uri.EscapeDataString(token.Value)}");
        var response = await GetAsync(master, closeConnection: false, cancellationToken).ConfigureAwait(false);
        var text = response.Text;
        if (!HlsPlaylist.LooksLikePlaylist(text))
        {
            var error = HlsPlaylist.TryReadError(text);
            // No master playlist means no stream: 404 is the signal for an offline channel.
            // Any other rejection (expired signature, rate limit...) is treated as transient.
            var status = response.Status == HttpStatusCode.NotFound ? WatchStatus.Offline : WatchStatus.Failed;
            return (null, new WatchResult(status, Detail: error ?? $"HTTP {(int)response.Status} when requesting the stream"));
        }

        var variant = HlsPlaylist.PickLightestVariant(text, master);
        return variant is null
            ? (null, new WatchResult(WatchStatus.Failed, Detail: "the stream offers no quality variants"))
            : (variant, new WatchResult(WatchStatus.Ok));
    }

    private async Task<WatchResult> TouchSegmentsAsync(Uri playlist, CancellationToken cancellationToken)
    {
        // The server drops the connection shortly after serving the playlist; ask it to close it up front.
        var response = await GetAsync(playlist, closeConnection: true, cancellationToken).ConfigureAwait(false);
        if ((int)response.Status >= 400)
        {
            // The playlist no longer exists: either the channel went offline or it expired. A new one is
            // requested on the next cycle; if there is still no stream by then, it is reported as offline.
            Discard();
            return new WatchResult(WatchStatus.Failed, Detail: $"HTTP {(int)response.Status} when reading the segment list");
        }

        var text = response.Text;
        if (!HlsPlaylist.LooksLikePlaylist(text))
        {
            Discard();
            return new WatchResult(WatchStatus.Failed, Detail: HlsPlaylist.TryReadError(text) ?? "unreadable segment list");
        }

        var segments = HlsPlaylist.ParseSegments(text, playlist);
        if (segments.Count == 0)
        {
            return HlsPlaylist.IsEnded(text)
                ? new WatchResult(WatchStatus.Offline, Detail: "the stream ended")
                : new WatchResult(WatchStatus.Failed, Detail: "the playlist contains no segments");
        }

        var touched = 0;
        foreach (var segment in segments)
        {
            var key = segment.AbsoluteUri;
            if (_seen.Contains(key))
            {
                continue;
            }

            using var request = new HttpRequestMessage(HttpMethod.Head, segment);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            var head = await _http.SendAsync(request, SegmentTimeout, cancellationToken).ConfigureAwait(false);
            if (head.Status != HttpStatusCode.OK)
            {
                return new WatchResult(WatchStatus.Failed, touched, $"HTTP {(int)head.Status} when requesting a segment");
            }

            Remember(key);
            touched++;
        }

        if (touched > 0)
        {
            _staleCycles = 0;
            return new WatchResult(WatchStatus.Ok, touched);
        }

        if (HlsPlaylist.IsEnded(text))
        {
            return new WatchResult(WatchStatus.Offline, Detail: "the stream ended");
        }

        // A playlist that does not advance for several cycles means a frozen stream.
        return ++_staleCycles >= MaxStaleCycles
            ? new WatchResult(WatchStatus.Failed, Detail: "the stream is not delivering new segments")
            : new WatchResult(WatchStatus.Ok);
    }

    private void Remember(string key)
    {
        if (_seen.Add(key))
        {
            _seenOrder.Enqueue(key);
            while (_seenOrder.Count > RememberedSegments)
            {
                _seen.Remove(_seenOrder.Dequeue());
            }
        }
    }

    private async Task<HttpResult> GetAsync(Uri uri, bool closeConnection, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (closeConnection)
        {
            request.Headers.ConnectionClose = true;
        }

        return await _http.SendAsync(request, PlaylistTimeout, cancellationToken).ConfigureAwait(false);
    }
}
