using System.Net;

namespace Dropnaut.Core.Update;

/// <summary>
/// The app as winget (the Windows Package Manager) installed it. Winget remembers every file it
/// put in place and refuses to upgrade or remove the package once one of them has changed, so a
/// copy it installed must never replace its own files: new versions come through winget instead.
/// </summary>
public sealed class WingetPackage
{
    private const string Catalog = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests";

    private WingetPackage(string identifier)
    {
        Identifier = identifier;
    }

    /// <summary>The package's name in winget, e.g. "Owner.App".</summary>
    public string Identifier { get; }

    /// <summary>What to type to install the newest version winget has.</summary>
    public string UpgradeCommand => $"winget upgrade {Identifier}";

    /// <summary>
    /// The identifier the app is published under: the repository's owner and the app's name,
    /// as the script that proposes each release to winget writes it. Null when either is missing.
    /// </summary>
    public static string? IdentifierFor(string? repository, string appName)
    {
        var owner = repository?.Split('/') is [var first, _] ? first : null;
        var identifier = $"{owner}.{appName}";
        return owner is { Length: > 0 } && IsIdentifier(identifier) ? identifier : null;
    }

    /// <summary>
    /// The package the app's folder belongs to; null when winget did not install it there. When it
    /// unpacks an archive, winget lists the files in "&lt;identifier&gt;_&lt;source&gt;.db", next to them.
    /// </summary>
    public static WingetPackage? Find(string appDirectory, string? identifier)
    {
        if (identifier is null || !IsIdentifier(identifier))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(appDirectory, identifier + "_*.db").Any()
                ? new WingetPackage(identifier)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Address of the version's manifest in winget's community repository, where a release lands
    /// once Microsoft has reviewed it; null when the version cannot be part of an address.
    /// </summary>
    public string? ManifestAddress(string version)
    {
        if (version.Length == 0 || !version.All(static character => char.IsAsciiDigit(character) || character == '.'))
        {
            return null;
        }

        var folder = string.Join('/', Identifier.Split('.'));
        return $"{Catalog}/{char.ToLowerInvariant(Identifier[0])}/{folder}/{version}/{Identifier}.yaml";
    }

    /// <summary>
    /// Whether winget has the version yet. It gets there days after the release is published, and
    /// until then the upgrade command finds nothing. Network problems surface as
    /// <see cref="HttpRequestException"/>.
    /// </summary>
    public async Task<bool> HasVersionAsync(HttpClient client, string version, CancellationToken cancellationToken)
    {
        if (ManifestAddress(version) is not { } address)
        {
            return false;
        }

        using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    private static bool IsIdentifier(string identifier)
    {
        var parts = identifier.Split('.');
        return parts.Length >= 2 && parts.All(static part =>
            part.Length > 0 && part.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'));
    }
}
