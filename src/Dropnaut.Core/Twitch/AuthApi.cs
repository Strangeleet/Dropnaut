using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dropnaut.Core.Twitch;

/// <summary>Result of validating a token against Twitch.</summary>
public sealed record TokenInfo(string UserId, string Login, string ClientId);

/// <summary>Token validation and revocation, and device id retrieval.</summary>
public sealed class AuthApi
{
    private static readonly Uri ValidateEndpoint = new("https://id.twitch.tv/oauth2/validate");
    private static readonly Uri RevokeEndpoint = new("https://id.twitch.tv/oauth2/revoke");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RevokeTimeout = TimeSpan.FromSeconds(8);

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
                ? new TokenInfo(userId, dto.Login ?? userId, clientId)
                : null;
        }
        catch (JsonException exception)
        {
            throw new TwitchUnavailableException("Session validation returned an unexpected format.", exception);
        }
    }

    /// <summary>
    /// Asks Twitch to end the session the token stands for, after which the token is good for
    /// nothing wherever a copy of it may be. True when Twitch confirms it, or answers that the
    /// token was already invalid; false when Twitch could not be asked or did not confirm.
    /// </summary>
    public async Task<bool> RevokeAsync(string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, RevokeEndpoint)
            {
                Content = new FormUrlEncodedContent(
                [
                    new KeyValuePair<string, string>("client_id", _profile.ClientId),
                    new KeyValuePair<string, string>("token", accessToken),
                ]),
            };
            request.Headers.TryAddWithoutValidation("User-Agent", _profile.UserAgents[0]);

            // Here the token travels in the body, so the destination is checked the same way.
            TwitchHttp.EnsureAuthorizedHost(request);
            var result = await _http.SendAsync(request, RevokeTimeout, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess
                   || (result.Status == HttpStatusCode.BadRequest
                       && result.Text.Contains("invalid token", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception exception) when (TwitchHttp.IsTransient(exception))
        {
            return false;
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
