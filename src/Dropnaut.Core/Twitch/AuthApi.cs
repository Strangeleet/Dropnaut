using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dropnaut.Core.Twitch;

/// <summary>Result of validating a token against Twitch.</summary>
/// <param name="ExpiresIn">For how long Twitch says the token is still good; null when it does not say.</param>
public sealed record TokenInfo(string UserId, string Login, string ClientId, TimeSpan? ExpiresIn = null);

/// <summary>A token renewed by Twitch, with the key to renew it the next time.</summary>
public sealed record RenewedToken(string AccessToken, string? RefreshToken);

/// <summary>Token validation, renewal and device id retrieval.</summary>
public sealed class AuthApi
{
    private static readonly Uri ValidateEndpoint = new("https://id.twitch.tv/oauth2/validate");
    private static readonly Uri TokenEndpoint = new("https://id.twitch.tv/oauth2/token");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly TwitchHttp _http;
    private readonly ClientProfile _profile;

    public AuthApi(TwitchHttp http, ClientProfile? profile = null)
    {
        _http = http;
        _profile = profile ?? ClientProfile.AndroidApp;
    }

    /// <summary>
    /// Returns the account data if the token is valid, or null if Twitch rejects it.
    /// Network failures propagate as <see cref="TwitchUnavailableException"/>: a token is not
    /// considered invalid just because there is no connection.
    /// </summary>
    public async Task<TokenInfo?> ValidateAsync(string accessToken, CancellationToken cancellationToken)
    {
        HttpResult result;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ValidateEndpoint);
            request.Headers.TryAddWithoutValidation("User-Agent", _profile.UserAgents[0]);
            TwitchHttp.Authorize(request, accessToken);
            result = await _http.SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception))
        {
            throw new TwitchUnavailableException("Could not reach Twitch to validate the session.", exception);
        }

        if (result.Status == HttpStatusCode.Unauthorized)
        {
            return null;
        }

        if (!result.IsSuccess)
        {
            throw new TwitchUnavailableException($"Session validation returned HTTP {(int)result.Status}.");
        }

        try
        {
            var dto = JsonSerializer.Deserialize(result.Body, TwitchJsonContext.Default.ValidateDto);
            return dto is { UserId: { Length: > 0 } userId, ClientId: { Length: > 0 } clientId }
                ? new TokenInfo(userId, dto.Login ?? userId, clientId, dto.ExpiresIn is > 0 ? TimeSpan.FromSeconds(dto.ExpiresIn.Value) : null)
                : null;
        }
        catch (JsonException exception)
        {
            throw new TwitchUnavailableException("Session validation returned an unexpected format.", exception);
        }
    }

    /// <summary>
    /// Trades the renewal key of an expired token for a new token. Null when Twitch does not
    /// accept the key any more; network failures propagate as <see cref="TwitchUnavailableException"/>.
    /// </summary>
    public async Task<RenewedToken?> RenewAsync(ClientProfile profile, string refreshToken, CancellationToken cancellationToken)
    {
        HttpResult result;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(
                [
                    new("client_id", profile.ClientId),
                    new("grant_type", "refresh_token"),
                    new("refresh_token", refreshToken),
                ]),
            };
            request.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgents[0]);
            result = await _http.SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception))
        {
            throw new TwitchUnavailableException("Could not reach Twitch to renew the session.", exception);
        }

        // Being told to slow down says nothing about the key: only a plain refusal ends the session.
        if ((int)result.Status is >= 400 and < 500 && result.Status != HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        if (!result.IsSuccess)
        {
            throw new TwitchUnavailableException($"Renewing the session returned HTTP {(int)result.Status}.");
        }

        return ReadToken(result.Body) is { AccessToken: { Length: > 0 } token } dto
            ? new RenewedToken(token, dto.RefreshToken)
            : null;
    }

    internal static TokenDto? ReadToken(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize(body, TwitchJsonContext.Default.TokenDto);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The reason Twitch gives when it says no, if it gives one.</summary>
    internal static string? ReadError(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize(body, TwitchJsonContext.Default.OAuthErrorDto) is { } dto ? dto.Message ?? dto.Error : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Obtains a device id the way a new client does: Twitch hands it out in the <c>unique_id</c>
    /// cookie when the site is visited. If it does not arrive, an equivalent random one is generated.
    /// </summary>
    public async Task<string> ObtainDeviceIdAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _profile.SiteUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", _profile.UserAgents[0]);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            var result = await _http.SendAsync(request, RequestTimeout, cancellationToken).ConfigureAwait(false);
            if (result.Headers is not null && result.Headers.TryGetValues("Set-Cookie", out var cookies))
            {
                foreach (var cookie in cookies)
                {
                    if (ParseCookie(cookie, "unique_id") is { Length: >= 16 } value)
                    {
                        return value;
                    }
                }
            }
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception))
        {
        }

        return GenerateDeviceId();
    }

    internal static string? ParseCookie(string setCookie, string name)
    {
        var first = setCookie.AsSpan();
        var semicolon = first.IndexOf(';');
        if (semicolon >= 0)
        {
            first = first[..semicolon];
        }

        var equals = first.IndexOf('=');
        if (equals <= 0 || !first[..equals].Trim().Equals(name, StringComparison.Ordinal))
        {
            return null;
        }

        return first[(equals + 1)..].Trim().ToString();
    }

    public static string GenerateDeviceId()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        return RandomNumberGenerator.GetString(alphabet, 32);
    }
}
