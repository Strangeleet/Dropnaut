using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace Dropnaut.Core.Twitch;

/// <summary>An HTTP response that has already been fully read.</summary>
public readonly record struct HttpResult(HttpStatusCode Status, byte[] Body, HttpResponseHeaders? Headers = null)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    public string Text => System.Text.Encoding.UTF8.GetString(Body);
}

/// <summary>
/// Shared HTTP transport. A single instance with reused connections, no cookie jar
/// and a per-request timeout. The access token is only attached to Twitch hosts
/// (see <see cref="Authorize"/>). Answers are read up to a size limit, so that a server
/// cannot fill the memory with one that never ends.
/// </summary>
public sealed class TwitchHttp : IDisposable
{
    /// <summary>Far above anything the app asks for; the largest answers are a few megabytes.</summary>
    public const int DefaultMaxBodyBytes = 32 * 1024 * 1024;

    private static readonly string[] AuthorizedHosts = ["gql.twitch.tv", "id.twitch.tv"];

    private readonly HttpClient _client;
    private readonly int _maxBodyBytes;

    public TwitchHttp(HttpMessageHandler? handler = null, int maxBodyBytes = DefaultMaxBodyBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBodyBytes);
        _maxBodyBytes = maxBodyBytes;
        handler ??= new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 6,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };
        _client = new HttpClient(handler, disposeHandler: true)
        {
            // Each request carries its own timeout; the client's is disabled.
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>
    /// Attaches the token to the request. Throws if the destination is not an authorized Twitch host,
    /// so that a programming error cannot leak the token to third parties.
    /// </summary>
    public static void Authorize(HttpRequestMessage request, string accessToken)
    {
        EnsureAuthorizedHost(request);
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
    }

    /// <summary>
    /// Throws unless the request goes, encrypted, to one of the Twitch hosts that may be given the
    /// token. For the rare request that carries it somewhere other than the usual header.
    /// </summary>
    public static void EnsureAuthorizedHost(HttpRequestMessage request)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no URL.");
        if (uri.Scheme != Uri.UriSchemeHttps || Array.IndexOf(AuthorizedHosts, uri.Host) < 0)
        {
            throw new InvalidOperationException($"The token is not sent to '{uri.Host}': it is not an authorized Twitch host.");
        }
    }

    /// <summary>Sends the request and reads the full body within the timeout.</summary>
    public async Task<HttpResult> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // HTTP/2 whenever the server offers it (unless the request asks to close the connection,
        // which only exists in HTTP/1.1). Besides multiplexing, it avoids a failure observed with
        // Twitch: with HTTP/1.1 over TLS 1.3 the first request on each connection comes back empty.
        if (request.Version == HttpVersion.Version11 && request.Headers.ConnectionClose != true)
        {
            request.Version = HttpVersion.Version20;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            var body = request.Method == HttpMethod.Head
                ? []
                : await ReadBodyAsync(response, linked.Token).ConfigureAwait(false);
            return new HttpResult(response.StatusCode, body, response.Headers);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No response from {request.RequestUri?.Host} within {timeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>
    /// Reads the body, giving up as soon as it goes over the limit. The size is counted as it
    /// arrives (after decompression), since the one the server announces is only its word.
    /// </summary>
    private async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var announced = response.Content.Headers.ContentLength;
        if (announced > _maxBodyBytes)
        {
            throw TooLarge(response);
        }

        var chunk = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var body = new MemoryStream((int)(announced ?? 0));
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > _maxBodyBytes)
                {
                    throw TooLarge(response);
                }

                body.Write(chunk, 0, read);
            }

            return body.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static HttpRequestException TooLarge(HttpResponseMessage response) =>
        new($"The answer from {response.RequestMessage?.RequestUri?.Host} is larger than anything the app expects.");

    /// <summary>Indicates whether the exception is a transient network failure.</summary>
    public static bool IsTransient(Exception exception) =>
        exception is HttpRequestException or TimeoutException or IOException or System.Net.Sockets.SocketException;

    public void Dispose() => _client.Dispose();
}
