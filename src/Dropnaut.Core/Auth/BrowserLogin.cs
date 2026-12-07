using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Core.Auth;

public enum BrowserLoginStatus
{
    Success,
    BrowserNotFound,
    WindowClosed,
    Failed,
}

public sealed record BrowserLoginResult(BrowserLoginStatus Status, string? AccessToken = null, string? Detail = null);

/// <summary>
/// The app's own sign-in, in a browser window of its own. Twitch shows the drop campaigns only
/// to a few of its own clients, and to the one the app passes for it gives no sign-in codes (it
/// answers "invalid client"; the clients that do get codes are not shown the campaigns, or have
/// every request refused). So the OAuth implicit flow is used in a real browser: the user signs
/// in on the official Twitch page and, once done, Twitch redirects to an address that carries
/// the token in the fragment (<c>#access_token=…</c>). For the app to read that address by
/// itself, the window has to be one it can watch, and a browser only allows that on a profile
/// started for it, never on the user's everyday one. (Signing in there instead means the user
/// handing the address over: see <see cref="TabLogin"/>.)
///
/// The app never sees the username or password. It opens an Edge/Chrome window with a temporary,
/// isolated profile and only observes the tab addresses (through the browser's own local
/// debugging port) until the token shows up. It then closes the browser and deletes the
/// temporary profile.
///
/// The browser is not told that it is being automated, because nothing in it is: the user does
/// the whole sign-in by hand. That matters for accounts that sign in to Twitch with Google, which
/// refuses to sign in ("This browser or app may not be secure") in a browser that says it is.
///
/// Everything goes through that port and nothing through the process that was started, because
/// the two are not always the same: a browser may start a second copy of itself, hand the window
/// over to it and leave (Edge does when the app was opened from the Explorer).
/// </summary>
public sealed partial class BrowserLogin
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(25);

    /// <summary>How long a browser whose first process has left may still take to open its port.</summary>
    private static readonly TimeSpan HandOverGrace = TimeSpan.FromSeconds(10);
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

        // A folder of its own for each attempt, inside the given one. A browser left open by an
        // earlier attempt still holds its folder, and one started on the same folder would only
        // hand it the page and leave, with nobody listening on the new port.
        TryDeleteDirectory(profileDirectory);
        var folder = Path.Combine(profileDirectory, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);

        Process? process = null;
        var port = 0;
        try
        {
            port = FindFreePort();
            var start = new ProcessStartInfo(browser) { UseShellExecute = false };
            foreach (var argument in BuildArguments(profile, folder, port))
            {
                start.ArgumentList.Add(argument);
            }

            process = Process.Start(start);
            if (process is null)
            {
                return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: "The browser could not be started.");
            }

            if (!await WaitForDebugPortAsync(port, process, cancellationToken).ConfigureAwait(false))
            {
                return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: "The browser did not open its control port.");
            }

            return await WatchTabsAsync(profile, port, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or SocketException)
        {
            return new BrowserLoginResult(BrowserLoginStatus.Failed, Detail: exception.Message);
        }
        finally
        {
            if (port > 0)
            {
                await CloseBrowserAsync(port).ConfigureAwait(false);
            }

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

            // The temporary profile holds the browser session: it must not be left on disk. A
            // browser takes a moment to let go of its files after it is told to close.
            for (var attempt = 0; attempt < 15 && !TryDeleteDirectory(folder); attempt++)
            {
                await Task.Delay(400, CancellationToken.None).ConfigureAwait(false);
            }

            TryDeleteDirectory(profileDirectory);
        }
    }

    /// <summary>
    /// What the browser is started with: a profile of its own, the sign-in page in a new window
    /// and a local port through which the addresses of its tabs can be read.
    /// </summary>
    /// <remarks>
    /// The port is always a concrete one. Asking for "any" (0) would be simpler, but a browser
    /// started that way tells every page that it is being automated (<c>navigator.webdriver</c>),
    /// and Google then refuses to sign in.
    /// </remarks>
    public static IReadOnlyList<string> BuildArguments(ClientProfile profile, string profileDirectory, int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(port, 0);
        return
        [
            $"--user-data-dir={profileDirectory}",
            $"--remote-debugging-port={port.ToString(CultureInfo.InvariantCulture)}",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-sync",
            "--new-window",
            BuildLoginUri(profile).AbsoluteUri,
        ];
    }

    /// <summary>A local port nothing is listening on right now.</summary>
    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// Waits until the browser answers on its port; false if it never does. The process that was
    /// started leaving is not the end: the browser may go on in another one, so only a port that
    /// stays closed for a while after that counts as a browser that did not start.
    /// </summary>
    private static async Task<bool> WaitForDebugPortAsync(int port, Process process, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var endpoint = VersionEndpoint(port);
        var deadline = DateTime.UtcNow + StartupTimeout;
        DateTime? left = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var body = await client.GetByteArrayAsync(endpoint, cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(body);

                // Only a browser answers like this: anything else took the port before it could.
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Browser", out _))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
            {
            }

            if (process.HasExited)
            {
                left ??= DateTime.UtcNow;
                if (DateTime.UtcNow - left > HandOverGrace)
                {
                    return false;
                }
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>
    /// Asks the browser to close, through its own port: that reaches whichever process is showing
    /// the window. A browser that is already gone simply does not answer.
    /// </summary>
    private static async Task CloseBrowserAsync(int port)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            var body = await client.GetByteArrayAsync(VersionEndpoint(port), timeout.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (ControlAddress(document.RootElement, port) is not { } address)
            {
                return;
            }

            using var socket = new ClientWebSocket();
            socket.Options.Proxy = null;
            await socket.ConnectAsync(address, timeout.Token).ConfigureAwait(false);
            await socket.SendAsync("""{"id":1,"method":"Browser.close"}"""u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, timeout.Token)
                .ConfigureAwait(false);

            // The browser hangs up when it has closed.
            var buffer = new byte[2048];
            while (socket.State == WebSocketState.Open)
            {
                var received = await socket.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or WebSocketException or OperationCanceledException or JsonException or IOException or InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// The address the browser takes commands on, as it reports it. Only one on this computer and
    /// on the port the browser was given is used.
    /// </summary>
    internal static Uri? ControlAddress(JsonElement version, int port) =>
        version.ValueKind == JsonValueKind.Object
        && version.TryGetProperty("webSocketDebuggerUrl", out var element)
        && element.ValueKind == JsonValueKind.String
        && Uri.TryCreate(element.GetString(), UriKind.Absolute, out var address)
        && address.Scheme == "ws" && address.IsLoopback && address.Port == port
            ? address
            : null;

    private static Uri VersionEndpoint(int port) => new($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/json/version");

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
