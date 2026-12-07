using Dropnaut.Core.Infra;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Core.Auth;

public enum SessionOutcome
{
    /// <summary>A validated session is ready to use.</summary>
    Ready,

    /// <summary>There is no session or Twitch rejected it: the user must sign in.</summary>
    NeedsLogin,

    /// <summary>Twitch could not be reached; the saved session is kept so it can be retried.</summary>
    Offline,
}

/// <summary>Why there is no usable session. The interface turns it into text.</summary>
public enum SessionProblem
{
    None,

    /// <summary>Nothing saved and nothing to import.</summary>
    NoSession,

    /// <summary>The chosen file holds no usable Twitch session.</summary>
    FileUnusable,

    /// <summary>Twitch no longer accepts the token.</summary>
    Rejected,

    /// <summary>The token was issued for another client.</summary>
    WrongClient,

    /// <summary>Twitch could not be reached.</summary>
    Network,
}

/// <param name="Detail">Technical detail for the log (never shown as the main message).</param>
public sealed record SessionResult(
    SessionOutcome Outcome,
    TwitchSession? Session = null,
    SessionProblem Problem = SessionProblem.None,
    string? Detail = null,
    bool Imported = false);

/// <summary>
/// Session lifecycle: restore the saved one, import it from an existing installation,
/// accept a freshly obtained token and sign out. Every session is validated against Twitch before
/// it is trusted, and is stored encrypted.
/// </summary>
public sealed class SessionManager
{
    private readonly SessionStore _store;
    private readonly AuthApi _auth;
    private readonly ClientProfile _profile;
    private readonly IActivityLog _log;
    private readonly SecretRedactor? _redactor;

    public SessionManager(SessionStore store, AuthApi auth, IActivityLog log, SecretRedactor? redactor = null, ClientProfile? profile = null)
    {
        _store = store;
        _auth = auth;
        _log = log;
        _redactor = redactor;
        _profile = profile ?? ClientProfile.AndroidApp;
    }

    /// <summary>
    /// Restores the saved session. If there is none or it is no longer valid, tries to import it
    /// from the cookie jar found in <paramref name="importDirectory"/>.
    /// </summary>
    public async Task<SessionResult> RestoreAsync(string? importDirectory, CancellationToken cancellationToken)
    {
        string? rejectedToken = null;
        var problem = SessionProblem.NoSession;
        var stored = _store.Load();
        if (stored is not null)
        {
            _redactor?.Register(stored.AccessToken);
            var result = await ValidateAndBuildAsync(stored.AccessToken, stored.DeviceId, persist: false, cancellationToken).ConfigureAwait(false);
            if (result.Outcome != SessionOutcome.NeedsLogin)
            {
                return result;
            }

            if (result.Problem == SessionProblem.WrongClient)
            {
                // Twitch still takes the session, but as a client that is not shown the drop
                // campaigns: it can never work here, so it is not kept, and the user is told why.
                _log.Warn("The saved session was obtained in a way the app no longer uses: sign in again.");
                _store.Clear();
                problem = SessionProblem.WrongClient;
            }
            else
            {
                _log.Warn("The saved session is no longer valid.");
            }

            rejectedToken = stored.AccessToken;
        }

        if (importDirectory is not null)
        {
            var jar = Path.Combine(importDirectory, ExistingSessionImporter.CookieJarFileName);
            var imported = await ImportAsync(jar, rejectedToken, cancellationToken).ConfigureAwait(false);
            if (imported is not null)
            {
                return imported;
            }
        }

        return new SessionResult(SessionOutcome.NeedsLogin, Problem: problem);
    }

    /// <summary>Imports the session from a cookie jar chosen by the user.</summary>
    public async Task<SessionResult> ImportFromFileAsync(string cookieJarPath, CancellationToken cancellationToken) =>
        await ImportAsync(cookieJarPath, rejectedToken: null, cancellationToken).ConfigureAwait(false)
        ?? new SessionResult(SessionOutcome.NeedsLogin, Problem: SessionProblem.FileUnusable);

    private async Task<SessionResult?> ImportAsync(string cookieJarPath, string? rejectedToken, CancellationToken cancellationToken)
    {
        if (!File.Exists(cookieJarPath))
        {
            return null;
        }

        var credentials = ExistingSessionImporter.ReadCredentials(cookieJarPath);
        if (credentials is null)
        {
            _log.Warn("The cookie jar that was found does not contain a Twitch session.");
            return null;
        }

        _redactor?.Register(credentials.AccessToken);
        if (credentials.AccessToken == rejectedToken)
        {
            // Same token Twitch has just rejected: no point in trying it again.
            return null;
        }

        var deviceId = credentials.DeviceId ?? await _auth.ObtainDeviceIdAsync(cancellationToken).ConfigureAwait(false);
        var result = await ValidateAndBuildAsync(credentials.AccessToken, deviceId, persist: true, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            SessionOutcome.Ready => result with { Imported = true },
            SessionOutcome.Offline => result,
            _ => null,
        };
    }

    /// <summary>Validates and stores a token freshly obtained from the browser sign-in.</summary>
    public async Task<SessionResult> AcceptTokenAsync(string accessToken, CancellationToken cancellationToken)
    {
        _redactor?.Register(accessToken);
        var deviceId = _store.Load()?.DeviceId ?? await _auth.ObtainDeviceIdAsync(cancellationToken).ConfigureAwait(false);
        return await ValidateAndBuildAsync(accessToken, deviceId, persist: true, cancellationToken).ConfigureAwait(false);
    }

    public void SignOut() => _store.Clear();

    private async Task<SessionResult> ValidateAndBuildAsync(string accessToken, string deviceId, bool persist, CancellationToken cancellationToken)
    {
        TokenInfo? info;
        try
        {
            info = await _auth.ValidateAsync(accessToken, cancellationToken).ConfigureAwait(false);
        }
        catch (TwitchUnavailableException exception)
        {
            return new SessionResult(SessionOutcome.Offline, Problem: SessionProblem.Network, Detail: exception.Message);
        }

        if (info is null)
        {
            return new SessionResult(SessionOutcome.NeedsLogin, Problem: SessionProblem.Rejected);
        }

        if (!string.Equals(info.ClientId, _profile.ClientId, StringComparison.Ordinal))
        {
            // The token was issued for another client and Twitch will not accept it with ours.
            return new SessionResult(SessionOutcome.NeedsLogin, Problem: SessionProblem.WrongClient);
        }

        if (persist)
        {
            _store.Save(new StoredSession
            {
                AccessToken = accessToken,
                DeviceId = deviceId,
                UserId = info.UserId,
                Login = info.Login,
                SavedAt = DateTimeOffset.UtcNow,
            });
        }

        return new SessionResult(SessionOutcome.Ready, new TwitchSession(accessToken, deviceId, info.UserId, info.Login, _profile));
    }
}
