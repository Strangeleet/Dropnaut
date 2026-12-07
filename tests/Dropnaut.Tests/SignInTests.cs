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
    private sealed record SentRequest(HttpMethod Method, string Uri, string? Authorization);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add(new SentRequest(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.Parameter));
            return Task.FromResult(respond(request));
        }
    }
}
