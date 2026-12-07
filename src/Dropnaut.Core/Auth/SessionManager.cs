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
    private readonly IReadOnlyList<ClientProfile> _profiles;
    private readonly IActivityLog _log;
    private readonly SecretRedactor? _redactor;

    public SessionManager(SessionStore store, AuthApi auth, IActivityLog log, SecretRedactor? redactor = null, ClientProfile? profile = null)
    {
        _store = store;
        _auth = auth;
        _log = log;
        _redactor = redactor;
        _profiles = profile is null ? ClientProfile.Known : [profile];
    }

    /// <summary>
    /// Restores the saved session. If there is none or it is no longer valid, tries to import it
    /// from the cookie jar found in <paramref name="importDirectory"/>.
    /// </summary>
    public async Task<SessionResult> RestoreAsync(string? importDirectory, CancellationToken cancellationToken)
    {
        string? rejectedToken = null;
        var stored = _store.Load();
        if (stored is not null)
        {
            _redactor?.Register(stored.AccessToken);
            _redactor?.Register(stored.RefreshToken);
            var result = await ValidateAndBuildAsync(stored.AccessToken, stored.DeviceId, stored.RefreshToken, persist: false, cancellationToken)
                .ConfigureAwait(false);
            if (result.Outcome != SessionOutcome.NeedsLogin)
            {
                return result;
            }

            if (result.Problem == SessionProblem.Rejected
                && await RenewAsync(stored, cancellationToken).ConfigureAwait(false) is { } renewed)
            {
                return renewed;
            }

            _log.Warn("The saved session is no longer valid.");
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

        return new SessionResult(SessionOutcome.NeedsLogin, Problem: SessionProblem.NoSession);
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
        var result = await ValidateAndBuildAsync(credentials.AccessToken, deviceId, refreshToken: null, persist: true, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            SessionOutcome.Ready => result with { Imported = true },
            SessionOutcome.Offline => result,
            _ => null,
        };
    }

    /// <summary>
    /// Validates and stores a token freshly obtained from a sign-in, with the key to renew it
    /// when the sign-in gave one.
    /// </summary>
    public async Task<SessionResult> AcceptTokenAsync(string accessToken, CancellationToken cancellationToken, string? refreshToken = null)
    {
        _redactor?.Register(accessToken);
        _redactor?.Register(refreshToken);
        var deviceId = _store.Load()?.DeviceId ?? await _auth.ObtainDeviceIdAsync(cancellationToken).ConfigureAwait(false);
        return await ValidateAndBuildAsync(accessToken, deviceId, refreshToken, persist: true, cancellationToken).ConfigureAwait(false);
    }

    public void SignOut() => _store.Clear();

    /// <summary>
    /// A token that has run out can be traded for a new one when it came with a renewal key.
    /// Null when there is no key, Twitch does not take it any more or the new token is no good:
    /// the session is then simply over.
    /// </summary>
    private async Task<SessionResult?> RenewAsync(StoredSession stored, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(stored.RefreshToken) || ClientProfile.Find(stored.ClientId) is not { } profile || !_profiles.Contains(profile))
        {
            return null;
        }

        RenewedToken? renewed;
        try
        {
            renewed = await _auth.RenewAsync(profile, stored.RefreshToken, cancellationToken).ConfigureAwait(false);
        }
        catch (TwitchUnavailableException exception)
        {
            return new SessionResult(SessionOutcome.Offline, Problem: SessionProblem.Network, Detail: exception.Message);
        }

        if (renewed is null)
        {
            return null;
        }

        _redactor?.Register(renewed.AccessToken);
        _redactor?.Register(renewed.RefreshToken);
        var result = await ValidateAndBuildAsync(
            renewed.AccessToken, stored.DeviceId, renewed.RefreshToken ?? stored.RefreshToken, persist: true, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == SessionOutcome.Ready)
        {
            _log.Info("The session had run out and Twitch renewed it.");
        }

        return result.Outcome == SessionOutcome.NeedsLogin ? null : result;
    }

    private async Task<SessionResult> ValidateAndBuildAsync(
        string accessToken, string deviceId, string? refreshToken, bool persist, CancellationToken cancellationToken)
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

        // A token only works together with the client it was issued for, so the session takes
        // that client's identity. One issued for a client the app cannot pass for is of no use.
        if (_profiles.FirstOrDefault(known => string.Equals(known.ClientId, info.ClientId, StringComparison.Ordinal)) is not { } profile)
        {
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
                ClientId = profile.ClientId,
                RefreshToken = refreshToken,
                SavedAt = DateTimeOffset.UtcNow,
            });
            if (info.ExpiresIn is { } lifetime)
            {
                _log.Debug($"Twitch says this session lasts {Describe(lifetime)} before it has to be renewed.");
            }
        }

        return new SessionResult(SessionOutcome.Ready, new TwitchSession(accessToken, deviceId, info.UserId, info.Login, profile));
    }

    private static string Describe(TimeSpan lifetime) => lifetime.TotalDays >= 2
        ? $"{lifetime.TotalDays:0} days"
        : lifetime.TotalHours >= 2 ? $"{lifetime.TotalHours:0} hours" : $"{lifetime.TotalMinutes:0} minutes";
}
