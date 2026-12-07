using System.Net;
using System.Text.Json;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Core.Auth;

/// <summary>A sign-in code handed out by Twitch, and the page where the user approves it.</summary>
/// <param name="UserCode">The short code the user sees, both here and on the page.</param>
/// <param name="Page">The Twitch page to open, with the code already in its address.</param>
/// <param name="DeviceCode">The app's half of the pair: what it shows to Twitch when asking for the outcome.</param>
/// <param name="Interval">How often Twitch wants to be asked.</param>
/// <param name="Lifetime">For how long the code can be approved.</param>
public sealed record SignInCode(string UserCode, Uri Page, string DeviceCode, TimeSpan Interval, TimeSpan Lifetime);

public enum CodeLoginStatus
{
    Success,

    /// <summary>Nobody approved the code in time.</summary>
    Expired,

    /// <summary>Twitch turned the code down.</summary>
    Rejected,
}

public sealed record CodeLoginResult(CodeLoginStatus Status, string? AccessToken = null, string? RefreshToken = null, string? Detail = null);

/// <summary>
/// Sign-in with a code, the way a TV or a console signs in: Twitch hands the app a short code,
/// the user approves it on twitch.tv in their own browser, where they are usually signed in
/// already, and the app asks Twitch for the outcome until there is one.
///
/// Nothing is typed into the app and no browser is driven by it: all it does with the browser is
/// open a page, like any link. Twitch only hands out these codes to some of its clients, so the
/// session that comes out of it belongs to that client.
/// </summary>
public sealed class CodeLogin
{
    private const string GrantType = "urn:ietf:params:oauth:grant-type:device_code";
    private static readonly Uri CodeEndpoint = new("https://id.twitch.tv/oauth2/device");
    private static readonly Uri TokenEndpoint = new("https://id.twitch.tv/oauth2/token");
    private static readonly Uri DefaultPage = new("https://www.twitch.tv/activate");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(30);

    private readonly TwitchHttp _http;
    private readonly TimeProvider _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;

    public CodeLogin(TwitchHttp http, TimeProvider? clock = null)
        : this(http, clock, wait: null)
    {
    }

    internal CodeLogin(TwitchHttp http, TimeProvider? clock, Func<TimeSpan, CancellationToken, Task>? wait)
    {
        _http = http;
        _clock = clock ?? TimeProvider.System;
        _wait = wait ?? ((delay, cancellationToken) => Task.Delay(delay, _clock, cancellationToken));
    }

    /// <summary>
    /// Asks Twitch for a code. Null when Twitch does not hand out codes to this client; a network
    /// failure propagates as <see cref="TwitchUnavailableException"/>.
    /// </summary>
    public async Task<SignInCode?> RequestCodeAsync(ClientProfile profile, CancellationToken cancellationToken)
    {
        var result = await PostAsync(CodeEndpoint, profile, [new("client_id", profile.ClientId), new("scopes", string.Empty)], cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            if ((int)result.Status is >= 400 and < 500 && result.Status != HttpStatusCode.TooManyRequests)
            {
                return null;
            }

            throw new TwitchUnavailableException($"Asking for a sign-in code returned HTTP {(int)result.Status}.");
        }

        DeviceCodeDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(result.Body, TwitchJsonContext.Default.DeviceCodeDto);
        }
        catch (JsonException exception)
        {
            throw new TwitchUnavailableException("The sign-in code came in an unexpected format.", exception);
        }

        if (dto is not { UserCode: { Length: > 0 } userCode, DeviceCode: { Length: > 0 } deviceCode })
        {
            return null;
        }

        return new SignInCode(
            userCode,
            BuildPage(dto.VerificationUri, userCode),
            deviceCode,
            Clamp(TimeSpan.FromSeconds(dto.Interval ?? 5), MinInterval, MaxInterval),
            Clamp(TimeSpan.FromSeconds(dto.ExpiresIn ?? 600), MinInterval, MaxLifetime));
    }

    /// <summary>
    /// Asks Twitch, at the pace it sets, whether the code has been approved, until it has, it
    /// expires or the wait is cancelled. A network failure is just a question to ask again.
    /// </summary>
    public async Task<CodeLoginResult> WaitAsync(ClientProfile profile, SignInCode code, CancellationToken cancellationToken)
    {
        var interval = code.Interval;
        var deadline = _clock.GetUtcNow() + code.Lifetime;
        KeyValuePair<string, string>[] form =
        [
            new("client_id", profile.ClientId),
            new("device_code", code.DeviceCode),
            new("grant_type", GrantType),
        ];
        while (true)
        {
            await _wait(interval, cancellationToken).ConfigureAwait(false);
            if (_clock.GetUtcNow() >= deadline)
            {
                return new CodeLoginResult(CodeLoginStatus.Expired);
            }

            HttpResult result;
            try
            {
                result = await PostAsync(TokenEndpoint, profile, form, cancellationToken).ConfigureAwait(false);
            }
            catch (TwitchUnavailableException)
            {
                continue;
            }

            if (result.IsSuccess)
            {
                return AuthApi.ReadToken(result.Body) is { AccessToken: { Length: > 0 } token } dto
                    ? new CodeLoginResult(CodeLoginStatus.Success, token, dto.RefreshToken)
                    : new CodeLoginResult(CodeLoginStatus.Rejected, Detail: "Twitch answered without a session.");
            }

            if ((int)result.Status >= 500 || result.Status == HttpStatusCode.TooManyRequests)
            {
                continue;
            }

            var message = AuthApi.ReadError(result.Body);
            if (Mentions(message, "pending"))
            {
                continue;
            }

            if (Mentions(message, "slow_down") || Mentions(message, "slow down"))
            {
                interval = Clamp(interval + TimeSpan.FromSeconds(5), MinInterval, MaxInterval);
                continue;
            }

            return Mentions(message, "expired")
                ? new CodeLoginResult(CodeLoginStatus.Expired)
                : new CodeLoginResult(CodeLoginStatus.Rejected, Detail: message ?? $"HTTP {(int)result.Status}");
        }
    }

    /// <summary>
    /// The page to open: the one Twitch names, with the code in its address so that the user only
    /// has to approve it. An address that is not Twitch's own site is never opened.
    /// </summary>
    internal static Uri BuildPage(string? verificationUri, string userCode)
    {
        var page = Uri.TryCreate(verificationUri, UriKind.Absolute, out var given)
                   && given.Scheme == Uri.UriSchemeHttps
                   && (given.Host == "twitch.tv" || given.Host.EndsWith(".twitch.tv", StringComparison.Ordinal))
            ? given
            : DefaultPage;
        if (page.Query.Contains("device-code=", StringComparison.Ordinal))
        {
            return page;
        }

        var builder = new UriBuilder(page);
        var code = "device-code=" + Uri.EscapeDataString(userCode);
        builder.Query = builder.Query.Length > 1 ? builder.Query[1..] + "&" + code : code;
        return builder.Uri;
    }

    private async Task<HttpResult> PostAsync(Uri endpoint, ClientProfile profile, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
            request.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgents[0]);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            return await _http.SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception))
        {
            throw new TwitchUnavailableException("Could not reach Twitch to sign in.", exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TwitchUnavailableException("Twitch took too long to answer.");
        }
    }

    private static bool Mentions(string? message, string word) =>
        message is not null && message.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) => value < min ? min : value > max ? max : value;
}
