using System.Net;
using System.Text.Json;

namespace Dropnaut.Core.Update;

/// <summary>The package of a release that this build can install.</summary>
/// <param name="Sha256">Checksum GitHub publishes for the file (lower-case hex).</param>
public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size, string Sha256);

/// <summary>A published version of the app.</summary>
/// <param name="Asset">
/// Package for this platform; null when the release has none that can be checked: a package
/// without a published checksum, or kept anywhere but the repository's own releases, is not one.
/// </param>
public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, ReleaseAsset? Asset)
{
    /// <summary>"1.4.0", without trailing zero parts beyond the third.</summary>
    public string VersionText => Version.ToString(Version.Build < 0 ? 2 : 3);
}

/// <summary>
/// Asks GitHub for the latest published release of the app. The request carries no credentials
/// and nothing about the user: only the app's own name and version, as GitHub requires.
/// </summary>
public sealed class UpdateChecker
{
    /// <summary>The package this build installs is the one whose name ends like this.</summary>
    public const string AssetSuffix = "-win-x64.zip";

    private readonly HttpClient _client;
    private readonly string _repository;

    /// <param name="repository">"owner/name" of the GitHub repository that publishes the releases.</param>
    public UpdateChecker(HttpClient client, string repository)
    {
        _client = client;
        _repository = repository;
    }

    public bool IsConfigured => IsRepositoryName(_repository);

    /// <summary>
    /// Latest release, or null when there is none to be seen (nothing published yet, or the
    /// repository is not public). Network problems surface as <see cref="HttpRequestException"/>.
    /// </summary>
    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{_repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return Parse(document.RootElement, _repository);
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException("GitHub returned an answer that could not be read.", exception);
        }
    }

    /// <summary>Whether the release is a later version than the one running.</summary>
    public static bool IsNewer(ReleaseInfo release, string currentVersion) =>
        TryParseVersion(currentVersion, out var current) && release.Version > current;

    /// <summary>Whether the release is the version the person chose to skip.</summary>
    public static bool IsSkipped(ReleaseInfo release, string? skipped) =>
        TryParseVersion(skipped, out var version) && release.Version == version;

    /// <summary>Whether a version is later than another. False when either cannot be read.</summary>
    public static bool IsLater(string? version, string? than) =>
        TryParseVersion(version, out var one) && TryParseVersion(than, out var other) && one > other;

    /// <summary>Whether two texts name the same version ("v1.2" and "1.2.0" do).</summary>
    public static bool IsSame(string? version, string? other) =>
        TryParseVersion(version, out var one) && TryParseVersion(other, out var another) && one == another;

    /// <summary>
    /// Page of a version's release, where what changed is told; null without a repository to look in.
    /// </summary>
    public static string? ReleasePage(string? repository, string? version) =>
        IsRepositoryName(repository) && TryParseVersion(version, out var parsed)
            ? $"https://github.com/{repository}/releases/tag/v{parsed.ToString(parsed.Revision > 0 ? 4 : 3)}"
            : null;

    /// <summary>Reads a release as GitHub describes it. Drafts and pre-releases are ignored.</summary>
    public static ReleaseInfo? Parse(JsonElement release, string repository)
    {
        if (release.ValueKind != JsonValueKind.Object
            || Flag(release, "draft")
            || Flag(release, "prerelease")
            || Text(release, "tag_name") is not { } tag
            || !TryParseVersion(tag, out var version))
        {
            return null;
        }

        // Addresses are built or checked here, never taken on trust from the answer.
        var page = $"https://github.com/{repository}/releases/tag/{Uri.EscapeDataString(tag)}";
        ReleaseAsset? asset = null;
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var candidate in assets.EnumerateArray())
            {
                if (candidate.ValueKind != JsonValueKind.Object
                    || Text(candidate, "name") is not { } name
                    || !name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase)
                    || OwnDownloadAddress(Text(candidate, "browser_download_url"), repository) is not { } url
                    || ParseDigest(Text(candidate, "digest")) is not { } digest
                    || Text(candidate, "state") is not (null or "uploaded"))
                {
                    continue;
                }

                var size = candidate.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var bytes) ? bytes : 0;
                asset = new ReleaseAsset(name, url, size, digest);
                break;
            }
        }

        return new ReleaseInfo(version, tag, page, asset);
    }

    /// <summary>Reads "v1.2.3", "1.2" or "1.2.3-anything" as a version.</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var span = text.AsSpan().Trim();
        if (span.Length > 0 && span[0] is 'v' or 'V')
        {
            span = span[1..];
        }

        var end = span.IndexOfAny('-', '+', ' ');
        if (end >= 0)
        {
            span = span[..end];
        }

        if (!Version.TryParse(span, out var parsed))
        {
            return false;
        }

        // Missing parts count as zero, so "1.2" and "1.2.0" compare as equal.
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));
        return true;
    }

    /// <summary>
    /// The address as it will be requested, when it is a file of one of the repository's own
    /// releases on github.com; null otherwise. It is read after normalising, so that steps such
    /// as "../" cannot lead to another repository.
    /// </summary>
    private static string? OwnDownloadAddress(string? address, string repository)
    {
        if (address is null
            || address.Contains('\\')
            || address.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || address.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || address.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var prefix = $"/{repository}/releases/download/";
        var path = uri.AbsolutePath;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // What is left is the tag and the file, and nothing else.
        var rest = path[prefix.Length..].Split('/');
        return rest.Length == 2 && rest.All(static part => part.Length > 0 && !part.Contains("..", StringComparison.Ordinal))
            ? uri.AbsoluteUri
            : null;
    }

    private static string? ParseDigest(string? digest)
    {
        const string Prefix = "sha256:";
        if (digest is null || !digest.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hex = digest[Prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    private static bool IsRepositoryName(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return false;
        }

        var parts = repository.Split('/');
        return parts.Length == 2 && parts.All(static part =>
            part.Length > 0 && part.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'));
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
