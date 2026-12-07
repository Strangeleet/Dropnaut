using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DropPilot.Core.Infra;

namespace DropPilot.Core.Twitch;

/// <summary>How to treat a GQL response after inspecting its errors.</summary>
public enum GqlVerdictKind
{
    Ok,

    /// <summary>Transient error on Twitch's side: retry with an increasing delay.</summary>
    Retry,

    /// <summary>Error that usually resolves itself, but is only worth a single retry.</summary>
    RetryOnce,

    Unauthorized,
    Fatal,
}

public readonly record struct GqlVerdict(GqlVerdictKind Kind, string? Message = null)
{
    public static GqlVerdict Ok { get; } = new(GqlVerdictKind.Ok);
}

/// <summary>
/// Client for Twitch's GQL API: throttles the request rate, retries transient failures a
/// bounded number of times and classifies errors. It never retries forever: if Twitch does
/// not respond, it throws <see cref="TwitchUnavailableException"/> and the caller decides.
/// </summary>
public sealed class GqlClient
{
    public const int MaxBatchSize = 20;

    private const int MaxAttempts = 5;
    private static readonly Uri Endpoint = new("https://gql.twitch.tv/gql");
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SingleRetryDelay = TimeSpan.FromSeconds(5);

    private readonly TwitchHttp _http;
    private readonly TwitchSession _session;
    private readonly RateGate _gate;

    public GqlClient(TwitchHttp http, TwitchSession session, RateGate? gate = null)
    {
        _http = http;
        _session = session;
        // Twitch cuts you off abruptly if its limit is exceeded; 5 requests per second is a safe margin.
        _gate = gate ?? new RateGate(5, TimeSpan.FromSeconds(1));
    }

    public async Task<T?> QueryAsync<T>(GqlOperation operation, JsonTypeInfo<T> dataType, CancellationToken cancellationToken)
        where T : class
    {
        using var document = await ExecuteAsync([operation], batch: false, cancellationToken).ConfigureAwait(false);
        return ReadData(document.RootElement, dataType);
    }

    /// <summary>Runs several operations in batches; the result preserves the input order.</summary>
    public async Task<T?[]> QueryManyAsync<T>(IReadOnlyList<GqlOperation> operations, JsonTypeInfo<T> dataType, CancellationToken cancellationToken)
        where T : class
    {
        var results = new T?[operations.Count];
        for (var offset = 0; offset < operations.Count; offset += MaxBatchSize)
        {
            var size = Math.Min(MaxBatchSize, operations.Count - offset);
            var slice = new GqlOperation[size];
            for (var i = 0; i < size; i++)
            {
                slice[i] = operations[offset + i];
            }

            using var document = await ExecuteAsync(slice, batch: true, cancellationToken).ConfigureAwait(false);
            var index = offset;
            foreach (var envelope in document.RootElement.EnumerateArray())
            {
                if (index >= offset + size)
                {
                    break;
                }

                results[index++] = ReadData(envelope, dataType);
            }
        }

        return results;
    }

    private static T? ReadData<T>(JsonElement envelope, JsonTypeInfo<T> dataType)
        where T : class
    {
        if (envelope.ValueKind != JsonValueKind.Object ||
            !envelope.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return data.Deserialize(dataType);
        }
        catch (JsonException exception)
        {
            throw new GqlException("Twitch returned data in an unexpected format.", exception);
        }
    }

    private async Task<JsonDocument> ExecuteAsync(IReadOnlyList<GqlOperation> operations, bool batch, CancellationToken cancellationToken)
    {
        var payload = Serialize(operations, batch);
        var backoff = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20));
        var singleRetryAvailable = true;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            HttpResult result;
            try
            {
                using var request = BuildRequest(payload);
                result = await _http.SendAsync(request, AttemptTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (TwitchHttp.IsTransient(exception))
            {
                lastError = exception;
                await DelayAsync(backoff.Next(), attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (result.Status == HttpStatusCode.Unauthorized)
            {
                throw new TwitchAuthException("Twitch rejected the access token.");
            }

            if ((int)result.Status >= 500 || result.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout)
            {
                lastError = new TwitchUnavailableException($"Twitch responded with HTTP {(int)result.Status}.");
                await DelayAsync(backoff.Next(), attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(result.Body);
            }
            catch (JsonException exception)
            {
                lastError = exception;
                await DelayAsync(backoff.Next(), attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var verdict = Inspect(document.RootElement, batch);
            if (verdict.Kind == GqlVerdictKind.Ok)
            {
                return document;
            }

            document.Dispose();
            var description = $"{operations[0].Name}: {verdict.Message}";
            switch (verdict.Kind)
            {
                case GqlVerdictKind.Unauthorized:
                    throw new TwitchAuthException(description);
                case GqlVerdictKind.Fatal:
                    throw new GqlException(description);
                case GqlVerdictKind.RetryOnce when !singleRetryAvailable:
                    throw new GqlException(description);
                case GqlVerdictKind.RetryOnce:
                    singleRetryAvailable = false;
                    lastError = new GqlException(description);
                    var wait = backoff.Next();
                    await DelayAsync(wait < SingleRetryDelay ? SingleRetryDelay : wait, attempt, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    lastError = new GqlException(description);
                    await DelayAsync(backoff.Next(), attempt, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        throw new TwitchUnavailableException(
            $"Twitch did not respond to '{operations[0].Name}' after {MaxAttempts} attempts.", lastError);
    }

    private static Task DelayAsync(TimeSpan delay, int attempt, CancellationToken cancellationToken) =>
        attempt >= MaxAttempts ? Task.CompletedTask : Task.Delay(delay, cancellationToken);

    private HttpRequestMessage BuildRequest(byte[] payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new ByteArrayContent(payload),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var headers = request.Headers;
        headers.TryAddWithoutValidation("Accept", "*/*");
        headers.TryAddWithoutValidation("Accept-Language", "en-US");
        headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        headers.TryAddWithoutValidation("Pragma", "no-cache");
        headers.TryAddWithoutValidation("Client-Id", _session.Profile.ClientId);
        headers.TryAddWithoutValidation("Client-Session-Id", _session.ClientSessionId);
        headers.TryAddWithoutValidation("X-Device-Id", _session.DeviceId);
        headers.TryAddWithoutValidation("Origin", _session.Profile.Origin);
        headers.TryAddWithoutValidation("Referer", _session.Profile.Origin);
        headers.TryAddWithoutValidation("User-Agent", _session.UserAgent);
        TwitchHttp.Authorize(request, _session.AccessToken);
        return request;
    }

    internal static byte[] Serialize(IReadOnlyList<GqlOperation> operations, bool batch)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (batch)
            {
                writer.WriteStartArray();
                foreach (var operation in operations)
                {
                    operation.WriteTo(writer);
                }

                writer.WriteEndArray();
            }
            else
            {
                operations[0].WriteTo(writer);
            }
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Classifies a response (single object or batch) by the errors it contains.</summary>
    public static GqlVerdict Inspect(JsonElement root, bool batch)
    {
        if (batch)
        {
            if (root.ValueKind != JsonValueKind.Array)
            {
                // A batch rejected as a whole arrives as a single error object.
                return root.ValueKind == JsonValueKind.Object
                    ? InspectEnvelope(root)
                    : new GqlVerdict(GqlVerdictKind.Retry, "batch response is not an array");
            }

            foreach (var envelope in root.EnumerateArray())
            {
                var verdict = InspectEnvelope(envelope);
                if (verdict.Kind != GqlVerdictKind.Ok)
                {
                    return verdict;
                }
            }

            return GqlVerdict.Ok;
        }

        return InspectEnvelope(root);
    }

    private static GqlVerdict InspectEnvelope(JsonElement envelope)
    {
        if (envelope.ValueKind != JsonValueKind.Object)
        {
            return new GqlVerdict(GqlVerdictKind.Retry, "response is not an object");
        }

        if (envelope.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            var retry = false;
            var retryOnce = false;
            string? fatal = null;
            foreach (var error in errors.EnumerateArray())
            {
                var message = error.ValueKind == JsonValueKind.Object &&
                              error.TryGetProperty("message", out var messageElement) &&
                              messageElement.ValueKind == JsonValueKind.String
                    ? messageElement.GetString() ?? string.Empty
                    : string.Empty;
                switch (message)
                {
                    case "service timeout":
                    case "request cancelled":
                    case "service unavailable":
                    case "context deadline exceeded":
                        retry = true;
                        break;
                    case "service error":
                    case "PersistedQueryNotFound":
                        retryOnce = true;
                        break;
                    case "server error":
                        // Partial failure: the affected field arrives null and the rest of the data is valid.
                        break;
                    default:
                        fatal ??= message.Length == 0 ? "error without a message" : message;
                        break;
                }
            }

            if (retry)
            {
                return new GqlVerdict(GqlVerdictKind.Retry, "temporary service error");
            }

            if (retryOnce)
            {
                return new GqlVerdict(GqlVerdictKind.RetryOnce, "service error");
            }

            if (fatal is not null)
            {
                return new GqlVerdict(GqlVerdictKind.Fatal, fatal);
            }
        }

        if (envelope.TryGetProperty("error", out var topError) && topError.ValueKind == JsonValueKind.String)
        {
            var status = envelope.TryGetProperty("status", out var statusElement) && statusElement.TryGetInt32(out var code) ? code : 0;
            var text = envelope.TryGetProperty("message", out var topMessage) && topMessage.ValueKind == JsonValueKind.String
                ? $"{topError.GetString()}: {topMessage.GetString()}"
                : topError.GetString();
            return new GqlVerdict(status == 401 ? GqlVerdictKind.Unauthorized : GqlVerdictKind.Fatal, text);
        }

        if (!envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return new GqlVerdict(GqlVerdictKind.Retry, "response without data");
        }

        // Twitch sometimes replies with an empty "data" (seen on the first request of a freshly
        // opened connection). It is not a valid response for any operation: retry.
        using var fields = data.EnumerateObject();
        return fields.MoveNext()
            ? GqlVerdict.Ok
            : new GqlVerdict(GqlVerdictKind.Retry, "empty response");
    }
}
