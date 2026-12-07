using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DropPilot.Core.Twitch;

namespace DropPilot.Core.Auth;

public enum BrowserLoginStatus
{
    Success,
    BrowserNotFound,
    WindowClosed,
    Failed,
}

public sealed record BrowserLoginResult(BrowserLoginStatus Status, string? AccessToken = null, string? Detail = null);

/// <summary>
/// The app's own sign-in. Twitch no longer accepts the "device code" flow for this client
/// (it answers "invalid client"), so the OAuth implicit flow is used in a real browser:
/// the user signs in on the official Twitch page and, once done, Twitch redirects to an
/// address that carries the token in the fragment (<c>#access_token=…</c>).
///
/// The app never sees the username or password. It opens an Edge/Chrome window with a temporary,
/// isolated profile and only observes the tab addresses (through the browser's own local
/// debugging port) until the token shows up. It then closes the browser and deletes the
/// temporary profile.
/// </summary>
public sealed partial class BrowserLogin
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private const int MaxUnreachablePolls = 6;

    /// <summary>Sign-in address for the implicit flow of the given client.</summary>
    public static Uri BuildLoginUri(ClientProfile profile)
    {
        // Twitch requires the redirect address to be exactly the site, with the trailing slash.
        var redirect = profile.SiteUrl.GetLeftPart(UriPartial.Authority) + "/";
        var parameters = string.Create(
            CultureInfo.InvariantCulture,
            $"client_id={profile.ClientId}&redirect_uri={Uri.EscapeDataString(redirect)}&response_type=token");
        return new Uri(
            $"{profile.SiteUrl.GetLeftPart(UriPartial.Authority)}/login?client_id={profile.ClientId}" +
            $"&redirect_params={Uri.EscapeDataString(parameters)}");
    }

    /// <summary>Extracts the token from a redirect address; null if the address does not carry one.</summary>
    public static string? ExtractToken(string url, ClientProfile profile)
    {
        var prefix = profile.SiteUrl.GetLeftPart(UriPartial.Authority) + "/#";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var match = TokenPattern().Match(url, prefix.Length - 1);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Looks for a Chromium-based browser installed in the usual locations.</summary>
    public static string? FindBrowser()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];
        string[] relative =
        [
            @"Microsoft\Edge\Application\msedge.exe",
            @"Google\Chrome\Application\chrome.exe",
            @"BraveSoftware\Brave-Browser\Application\brave.exe",
            @"Vivaldi\Application\vivaldi.exe",
            @"Chromium\Application\chrome.exe",
        ];
        foreach (var path in relative)
        {
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root))
                {
                    continue;
                }

                var candidate = Path.Combine(root, path);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Opens the browser and waits until the user finishes signing in, closes the window,
    /// or the operation is cancelled.
    /// </summary>
    public async Task<BrowserLoginResult> RunAsync(ClientProfile profile, string profileDirectory, CancellationToken cancellationToken)
    {
        var browser = FindBrowser();
        if (browser is null)
        {
            return new BrowserLoginResult(BrowserLoginStatus.BrowserNotFound, Detail: "Edge, Chrome or another supported browser could not be found.");
        }

        TryDeleteDirectory(profileDirectory);
        Directory.CreateDirectory(profileDirectory);

        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(browser) { UseShellExecute = false };
            start.ArgumentList.Add($"--user-data-dir={profileDirectory}");
            start.ArgumentList.Add("--remote-debugging-port=0");
            start.ArgumentList.Add("--no-first-run");
            start.ArgumentList.Add("--no-default-browser-check");
            start.ArgumentList.Add("--disable-sync");
            start.ArgumentList.Add("--new-window");
            start.ArgumentList.Add(BuildLoginUri(profile).AbsoluteUri);
            process = Process.Start(start);
            if (process is null)
            {
                return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: "The browser could not be started.");
            }

            var port = await WaitForDebugPortAsync(profileDirectory, process, cancellationToken).ConfigureAwait(false);
            if (port is null)
            {
                return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: "The browser did not open its control port.");
            }

            return await WatchTabsAsync(profile, port.Value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: exception.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }

                process.Dispose();
            }

            // The temporary profile holds the browser session: it must not be left on disk.
            for (var attempt = 0; attempt < 5 && !TryDeleteDirectory(profileDirectory); attempt++)
            {
                await Task.Delay(400, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task<int?> WaitForDebugPortAsync(string profileDirectory, Process process, CancellationToken cancellationToken)
    {
        var file = Path.Combine(profileDirectory, "DevToolsActivePort");
        var deadline = DateTime.UtcNow + StartupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(file))
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port > 0)
                    {
                        return port;
                    }
                }
            }
            catch (IOException)
            {
            }

            if (process.HasExited)
            {
                return null;
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<BrowserLoginResult> WatchTabsAsync(ClientProfile profile, int port, CancellationToken cancellationToken)
    {
        // Direct connection to 127.0.0.1: it must not go through any system proxy.
        using var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var endpoint = new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/json/list");
        var unreachable = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var body = await client.GetByteArrayAsync(endpoint, cancellationToken).ConfigureAwait(false);
                unreachable = 0;
                var pages = 0;
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var target in document.RootElement.EnumerateArray())
                    {
                        if (target.ValueKind != JsonValueKind.Object ||
                            !target.TryGetProperty("type", out var type) || type.GetString() != "page" ||
                            !target.TryGetProperty("url", out var urlElement) || urlElement.GetString() is not { } url)
                        {
                            continue;
                        }

                        pages++;
                        if (ExtractToken(url, profile) is { } token)
                        {
                            return new BrowserLoginResult(BrowserLoginStatus.Success, token);
                        }
                    }
                }

                if (pages == 0)
                {
                    // No tabs: the user closed the window.
                    return new BrowserLoginResult(BrowserLoginStatus.WindowClosed);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
            {
                if (++unreachable >= MaxUnreachablePolls)
                {
                    return new BrowserLoginResult(BrowserLoginStatus.WindowClosed);
                }
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"[#&]access_token=([A-Za-z0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();
}
