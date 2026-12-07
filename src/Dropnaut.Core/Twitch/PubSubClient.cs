using System.Buffers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Dropnaut.Core.Infra;

namespace Dropnaut.Core.Twitch;

public interface IRealtimeFeed
{
    event Action<PubSubEvent>? EventReceived;

    event Action<bool>? ConnectionChanged;

    /// <summary>Twitch rejected the token when subscribing to a topic.</summary>
    event Action? AuthorizationRejected;

    bool IsConnected { get; }

    /// <summary>Sets the full set of desired topics; the client works out what to add and remove.</summary>
    void SetTopics(IEnumerable<string> topics);

    /// <summary>Forces a clean reconnect (for example, when progress stops arriving).</summary>
    void RequestReconnect();

    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Real-time connection to Twitch (PubSub over websocket). Keeps a single connection,
/// reconnects on its own with exponential backoff, handles the PING/PONG heartbeat and
/// re-subscribes to every topic after each reconnect.
/// </summary>
public sealed class PubSubClient : IRealtimeFeed
{
    public const int MaxTopics = 50;

    private const int TopicsPerMessage = 20;

    /// <summary>Twitch's messages are a few kilobytes; one beyond this is not one of them.</summary>
    private const int MaxMessageBytes = 1024 * 1024;
    private static readonly Uri Endpoint = new("wss://pubsub-edge.twitch.tv/v1");
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PingInterval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PongTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    private readonly TwitchSession _session;
    private readonly IActivityLog _log;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _desired = new(StringComparer.Ordinal);
    private readonly Channel<Wake> _wake = Channel.CreateBounded<Wake>(
        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private volatile bool _connected;

    public PubSubClient(TwitchSession session, IActivityLog log)
    {
        _session = session;
        _log = log;
    }

    private enum Wake
    {
        TopicsChanged,
        Reconnect,
        Pong,
        ServerReconnect,
    }

    public event Action<PubSubEvent>? EventReceived;

    public event Action<bool>? ConnectionChanged;

    public event Action? AuthorizationRejected;

    public bool IsConnected => _connected;

    public void SetTopics(IEnumerable<string> topics)
    {
        lock (_gate)
        {
            var next = new HashSet<string>(topics, StringComparer.Ordinal);
            if (next.Count > MaxTopics)
            {
                throw new ArgumentException($"A connection supports at most {MaxTopics} topics.", nameof(topics));
            }

            if (next.SetEquals(_desired))
            {
                return;
            }

            _desired.Clear();
            _desired.UnionWith(next);
        }

        _wake.Writer.TryWrite(Wake.TopicsChanged);
    }

    public void RequestReconnect() => _wake.Writer.TryWrite(Wake.Reconnect);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2));
        while (!cancellationToken.IsCancellationRequested)
        {
            var wasConnected = false;
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    connectTimeout.CancelAfter(ConnectTimeout);
                    await socket.ConnectAsync(Endpoint, connectTimeout.Token).ConfigureAwait(false);
                }

                wasConnected = true;
                backoff.Reset();
                SetConnected(true);
                await ServeAsync(socket, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (exception is WebSocketException or IOException or OperationCanceledException or TimeoutException or InvalidOperationException)
            {
                _log.Debug($"Real-time: connection interrupted ({exception.GetType().Name}: {exception.Message}).");
            }
            finally
            {
                SetConnected(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var delay = backoff.Next();
            if (wasConnected || backoff.Attempt > 2)
            {
                _log.Warn($"Real-time connection lost; retrying in {delay.TotalSeconds:0} s.");
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void SetConnected(bool value)
    {
        if (_connected == value)
        {
            return;
        }

        _connected = value;
        ConnectionChanged?.Invoke(value);
    }

    /// <summary>Serves an open connection until it closes, fails or a reconnect is requested.</summary>
    private async Task ServeAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = connection.Token;
        var receive = ReceiveLoopAsync(socket, token);
        try
        {
            // Pending wake-ups belong to the previous connection.
            while (_wake.Reader.TryRead(out _))
            {
            }

            var listening = new HashSet<string>(StringComparer.Ordinal);
            await SyncTopicsAsync(socket, listening, token).ConfigureAwait(false);

            await SendTextAsync(socket, """{"type":"PING"}""", token).ConfigureAwait(false);
            var nextPing = DateTime.UtcNow + Jitter(PingInterval);
            DateTime? pongDeadline = DateTime.UtcNow + PongTimeout;

            // The wake-up read is reused across iterations: the channel allows a single reader.
            Task<Wake>? wakeTask = null;
            while (!token.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                var due = pongDeadline is { } deadline && deadline < nextPing ? deadline : nextPing;
                var wait = due - now;
                if (wait < TimeSpan.Zero)
                {
                    wait = TimeSpan.Zero;
                }

                wakeTask ??= _wake.Reader.ReadAsync(token).AsTask();
                Task finished;
                using (var timer = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    finished = await Task.WhenAny(wakeTask, receive, Task.Delay(wait, timer.Token)).ConfigureAwait(false);
                    await timer.CancelAsync().ConfigureAwait(false);
                }

                if (finished == receive)
                {
                    await receive.ConfigureAwait(false);
                    return;
                }

                if (finished == wakeTask)
                {
                    var wake = await wakeTask.ConfigureAwait(false);
                    wakeTask = null;
                    switch (wake)
                    {
                        case Wake.TopicsChanged:
                            await SyncTopicsAsync(socket, listening, token).ConfigureAwait(false);
                            break;
                        case Wake.Pong:
                            pongDeadline = null;
                            break;
                        case Wake.Reconnect:
                            _log.Debug("Real-time: reconnect requested.");
                            return;
                        case Wake.ServerReconnect:
                            _log.Debug("Real-time: Twitch asked to reconnect.");
                            return;
                    }

                    continue;
                }

                now = DateTime.UtcNow;
                if (pongDeadline is { } limit && now >= limit)
                {
                    _log.Debug("Real-time: the PONG did not arrive in time.");
                    return;
                }

                if (now >= nextPing)
                {
                    await SendTextAsync(socket, """{"type":"PING"}""", token).ConfigureAwait(false);
                    nextPing = now + Jitter(PingInterval);
                    pongDeadline = now + PongTimeout;
                }
            }
        }
        finally
        {
            await connection.CancelAsync().ConfigureAwait(false);
            await receive.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket
                    .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task SyncTopicsAsync(ClientWebSocket socket, HashSet<string> listening, CancellationToken cancellationToken)
    {
        string[] desired;
        lock (_gate)
        {
            desired = [.. _desired];
        }

        var removed = listening.Where(t => Array.IndexOf(desired, t) < 0).ToList();
        var added = desired.Where(t => !listening.Contains(t)).ToList();
        foreach (var chunk in removed.Chunk(TopicsPerMessage))
        {
            await SendTextAsync(socket, BuildTopicsMessage("UNLISTEN", chunk), cancellationToken).ConfigureAwait(false);
            listening.ExceptWith(chunk);
        }

        foreach (var chunk in added.Chunk(TopicsPerMessage))
        {
            await SendTextAsync(socket, BuildTopicsMessage("LISTEN", chunk), cancellationToken).ConfigureAwait(false);
            listening.UnionWith(chunk);
        }
    }

    private string BuildTopicsMessage(string type, string[] topics)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writer.WriteString("nonce", RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 30));
            writer.WriteStartObject("data");
            writer.WriteStartArray("topics");
            foreach (var topic in topics)
            {
                writer.WriteStringValue(topic);
            }

            writer.WriteEndArray();
            writer.WriteString("auth_token", _session.AccessToken);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);
        var bytes = Encoding.UTF8.GetBytes(text);
        await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, timeout.Token).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        var message = new ArrayBufferWriter<byte>(4096);
        try
        {
            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                message.Clear();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    if (message.WrittenCount + result.Count > MaxMessageBytes)
                    {
                        // Ending here drops the connection; the caller opens a new one.
                        _log.Warn("Real-time: a message was too large to be Twitch's; reconnecting.");
                        return;
                    }

                    message.Write(buffer.AsSpan(0, result.Count));
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    HandleFrame(message.WrittenMemory);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void HandleFrame(ReadOnlyMemory<byte> frame)
    {
        try
        {
            using var document = JsonDocument.Parse(frame);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeElement))
            {
                return;
            }

            switch (typeElement.GetString())
            {
                case "PONG":
                    _wake.Writer.TryWrite(Wake.Pong);
                    break;
                case "RECONNECT":
                    _wake.Writer.TryWrite(Wake.ServerReconnect);
                    break;
                case "RESPONSE":
                    if (root.TryGetProperty("error", out var error) && error.GetString() is { Length: > 0 } reason)
                    {
                        _log.Warn($"Real-time: Twitch rejected a subscription ({reason}).");
                        if (reason == "ERR_BADAUTH")
                        {
                            AuthorizationRejected?.Invoke();
                        }
                    }

                    break;
                case "MESSAGE":
                    if (root.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("topic", out var topic) && topic.GetString() is { Length: > 0 } topicName &&
                        data.TryGetProperty("message", out var body) && body.GetString() is { Length: > 0 } text &&
                        PubSubParser.Parse(topicName, text) is { } parsed)
                    {
                        EventReceived?.Invoke(parsed);
                    }

                    break;
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
            // A field with an unexpected type: the message is ignored.
        }
    }

    private static TimeSpan Jitter(TimeSpan interval) =>
        interval + TimeSpan.FromSeconds(Random.Shared.Next(0, 20));
}
