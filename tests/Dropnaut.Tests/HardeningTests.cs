using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

/// <summary>What the app does when the other side misbehaves: the secret stays put and nothing grows without end.</summary>
public sealed class HardeningTests
{
    // A made-up value with the same shape as a real one.
    private const string FakeToken = "abcdefghij0123456789klmnopqrst";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://www.twitch.tv/#access_token=" + FakeToken + "&scope=&token_type=bearer")]
    [InlineData("Authorization: OAuth " + FakeToken)]
    [InlineData("authorization: bearer " + FakeToken)]
    [InlineData("{\"type\":\"LISTEN\",\"data\":{\"auth_token\":\"" + FakeToken + "\"}}")]
    [InlineData("{\"auth_token\" : \"" + FakeToken + "\"}")]
    public void Text_shaped_like_a_token_is_masked_even_when_nobody_said_it_was_secret(string text)
    {
        // Nothing has been registered: this is what an error raised before the session is known
        // would go through on its way to a log.
        var masked = new SecretRedactor().Redact(text);

        Assert.DoesNotContain(FakeToken, masked, StringComparison.Ordinal);
        Assert.Contains("[redacted]", masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Session validation returned HTTP 502 from id.twitch.tv/oauth2/validate.")]
    [InlineData("The token expired; OAuth is asking again.")]
    [InlineData("Watching somechannel0123456789abcdef for the token of appreciation drop.")]
    public void Ordinary_text_is_left_as_it_is(string text) => Assert.Equal(text, new SecretRedactor().Redact(text));

    [Fact]
    public async Task An_answer_larger_than_the_limit_is_given_up_on()
    {
        // Whether the server announces the size...
        using var announced = new TwitchHttp(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4096]) }),
            maxBodyBytes: 1024);
        using var first = new HttpRequestMessage(HttpMethod.Get, "https://gql.twitch.tv/gql");
        await Assert.ThrowsAsync<HttpRequestException>(() => announced.SendAsync(first, TimeSpan.FromSeconds(5), Token));

        // ...or just keeps sending.
        using var unannounced = new TwitchHttp(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(4096) }),
            maxBodyBytes: 1024);
        using var second = new HttpRequestMessage(HttpMethod.Get, "https://gql.twitch.tv/gql");
        await Assert.ThrowsAsync<HttpRequestException>(() => unannounced.SendAsync(second, TimeSpan.FromSeconds(5), Token));
    }

    [Fact]
    public async Task An_answer_within_the_limit_is_read_whole()
    {
        using var http = new TwitchHttp(
            new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(1024) }),
            maxBodyBytes: 1024);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gql.twitch.tv/gql");

        var result = await http.SendAsync(request, TimeSpan.FromSeconds(5), Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1024, result.Body.Length);
        Assert.All(result.Body, static value => Assert.Equal((byte)'x', value));
    }

    [Fact]
    public async Task The_token_does_not_follow_a_redirect_to_another_server()
    {
        // Twitch's hosts do not redirect the requests that carry the token. If one ever did,
        // the token has to stay behind: this goes through the real transport to make sure.
        using var elsewhere = new OneShotServer(_ => "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok", Token);
        using var twitch = new OneShotServer(
            _ => $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{elsewhere.Port}/landing\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            Token);
        using var http = new TwitchHttp();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{twitch.Port}/start");
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", FakeToken);

        var result = await http.SendAsync(request, TimeSpan.FromSeconds(10), Token);

        Assert.Equal("ok", result.Text);
        Assert.Contains(FakeToken, await twitch.Received, StringComparison.Ordinal);
        var landed = await elsewhere.Received;
        Assert.StartsWith("GET /landing", landed, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeToken, landed, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", landed, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_token_is_only_ever_addressed_to_Twitchs_own_hosts()
    {
        foreach (var address in new[]
                 {
                     "https://gql.twitch.tv.evil.example/gql",
                     "https://evil.example/gql.twitch.tv",
                     "https://www.twitch.tv/",
                     "http://id.twitch.tv/oauth2/revoke",
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address);
            Assert.Throws<InvalidOperationException>(() => TwitchHttp.EnsureAuthorizedHost(request));
            Assert.Throws<InvalidOperationException>(() => TwitchHttp.Authorize(request, FakeToken));
            Assert.Null(request.Headers.Authorization);
        }

        using var allowed = new HttpRequestMessage(HttpMethod.Post, "https://id.twitch.tv/oauth2/revoke");
        TwitchHttp.EnsureAuthorizedHost(allowed);
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }

    /// <summary>A body whose size is not known until it has all been sent.</summary>
    private sealed class UnsizedContent(int bytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var block = new byte[bytes];
            Array.Fill(block, (byte)'x');
            await stream.WriteAsync(block);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A server on this computer that takes one request, answers it and remembers what it was sent.</summary>
    private sealed class OneShotServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public OneShotServer(Func<string, string> respond, CancellationToken cancellationToken)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Received = ServeAsync(respond, cancellationToken);
        }

        public int Port { get; }

        /// <summary>The request line and headers it was sent.</summary>
        public Task<string> Received { get; }

        public void Dispose() => _listener.Stop();

        private async Task<string> ServeAsync(Func<string, string> respond, CancellationToken cancellationToken)
        {
            using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            var buffer = new byte[8192];
            var head = new StringBuilder();
            while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                head.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(respond(head.ToString())), cancellationToken);
            await stream.FlushAsync(cancellationToken);
            return head.ToString();
        }
    }
}
