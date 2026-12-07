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

/// <summary>What signing out did with the session at Twitch.</summary>
public enum SignOutOutcome
{
    /// <summary>There was no saved session.</summary>
    NoSession,

    /// <summary>Twitch ended it: the token is good for nothing any more, wherever a copy of it is.</summary>
    Ended,

    /// <summary>It came from another app's file and was left open for that app.</summary>
    LeftForTheOtherApp,

    /// <summary>Twitch could not be asked or did not confirm: it stays open there until it expires.</summary>
    NotConfirmed,
}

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
            var result = await ValidateAndBuildAsync(stored.AccessToken, stored.DeviceId, persist: null, cancellationToken).ConfigureAwait(false);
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
        var result = await ValidateAndBuildAsync(credentials.AccessToken, deviceId, Keep.AsImported, cancellationToken).ConfigureAwait(false);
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
        return await ValidateAndBuildAsync(accessToken, deviceId, Keep.AsSignedInHere, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets the session on this computer and, unless another app goes on using it, has Twitch
    /// end it as well, so that the token is worth nothing to whoever may come across a copy
    /// (the browser's history keeps one after signing in there).
    /// </summary>
    /// <param name="otherAppDirectory">
    /// Folder of the app a session could have been imported from, if there is one. It settles the
    /// matter for sessions saved before their origin was recorded.
    /// </param>
    public async Task<SignOutOutcome> SignOutAsync(string? otherAppDirectory, CancellationToken cancellationToken)
    {
        // Whatever follows, the session is gone from here first.
        var stored = _store.Load();
        _store.Clear();
        if (stored is null)
        {
            return SignOutOutcome.NoSession;
        }

        _redactor?.Register(stored.AccessToken);
        if (stored.Imported ?? IsInUseBy(otherAppDirectory, stored.AccessToken))
        {
            return SignOutOutcome.LeftForTheOtherApp;
        }

        return await _auth.RevokeAsync(stored.AccessToken, cancellationToken).ConfigureAwait(false)
            ? SignOutOutcome.Ended
            : SignOutOutcome.NotConfirmed;
    }

    private static bool IsInUseBy(string? otherAppDirectory, string accessToken) =>
        otherAppDirectory is not null
        && ExistingSessionImporter.ReadCredentials(Path.Combine(otherAppDirectory, ExistingSessionImporter.CookieJarFileName)) is { } other
        && string.Equals(other.AccessToken, accessToken, StringComparison.Ordinal);

    /// <summary>How a session that Twitch has just accepted is saved.</summary>
    private enum Keep
    {
        AsSignedInHere,
        AsImported,
    }

    /// <param name="persist">Null for a session that is already saved as it should be.</param>
    private async Task<SessionResult> ValidateAndBuildAsync(string accessToken, string deviceId, Keep? persist, CancellationToken cancellationToken)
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

        if (persist is { } keep)
        {
            _store.Save(new StoredSession
            {
                AccessToken = accessToken,
                DeviceId = deviceId,
                UserId = info.UserId,
                Login = info.Login,
                SavedAt = DateTimeOffset.UtcNow,
                Imported = keep == Keep.AsImported,
            });
        }

        return new SessionResult(SessionOutcome.Ready, new TwitchSession(accessToken, deviceId, info.UserId, info.Login, _profile));
    }
}
