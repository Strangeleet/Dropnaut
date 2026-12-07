using System.Net;
using System.Text;
using System.Text.Json;
using Dropnaut.Core.Auth;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

/// <summary>Signing in with a code, and what becomes of the session afterwards.</summary>
public sealed class SignInTests : IDisposable
{
    // Made-up values with the same shape as real ones.
    private const string FakeToken = "abcdefghij0123456789klmnopqrst";
    private const string NewToken = "zyxwvutsrq9876543210ponmlkjihg";
    private const string FakeRenewalKey = "renewalkey0123456789abcdefghijklmnopqrstuvwxyz0123";
    private const string NewRenewalKey = "anotherkey9876543210zyxwvutsrqponmlkjihgfedcba9876";
    private const string FakeDevice = "0123456789abcdef0123456789abcdef";
    private const string FakeDeviceCode = "0123456789abcdefghij0123456789abcdefghij";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dropnaut-tests-" + Guid.NewGuid().ToString("N"));

    public SignInTests() => Directory.CreateDirectory(_directory);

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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sign_in_code_comes_with_the_page_that_already_carries_it()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, $$"""
            {"device_code":"{{FakeDeviceCode}}","expires_in":1800,"interval":5,"user_code":"ABCDEFGH","verification_uri":"https://www.twitch.tv/activate"}
            """));
        using var http = new TwitchHttp(handler);

        var code = await new CodeLogin(http).RequestCodeAsync(ClientProfile.Tv, Token);

        Assert.NotNull(code);
        Assert.Equal("ABCDEFGH", code.UserCode);
        Assert.Equal(FakeDeviceCode, code.DeviceCode);
        Assert.Equal("https://www.twitch.tv/activate?device-code=ABCDEFGH", code.Page.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(5), code.Interval);
        Assert.Equal(TimeSpan.FromMinutes(30), code.Lifetime);

        var sent = Assert.Single(handler.Sent);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://id.twitch.tv/oauth2/device", sent.Uri);
        Assert.Contains("client_id=" + ClientProfile.Tv.ClientId, sent.Body, StringComparison.Ordinal);
        Assert.Null(sent.Authorization);
    }

    [Fact]
    public async Task A_client_that_gets_no_codes_from_Twitch_yields_none()
    {
        using var http = new TwitchHttp(new StubHandler(_ => Json(HttpStatusCode.BadRequest, """{"status":400,"message":"invalid client"}""")));

        Assert.Null(await new CodeLogin(http).RequestCodeAsync(ClientProfile.AndroidApp, Token));
    }

    [Fact]
    public async Task Asking_for_a_code_without_a_connection_is_not_taken_for_a_refusal()
    {
        using var down = new TwitchHttp(new StubHandler(_ => throw new HttpRequestException("no route")));
        await Assert.ThrowsAsync<TwitchUnavailableException>(() => new CodeLogin(down).RequestCodeAsync(ClientProfile.Tv, Token));

        foreach (var status in new[] { HttpStatusCode.BadGateway, HttpStatusCode.TooManyRequests })
        {
            using var failing = new TwitchHttp(new StubHandler(_ => Json(status, "{}")));
            await Assert.ThrowsAsync<TwitchUnavailableException>(() => new CodeLogin(failing).RequestCodeAsync(ClientProfile.Tv, Token));
        }
    }

    [Theory]
    [InlineData("https://www.twitch.tv/activate", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("https://www.twitch.tv/activate?public=true", "https://www.twitch.tv/activate?public=true&device-code=ABCDEFGH")]
    [InlineData("https://www.twitch.tv/activate?device-code=ABCDEFGH", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("https://twitch.tv/activate", "https://twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("http://www.twitch.tv/activate", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("https://twitch.tv.example.com/activate", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("https://nottwitch.tv/activate", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("file:///C:/Windows/System32/calc.exe", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData("not an address", "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    [InlineData(null, "https://www.twitch.tv/activate?device-code=ABCDEFGH")]
    public void The_page_that_gets_opened_is_always_one_of_Twitch(string? given, string expected)
    {
        Assert.Equal(expected, CodeLogin.BuildPage(given, "ABCDEFGH").AbsoluteUri);
    }

    [Fact]
    public void A_code_with_odd_characters_cannot_change_the_address()
    {
        var page = CodeLogin.BuildPage("https://www.twitch.tv/activate", "AB&next=https://example.com/#x");

        Assert.Equal("www.twitch.tv", page.Host);
        Assert.Equal("/activate", page.AbsolutePath);
        Assert.Equal(string.Empty, page.Fragment);
        Assert.DoesNotContain("&next=", page.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waiting_goes_on_while_the_code_is_pending_and_ends_with_the_session()
    {
        var answers = new Queue<HttpResponseMessage>(
        [
            Json(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}"""),
            Json(HttpStatusCode.BadRequest, """{"status":400,"message":"slow_down"}"""),
            Json(HttpStatusCode.ServiceUnavailable, "{}"),
            Json(HttpStatusCode.OK, $$"""{"access_token":"{{FakeToken}}","refresh_token":"{{FakeRenewalKey}}","expires_in":14000,"scope":[],"token_type":"bearer"}"""),
        ]);
        var handler = new StubHandler(_ => answers.Dequeue());
        using var http = new TwitchHttp(handler);
        var waits = new List<TimeSpan>();
        var login = new CodeLogin(http, clock: null, (delay, _) =>
        {
            waits.Add(delay);
            return Task.CompletedTask;
        });

        var result = await login.WaitAsync(ClientProfile.Tv, Code(), Token);

        Assert.Equal(CodeLoginStatus.Success, result.Status);
        Assert.Equal(FakeToken, result.AccessToken);
        Assert.Equal(FakeRenewalKey, result.RefreshToken);

        // Twitch is never asked before the pause it sets, and asking too often lengthens it.
        Assert.Equal([5, 5, 10, 10], waits.Select(wait => (int)wait.TotalSeconds));
        Assert.All(handler.Sent, sent =>
        {
            Assert.Equal("https://id.twitch.tv/oauth2/token", sent.Uri);
            Assert.Contains("device_code=" + FakeDeviceCode, sent.Body, StringComparison.Ordinal);
            Assert.Contains("client_id=" + ClientProfile.Tv.ClientId, sent.Body, StringComparison.Ordinal);
            Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code", sent.Body, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Waiting_survives_a_connection_that_drops()
    {
        var calls = 0;
        using var http = new TwitchHttp(new StubHandler(_ => ++calls < 3
            ? throw new HttpRequestException("no route")
            : Json(HttpStatusCode.OK, $$"""{"access_token":"{{FakeToken}}"}""")));
        var login = new CodeLogin(http, clock: null, (_, _) => Task.CompletedTask);

        var result = await login.WaitAsync(ClientProfile.Tv, Code(), Token);

        Assert.Equal(CodeLoginStatus.Success, result.Status);
        Assert.Null(result.RefreshToken);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task A_code_nobody_approves_expires_without_asking_Twitch_any_longer()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest, """{"status":400,"message":"authorization_pending"}"""));
        using var http = new TwitchHttp(handler);
        var clock = new MovableClock(new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero));
        var login = new CodeLogin(http, clock, (delay, _) =>
        {
            clock.Advance(delay);
            return Task.CompletedTask;
        });

        var result = await login.WaitAsync(ClientProfile.Tv, Code(lifetime: TimeSpan.FromSeconds(20)), Token);

        Assert.Equal(CodeLoginStatus.Expired, result.Status);
        Assert.Equal(3, handler.Sent.Count);
    }

    [Theory]
    [InlineData("""{"status":400,"message":"device code expired"}""", CodeLoginStatus.Expired)]
    [InlineData("""{"error":"expired_token"}""", CodeLoginStatus.Expired)]
    [InlineData("""{"status":400,"message":"invalid device code"}""", CodeLoginStatus.Rejected)]
    [InlineData("""{"error":"access_denied"}""", CodeLoginStatus.Rejected)]
    [InlineData("not json", CodeLoginStatus.Rejected)]
    public async Task A_code_Twitch_no_longer_takes_ends_the_wait(string body, CodeLoginStatus expected)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest, body));
        using var http = new TwitchHttp(handler);
        var login = new CodeLogin(http, clock: null, (_, _) => Task.CompletedTask);

        var result = await login.WaitAsync(ClientProfile.Tv, Code(), Token);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.AccessToken);
        Assert.Single(handler.Sent);
    }

    [Fact]
    public async Task Cancelling_stops_the_wait()
    {
        using var http = new TwitchHttp(new StubHandler(_ => Json(HttpStatusCode.BadRequest, """{"message":"authorization_pending"}""")));
        using var cancellation = new CancellationTokenSource();
        var asked = 0;
        var login = new CodeLogin(http, clock: null, (_, cancellationToken) =>
        {
            if (++asked == 3)
            {
                cancellation.Cancel();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login.WaitAsync(ClientProfile.Tv, Code(), cancellation.Token));
    }

    [Theory]
    [InlineData("""{"Browser":"Edg/140.0","webSocketDebuggerUrl":"ws://127.0.0.1:50123/devtools/browser/0f1e2d3c"}""", true)]
    [InlineData("""{"webSocketDebuggerUrl":"ws://localhost:50123/devtools/browser/0f1e2d3c"}""", true)]
    [InlineData("""{"webSocketDebuggerUrl":"ws://127.0.0.1:50124/devtools/browser/0f1e2d3c"}""", false)]
    [InlineData("""{"webSocketDebuggerUrl":"ws://example.com:50123/devtools/browser/0f1e2d3c"}""", false)]
    [InlineData("""{"webSocketDebuggerUrl":"wss://127.0.0.1:50123/devtools/browser/0f1e2d3c"}""", false)]
    [InlineData("""{"webSocketDebuggerUrl":"http://127.0.0.1:50123/devtools/browser/0f1e2d3c"}""", false)]
    [InlineData("""{"webSocketDebuggerUrl":"devtools/browser/0f1e2d3c"}""", false)]
    [InlineData("""{"webSocketDebuggerUrl":42}""", false)]
    [InlineData("""{"Browser":"Edg/140.0"}""", false)]
    [InlineData("[]", false)]
    public void The_sign_in_window_is_only_told_to_close_on_this_computer_and_on_its_own_port(string version, bool usable)
    {
        using var document = JsonDocument.Parse(version);

        var address = BrowserLogin.ControlAddress(document.RootElement, 50123);

        Assert.Equal(usable, address is not null);
    }

    [Fact]
    public void Every_known_client_is_found_by_its_id_and_no_other()
    {
        Assert.Same(ClientProfile.AndroidApp, ClientProfile.Find(ClientProfile.AndroidApp.ClientId));
        Assert.Same(ClientProfile.Tv, ClientProfile.Find(ClientProfile.Tv.ClientId));
        Assert.Null(ClientProfile.Find("someotherclientid0123456789abc"));
        Assert.Null(ClientProfile.Find(ClientProfile.Tv.ClientId.ToUpperInvariant()));
        Assert.Null(ClientProfile.Find(null));
        Assert.Equal(ClientProfile.Known.Count, ClientProfile.Known.Select(profile => profile.ClientId).Distinct().Count());
    }

    [Fact]
    public async Task A_session_obtained_with_a_code_works_under_the_identity_it_was_issued_for()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Validation(ClientProfile.Tv.ClientId)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var (manager, store, _) = Manager(handler);

        var result = await manager.AcceptTokenAsync(FakeToken, Token, FakeRenewalKey);

        Assert.Equal(SessionOutcome.Ready, result.Outcome);
        Assert.Same(ClientProfile.Tv, result.Session!.Profile);
        Assert.Equal("someone", result.Session.Login);
        Assert.Contains(result.Session.UserAgent, ClientProfile.Tv.UserAgents);

        var stored = store.Load();
        Assert.NotNull(stored);
        Assert.Equal(FakeToken, stored.AccessToken);
        Assert.Equal(FakeRenewalKey, stored.RefreshToken);
        Assert.Equal(ClientProfile.Tv.ClientId, stored.ClientId);

        // Nothing readable on disk: neither the session nor the key that renews it.
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_directory, "session.bin")));
        Assert.DoesNotContain(FakeToken, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeRenewalKey, raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_of_a_client_the_app_cannot_pass_for_is_not_taken()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Validation("someotherclientid0123456789abc")
            : new HttpResponseMessage(HttpStatusCode.OK));
        var (manager, store, _) = Manager(handler);

        var result = await manager.AcceptTokenAsync(FakeToken, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(SessionProblem.WrongClient, result.Problem);
        Assert.Null(store.Load());
    }

    [Fact]
    public async Task A_session_that_ran_out_is_renewed_with_its_key()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/oauth2/validate" => request.Headers.Authorization?.Parameter == NewToken
                ? Validation(ClientProfile.Tv.ClientId)
                : Json(HttpStatusCode.Unauthorized, """{"status":401,"message":"invalid access token"}"""),
            "/oauth2/token" => Json(HttpStatusCode.OK, $$"""{"access_token":"{{NewToken}}","refresh_token":"{{NewRenewalKey}}","expires_in":14000}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var (manager, store, log) = Manager(handler);
        Save(store, ClientProfile.Tv.ClientId, FakeRenewalKey);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.Ready, result.Outcome);
        Assert.Equal(NewToken, result.Session!.AccessToken);
        Assert.Equal(FakeDevice, result.Session.DeviceId);
        Assert.Same(ClientProfile.Tv, result.Session.Profile);

        var renewal = Assert.Single(handler.Sent, sent => sent.Uri == "https://id.twitch.tv/oauth2/token");
        Assert.Contains("grant_type=refresh_token", renewal.Body, StringComparison.Ordinal);
        Assert.Contains("refresh_token=" + FakeRenewalKey, renewal.Body, StringComparison.Ordinal);
        Assert.Contains("client_id=" + ClientProfile.Tv.ClientId, renewal.Body, StringComparison.Ordinal);

        var stored = store.Load();
        Assert.Equal(NewToken, stored!.AccessToken);
        Assert.Equal(NewRenewalKey, stored.RefreshToken);

        // The log tells what happened without a trace of any of the four secrets.
        var lines = string.Join('\n', log.Snapshot().Select(ActivityLog.FormatLine));
        Assert.Contains("renewed", lines, StringComparison.Ordinal);
        foreach (var secret in new[] { FakeToken, NewToken, FakeRenewalKey, NewRenewalKey })
        {
            Assert.DoesNotContain(secret, lines, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_renewal_keeps_the_old_key_when_Twitch_sends_no_new_one()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/oauth2/validate" => request.Headers.Authorization?.Parameter == NewToken
                ? Validation(ClientProfile.Tv.ClientId)
                : Json(HttpStatusCode.Unauthorized, "{}"),
            _ => Json(HttpStatusCode.OK, $$"""{"access_token":"{{NewToken}}"}"""),
        });
        var (manager, store, _) = Manager(handler);
        Save(store, ClientProfile.Tv.ClientId, FakeRenewalKey);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.Ready, result.Outcome);
        Assert.Equal(FakeRenewalKey, store.Load()!.RefreshToken);
    }

    [Fact]
    public async Task A_session_whose_key_Twitch_no_longer_takes_needs_a_new_sign_in()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Json(HttpStatusCode.Unauthorized, "{}")
            : Json(HttpStatusCode.BadRequest, """{"status":400,"message":"Invalid refresh token"}"""));
        var (manager, store, _) = Manager(handler);
        Save(store, ClientProfile.Tv.ClientId, FakeRenewalKey);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(SessionProblem.NoSession, result.Problem);
    }

    [Fact]
    public async Task A_renewal_that_cannot_reach_Twitch_keeps_the_session_for_later()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Json(HttpStatusCode.Unauthorized, "{}")
            : throw new HttpRequestException("no route"));
        var (manager, store, _) = Manager(handler);
        Save(store, ClientProfile.Tv.ClientId, FakeRenewalKey);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.Offline, result.Outcome);
        Assert.Equal(FakeToken, store.Load()!.AccessToken);
    }

    [Fact]
    public async Task Being_told_to_slow_down_does_not_end_the_session()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Json(HttpStatusCode.Unauthorized, "{}")
            : Json(HttpStatusCode.TooManyRequests, "{}"));
        var (manager, store, _) = Manager(handler);
        Save(store, ClientProfile.Tv.ClientId, FakeRenewalKey);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.Offline, result.Outcome);
        Assert.Equal(FakeRenewalKey, store.Load()!.RefreshToken);
    }

    [Fact]
    public async Task A_session_saved_without_a_key_is_never_sent_for_renewal()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Unauthorized, "{}"));
        var (manager, store, _) = Manager(handler);
        Save(store, clientId: null, renewalKey: null);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.All(handler.Sent, sent => Assert.Equal("https://id.twitch.tv/oauth2/validate", sent.Uri));
    }

    private (SessionManager Manager, SessionStore Store, ActivityLog Log) Manager(StubHandler handler)
    {
        var redactor = new SecretRedactor();
        var log = new ActivityLog(redactor: redactor);
        var store = new SessionStore(Path.Combine(_directory, "session.bin"));
        return (new SessionManager(store, new AuthApi(new TwitchHttp(handler)), log, redactor), store, log);
    }

    private static void Save(SessionStore store, string? clientId, string? renewalKey) => store.Save(new StoredSession
    {
        AccessToken = FakeToken,
        DeviceId = FakeDevice,
        UserId = "123456",
        Login = "someone",
        ClientId = clientId,
        RefreshToken = renewalKey,
        SavedAt = DateTimeOffset.UtcNow,
    });

    private static SignInCode Code(TimeSpan? lifetime = null) => new(
        "ABCDEFGH",
        new Uri("https://www.twitch.tv/activate?device-code=ABCDEFGH"),
        FakeDeviceCode,
        TimeSpan.FromSeconds(5),
        lifetime ?? TimeSpan.FromMinutes(30));

    private static HttpResponseMessage Validation(string clientId) => Json(
        HttpStatusCode.OK,
        $$"""{"client_id":"{{clientId}}","login":"someone","scopes":[],"user_id":"123456","expires_in":5184000}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>What a request looked like when it left: its body is gone once it has been sent.</summary>
    private sealed record SentRequest(HttpMethod Method, string Uri, string Body, string? Authorization);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Sent.Add(new SentRequest(request.Method, request.RequestUri!.AbsoluteUri, body, request.Headers.Authorization?.Parameter));
            return respond(request);
        }
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
