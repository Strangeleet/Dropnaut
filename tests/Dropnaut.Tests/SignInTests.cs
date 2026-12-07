using System.Net;
using System.Text;
using System.Text.Json;
using Dropnaut.Core.Auth;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

/// <summary>What becomes of a session after Twitch has been asked about it, and the sign-in window's own port.</summary>
public sealed class SignInTests : IDisposable
{
    // Made-up values with the same shape as real ones.
    private const string FakeToken = "abcdefghij0123456789klmnopqrst";
    private const string FakeDevice = "0123456789abcdef0123456789abcdef";

    // A client of Twitch's own that is not shown the drop campaigns.
    private const string OtherClient = "someotherclientid0123456789abc";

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
    public void The_sign_in_in_the_persons_own_browser_starts_on_Twitchs_own_address_and_ends_on_its_site()
    {
        var start = TabLogin.BuildStartUri(ClientProfile.AndroidApp);

        Assert.Equal("https", start.Scheme);
        Assert.Equal("id.twitch.tv", start.Host);
        Assert.Equal("/oauth2/authorize", start.AbsolutePath);
        Assert.Contains("client_id=" + ClientProfile.AndroidApp.ClientId, start.Query, StringComparison.Ordinal);
        Assert.Contains("redirect_uri=https%3A%2F%2Fwww.twitch.tv%2F", start.Query, StringComparison.Ordinal);
        Assert.Contains("response_type=token", start.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://www.twitch.tv/#access_token=" + FakeToken + "&scope=&token_type=bearer")]
    [InlineData("https://www.twitch.tv/#access_token=" + FakeToken)]
    [InlineData("  https://www.twitch.tv/#access_token=" + FakeToken + "&scope=&token_type=bearer\r\n")]
    [InlineData("www.twitch.tv/#access_token=" + FakeToken + "&scope=&token_type=bearer")]
    [InlineData("twitch.tv/#access_token=" + FakeToken + "&scope=")]
    [InlineData("HTTPS://WWW.TWITCH.TV/#access_token=" + FakeToken)]
    [InlineData("https://www.twitch.tv/#scope=&token_type=bearer&access_token=" + FakeToken)]
    public void The_address_the_sign_in_ends_on_gives_the_session_as_the_person_copies_it(string copied)
    {
        Assert.Equal(FakeToken, TabLogin.ExtractToken(copied, ClientProfile.AndroidApp));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://www.twitch.tv/")]
    [InlineData("https://www.twitch.tv/directory")]
    [InlineData("https://www.twitch.tv/#access_token=")]
    [InlineData("https://www.twitch.tv/?access_token=" + FakeToken)]
    [InlineData("http://www.twitch.tv/#access_token=" + FakeToken)]
    [InlineData("https://example.com/#access_token=" + FakeToken)]
    [InlineData("https://www.twitch.tv.example.com/#access_token=" + FakeToken)]
    [InlineData("https://example.com/www.twitch.tv/#access_token=" + FakeToken)]
    [InlineData("https://nottwitch.tv/#access_token=" + FakeToken)]
    [InlineData("here it is: https://www.twitch.tv/#access_token=" + FakeToken)]
    [InlineData("https://www.twitch.tv/#access_token=" + FakeToken + " and more")]
    [InlineData("https://www.twitch.tv/#not_access_token=" + FakeToken)]
    [InlineData("access_token=" + FakeToken)]
    public void Anything_else_on_the_clipboard_is_not_taken_for_a_session(string? copied)
    {
        Assert.Null(TabLogin.ExtractToken(copied, ClientProfile.AndroidApp));
    }

    [Fact]
    public void A_text_far_longer_than_any_address_is_not_even_looked_at()
    {
        var copied = "https://www.twitch.tv/#access_token=" + FakeToken + "&scope=" + new string('a', 4000);

        Assert.Null(TabLogin.ExtractToken(copied, ClientProfile.AndroidApp));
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
    public async Task A_fresh_session_of_the_apps_own_client_is_taken_and_stored_encrypted()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Validation(ClientProfile.AndroidApp.ClientId)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var (manager, store, _) = Manager(handler);

        var result = await manager.AcceptTokenAsync(FakeToken, Token);

        Assert.Equal(SessionOutcome.Ready, result.Outcome);
        Assert.Equal("someone", result.Session!.Login);
        Assert.Equal(FakeToken, store.Load()!.AccessToken);
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_directory, "session.bin")));
        Assert.DoesNotContain(FakeToken, raw, StringComparison.Ordinal);

        // The session is only ever shown to Twitch's own sign-in host.
        var validation = Assert.Single(handler.Sent, sent => sent.Authorization is not null);
        Assert.Equal("https://id.twitch.tv/oauth2/validate", validation.Uri);
    }

    [Fact]
    public async Task A_fresh_session_of_a_client_the_app_cannot_pass_for_is_not_taken()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/oauth2/validate"
            ? Validation(OtherClient)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var (manager, store, _) = Manager(handler);

        var result = await manager.AcceptTokenAsync(FakeToken, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(SessionProblem.WrongClient, result.Problem);
        Assert.Null(store.Load());
    }

    [Fact]
    public async Task A_saved_session_of_a_client_the_app_cannot_pass_for_is_dropped_and_the_reason_is_told()
    {
        // Twitch still takes such a session, so nothing else would ever end it: the app would
        // start, be refused the campaigns and try again for ever.
        var (manager, store, log) = Manager(new StubHandler(_ => Validation(OtherClient)));
        Save(store);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(SessionProblem.WrongClient, result.Problem);
        Assert.Null(store.Load());
        var lines = string.Join('\n', log.Snapshot().Select(ActivityLog.FormatLine));
        Assert.Contains("sign in again", lines, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeToken, lines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_saved_session_Twitch_rejects_asks_for_a_new_sign_in_without_a_special_reason()
    {
        var (manager, store, _) = Manager(new StubHandler(_ => Json(HttpStatusCode.Unauthorized, """{"status":401,"message":"invalid access token"}""")));
        Save(store);

        var result = await manager.RestoreAsync(importDirectory: null, Token);

        Assert.Equal(SessionOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(SessionProblem.NoSession, result.Problem);
    }

    [Fact]
    public async Task A_saved_session_is_kept_while_Twitch_cannot_be_asked_about_it()
    {
        foreach (var respond in new Func<HttpRequestMessage, HttpResponseMessage>[]
                 {
                     _ => throw new HttpRequestException("no route"),
                     _ => Json(HttpStatusCode.BadGateway, "{}"),
                 })
        {
            var (manager, store, _) = Manager(new StubHandler(respond));
            Save(store);

            var result = await manager.RestoreAsync(importDirectory: null, Token);

            Assert.Equal(SessionOutcome.Offline, result.Outcome);
            Assert.Equal(FakeToken, store.Load()!.AccessToken);
        }
    }

    [Fact]
    public async Task Signing_out_of_a_session_obtained_here_ends_it_at_Twitch_too()
    {
        var handler = new StubHandler(request => IsRevocation(request)
            ? Json(HttpStatusCode.OK, string.Empty)
            : Validation(ClientProfile.AndroidApp.ClientId));
        var (manager, store, log) = Manager(handler);
        await manager.AcceptTokenAsync(FakeToken, Token);
        Assert.False(store.Load()!.Imported);

        var outcome = await manager.SignOutAsync(otherAppDirectory: null, Token);

        Assert.Equal(SignOutOutcome.Ended, outcome);
        Assert.Null(store.Load());
        var revocation = Assert.Single(handler.Sent, static sent => sent.Uri == "https://id.twitch.tv/oauth2/revoke");
        Assert.Equal(HttpMethod.Post, revocation.Method);
        Assert.Equal($"client_id={ClientProfile.AndroidApp.ClientId}&token={FakeToken}", revocation.Body);
        Assert.DoesNotContain(FakeToken, string.Join('\n', log.Snapshot().Select(ActivityLog.FormatLine)), StringComparison.Ordinal);

        // Nothing is left to end the second time.
        Assert.Equal(SignOutOutcome.NoSession, await manager.SignOutAsync(otherAppDirectory: null, Token));
        Assert.Single(handler.Sent, static sent => sent.Uri == "https://id.twitch.tv/oauth2/revoke");
    }

    [Fact]
    public async Task Signing_out_leaves_open_at_Twitch_a_session_that_another_app_goes_on_using()
    {
        var handler = new StubHandler(_ => Validation(ClientProfile.AndroidApp.ClientId));
        var (manager, store, _) = Manager(handler);
        var otherApp = Path.Combine(_directory, "other-app");
        Directory.CreateDirectory(otherApp);
        var jar = Path.Combine(otherApp, ExistingSessionImporter.CookieJarFileName);
        File.WriteAllText(
            jar,
            """{"www.twitch.tv|":{"auth-token":{"key":"auth-token","value":"TOKEN","domain":"www.twitch.tv"}}}""".Replace("TOKEN", FakeToken, StringComparison.Ordinal));

        // Taken from that app's file...
        var imported = await manager.ImportFromFileAsync(jar, Token);
        Assert.Equal(SessionOutcome.Ready, imported.Outcome);
        Assert.True(store.Load()!.Imported);
        Assert.Equal(SignOutOutcome.LeftForTheOtherApp, await manager.SignOutAsync(otherAppDirectory: null, Token));
        Assert.Null(store.Load());

        // ...or saved before its origin was recorded, while that app's file still holds it.
        Save(store);
        Assert.Null(store.Load()!.Imported);
        Assert.Equal(SignOutOutcome.LeftForTheOtherApp, await manager.SignOutAsync(otherApp, Token));
        Assert.Null(store.Load());
        Assert.DoesNotContain(handler.Sent, static sent => sent.Uri.Contains("revoke", StringComparison.Ordinal));

        // With no such file, a session saved back then is this app's own.
        Save(store);
        Assert.Equal(SignOutOutcome.Ended, await manager.SignOutAsync(Path.Combine(_directory, "nowhere"), Token));
        Assert.Single(handler.Sent, static sent => sent.Uri.Contains("revoke", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Signing_out_forgets_the_session_here_whatever_Twitch_answers()
    {
        foreach (var (respond, expected) in new (Func<HttpResponseMessage> Respond, SignOutOutcome Expected)[]
                 {
                     (() => throw new HttpRequestException("no route"), SignOutOutcome.NotConfirmed),
                     (() => Json(HttpStatusCode.BadGateway, "{}"), SignOutOutcome.NotConfirmed),
                     (() => Json(HttpStatusCode.BadRequest, """{"status":400,"message":"missing client id"}"""), SignOutOutcome.NotConfirmed),

                     // Already ended, by Twitch or from somewhere else: there is nothing left to do.
                     (() => Json(HttpStatusCode.BadRequest, """{"status":400,"message":"token Invalid token"}"""), SignOutOutcome.Ended),
                 })
        {
            var (manager, store, _) = Manager(new StubHandler(request => IsRevocation(request)
                ? respond()
                : Validation(ClientProfile.AndroidApp.ClientId)));
            await manager.AcceptTokenAsync(FakeToken, Token);

            Assert.Equal(expected, await manager.SignOutAsync(otherAppDirectory: null, Token));
            Assert.Null(store.Load());
        }
    }

    private static bool IsRevocation(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.EndsWith("/oauth2/revoke", StringComparison.Ordinal);

    private (SessionManager Manager, SessionStore Store, ActivityLog Log) Manager(StubHandler handler)
    {
        var redactor = new SecretRedactor();
        var log = new ActivityLog(redactor: redactor);
        var store = new SessionStore(Path.Combine(_directory, "session.bin"));
        return (new SessionManager(store, new AuthApi(new TwitchHttp(handler)), log, redactor), store, log);
    }

    private static void Save(SessionStore store) => store.Save(new StoredSession
    {
        AccessToken = FakeToken,
        DeviceId = FakeDevice,
        UserId = "123456",
        Login = "someone",
        SavedAt = DateTimeOffset.UtcNow,
    });

    private static HttpResponseMessage Validation(string clientId) => Json(
        HttpStatusCode.OK,
        $$"""{"client_id":"{{clientId}}","login":"someone","scopes":[],"user_id":"123456","expires_in":5184000}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>What a request looked like when it left.</summary>
    private sealed record SentRequest(HttpMethod Method, string Uri, string? Authorization, string? Body = null);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Sent.Add(new SentRequest(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.Parameter, body));
            return respond(request);
        }
    }
}
