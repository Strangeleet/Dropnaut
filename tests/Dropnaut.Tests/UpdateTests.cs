using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dropnaut.Core.Update;

namespace Dropnaut.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string Repository = "example/app";
    private const string SomeDigest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dropnaut-tests-" + Guid.NewGuid().ToString("N"));

    public UpdateTests()
    {
        Directory.CreateDirectory(AppDirectory);
        Directory.CreateDirectory(WorkDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string AppDirectory => Path.Combine(_directory, "app");

    private string WorkDirectory => Path.Combine(_directory, "work");

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static string ReleaseJson(string tag, string assetName = "App-1.5.0-win-x64.zip", string? digest = SomeDigest, bool prerelease = false, string? url = null) =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "draft": false,
          "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://example.invalid/somewhere-else",
          "assets": [
            { "name": "notes.txt", "state": "uploaded", "size": 10, "browser_download_url": "https://github.com/{{Repository}}/releases/download/{{tag}}/notes.txt" },
            { "name": "{{assetName}}", "state": "uploaded", "size": 1234, "digest": {{(digest is null ? "null" : $"\"{digest}\"")}},
              "browser_download_url": "{{url ?? $"https://github.com/{Repository}/releases/download/{tag}/{assetName}"}}" }
          ]
        }
        """;

    private static ReleaseInfo? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return UpdateChecker.Parse(document.RootElement, Repository);
    }

    private static byte[] Package(params (string Name, string Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private UpdateInstaller Installer(byte[] package, out ReleaseAsset asset, string? sha256 = null)
    {
        asset = new ReleaseAsset(
            "App-1.5.0-win-x64.zip",
            $"https://github.com/{Repository}/releases/download/v1.5.0/App-1.5.0-win-x64.zip",
            package.Length,
            sha256 ?? Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant());
        var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package) }));
        return new UpdateInstaller(client, AppDirectory, WorkDirectory, "App.exe");
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3.0")]
    [InlineData("1.2", "1.2.0.0")]
    [InlineData("V2.0.1-beta.3", "2.0.1.0")]
    [InlineData("v0.10.0+build5", "0.10.0.0")]
    public void Reads_version_tags(string tag, string expected)
    {
        Assert.True(UpdateChecker.TryParseVersion(tag, out var version));
        Assert.Equal(Version.Parse(expected), version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v")]
    [InlineData("release-7")]
    public void Rejects_tags_that_are_not_versions(string tag) => Assert.False(UpdateChecker.TryParseVersion(tag, out _));

    [Fact]
    public void Compares_the_release_with_the_running_version()
    {
        var release = Parse(ReleaseJson("v1.5.0"))!;
        Assert.True(UpdateChecker.IsNewer(release, "1.4.9"));
        Assert.True(UpdateChecker.IsNewer(release, "0.9"));
        Assert.False(UpdateChecker.IsNewer(release, "1.5.0"));
        Assert.False(UpdateChecker.IsNewer(release, "1.5"));
        Assert.False(UpdateChecker.IsNewer(release, "2.0.0"));
        Assert.False(UpdateChecker.IsNewer(release, "not a version"));
    }

    [Theory]
    [InlineData("v1.5.0", true)]
    [InlineData("1.5", true)]
    [InlineData("v1.4.9", false)]
    [InlineData("v1.5.1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("not a version", false)]
    public void A_skipped_version_is_that_one_and_no_other(string? skipped, bool expected)
    {
        // Skipping 1.5.0 must not silence the version that comes after it.
        var release = Parse(ReleaseJson("v1.5.0"))!;
        Assert.Equal(expected, UpdateChecker.IsSkipped(release, skipped));
    }

    [Theory]
    [InlineData("1.5.0", "1.4.9", true)]
    [InlineData("1.5.0", "v1.4", true)]
    [InlineData("1.5.0", "1.5.0", false)]
    [InlineData("1.5.0", "1.5", false)]
    [InlineData("1.5.0", "2.0.0", false)]
    [InlineData("1.5.0", null, false)]
    [InlineData("1.5.0", "not a version", false)]
    [InlineData(null, "1.0.0", false)]
    public void Tells_whether_a_version_came_after_another(string? version, string? than, bool expected)
    {
        // This is how the app knows it was updated since it was last seen running; a version it
        // cannot read is never taken for an update.
        Assert.Equal(expected, UpdateChecker.IsLater(version, than));
    }

    [Theory]
    [InlineData("v1.5.0", "1.5.0", true)]
    [InlineData("v1.5", "1.5.0", true)]
    [InlineData("v1.5.1", "1.5.0", false)]
    [InlineData(null, "1.5.0", false)]
    [InlineData("v1.5.0", "", false)]
    public void Tells_whether_a_tag_names_the_version_running(string? tag, string? version, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsSame(tag, version));
    }

    [Theory]
    [InlineData("example/app", "1.5.0", "https://github.com/example/app/releases/tag/v1.5.0")]
    [InlineData("example/app", "1.5", "https://github.com/example/app/releases/tag/v1.5.0")]
    [InlineData("example/app", "1.5.0+abc123", "https://github.com/example/app/releases/tag/v1.5.0")]
    [InlineData("", "1.5.0", null)]
    [InlineData("example/app/../other", "1.5.0", null)]
    [InlineData("example/app", "not a version", null)]
    public void The_page_of_the_version_running_is_in_the_repository_or_nowhere(string repository, string version, string? expected)
    {
        Assert.Equal(expected, UpdateChecker.ReleasePage(repository, version));
    }

    [Fact]
    public void Picks_the_package_for_this_platform_and_its_checksum()
    {
        var digest = new string('a', 64);
        var release = Parse(ReleaseJson("v1.5.0", digest: "sha256:" + digest));
        Assert.NotNull(release);
        Assert.Equal("1.5.0", release.VersionText);
        Assert.Equal($"https://github.com/{Repository}/releases/tag/v1.5.0", release.PageUrl);
        Assert.NotNull(release.Asset);
        Assert.Equal("App-1.5.0-win-x64.zip", release.Asset.Name);
        Assert.Equal(1234, release.Asset.Size);
        Assert.Equal(digest, release.Asset.Sha256);
    }

    [Fact]
    public void Ignores_prereleases_and_packages_hosted_elsewhere()
    {
        Assert.Null(Parse(ReleaseJson("v1.5.0", prerelease: true)));
        Assert.Null(Parse(ReleaseJson("nightly")));

        // A download address outside the repository's own releases is never used.
        var foreign = Parse(ReleaseJson("v1.5.0", url: "https://evil.example/App-1.5.0-win-x64.zip"));
        Assert.NotNull(foreign);
        Assert.Null(foreign.Asset);

        var other = Parse(ReleaseJson("v1.5.0", assetName: "App-1.5.0-linux-x64.zip"));
        Assert.NotNull(other);
        Assert.Null(other.Asset);

    }

    [Theory]
    [InlineData(null)]
    [InlineData("sha256:xyz")]
    [InlineData("md5:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_package_without_a_checksum_to_check_it_against_is_never_installed(string? digest)
    {
        // The release is still announced, and the person is sent to its page instead.
        var release = Parse(ReleaseJson("v1.5.0", digest: digest));
        Assert.NotNull(release);
        Assert.Null(release.Asset);
    }

    [Theory]
    [InlineData("https://github.com/example/app/releases/download/v1.5.0/../../../../../evil/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com/example/app/releases/download/%2e%2e/%2E%2E/%2e%2e/%2e%2e/evil/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com/example/app/releases/download/v1.5.0/sub/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com/example/app/releases/download/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip?to=elsewhere")]
    [InlineData("https://github.com.evil.example/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com@evil.example/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com:8443/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    [InlineData("http://github.com/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    [InlineData("https://github.com/example/application/releases/download/v1.5.0/App-1.5.0-win-x64.zip")]
    public void A_download_address_that_only_looks_like_the_repositorys_own_is_not_used(string url)
    {
        var release = Parse(ReleaseJson("v1.5.0", url: url));
        Assert.NotNull(release);
        Assert.Null(release.Asset);
    }

    [Fact]
    public void The_download_address_is_kept_as_it_was_checked()
    {
        var release = Parse(ReleaseJson("v1.5.0", url: "HTTPS://GitHub.com/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip"));
        Assert.Equal("https://github.com/example/app/releases/download/v1.5.0/App-1.5.0-win-x64.zip", release!.Asset!.DownloadUrl);
    }

    [Fact]
    public async Task Asks_github_without_credentials_and_treats_missing_releases_as_none()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v1.5.0")) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var checker = new UpdateChecker(new HttpClient(handler), Repository);

        var release = await checker.GetLatestAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new Version(1, 5, 0, 0), release!.Version);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/example/app/releases/latest", sent.RequestUri!.AbsoluteUri);
        Assert.Null(sent.Headers.Authorization);
        Assert.False(sent.Headers.Contains("Cookie"));

        var missing = new UpdateChecker(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), Repository);
        Assert.Null(await missing.GetLatestAsync(TestContext.Current.CancellationToken));

        var failing = new UpdateChecker(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))), Repository);
        await Assert.ThrowsAsync<HttpRequestException>(() => failing.GetLatestAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-slash")]
    [InlineData("a/b/c")]
    [InlineData("owner/na me")]
    public async Task Does_nothing_without_a_valid_repository(string repository)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var checker = new UpdateChecker(new HttpClient(handler), repository);
        Assert.False(checker.IsConfigured);
        Assert.Null(await checker.GetLatestAsync(TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Installs_the_new_files_and_sets_the_old_ones_aside()
    {
        File.WriteAllText(Path.Combine(AppDirectory, "App.exe"), "old exe");
        File.WriteAllText(Path.Combine(AppDirectory, "native.dll"), "old dll");
        File.WriteAllText(Path.Combine(AppDirectory, "notes-of-mine.txt"), "untouched");
        var installer = Installer(Package(("App.exe", "new exe"), ("native.dll", "new dll"), ("extra/data.bin", "added")), out var asset);
        Assert.True(installer.CanInstall());

        var reported = new List<double>();
        var package = await installer.DownloadAsync(asset, new SynchronousProgress(reported.Add), TestContext.Current.CancellationToken);
        installer.Apply(package);

        Assert.Equal("new exe", File.ReadAllText(Path.Combine(AppDirectory, "App.exe")));
        Assert.Equal("new dll", File.ReadAllText(Path.Combine(AppDirectory, "native.dll")));
        Assert.Equal("added", File.ReadAllText(Path.Combine(AppDirectory, "extra", "data.bin")));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(AppDirectory, "App.exe.old")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(AppDirectory, "notes-of-mine.txt")));
        Assert.Equal(1.0, reported[^1]);
        Assert.False(File.Exists(package));

        // The next start removes what was set aside, and only that.
        installer.CleanUp();
        Assert.False(File.Exists(Path.Combine(AppDirectory, "App.exe.old")));
        Assert.False(File.Exists(Path.Combine(AppDirectory, "native.dll.old")));
        Assert.True(File.Exists(Path.Combine(AppDirectory, "notes-of-mine.txt")));
        installer.CleanUp();
    }

    [Fact]
    public async Task Replaces_a_program_while_it_is_running()
    {
        // This is what updating really looks like: the program being replaced is the one in use.
        // Windows lets a running program be renamed, though not overwritten or deleted.
        var program = Path.Combine(AppDirectory, "App.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), program);
        using var running = Process.Start(new ProcessStartInfo(program, "-n 60 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Assert.NotNull(running);
        var installer = Installer(Package(("App.exe", "new exe")), out var asset);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.Delete(program));

            var package = await installer.DownloadAsync(asset, null, TestContext.Current.CancellationToken);
            installer.Apply(package);

            Assert.False(running.HasExited);
            Assert.Equal("new exe", File.ReadAllText(program));
            Assert.True(File.Exists(program + ".old"));

            // Still in use: it is left for a later start instead of failing.
            installer.CleanUp();
            Assert.True(File.Exists(program + ".old"));
        }
        finally
        {
            running.Kill();
            await running.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        // The old program has ended, as it has when the app starts again after updating.
        for (var attempt = 0; attempt < 20 && File.Exists(program + ".old"); attempt++)
        {
            installer.CleanUp();
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.False(File.Exists(program + ".old"));
        Assert.Equal("new exe", File.ReadAllText(program));
    }

    [Fact]
    public async Task Refuses_a_package_that_does_not_match_the_published_checksum_or_size()
    {
        var package = Package(("App.exe", "new exe"));
        var tampered = Installer(package, out var asset, sha256: new string('0', 64));
        await Assert.ThrowsAsync<UpdateException>(() => tampered.DownloadAsync(asset, null, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(WorkDirectory));

        var shorter = Installer(package, out var honest);
        await Assert.ThrowsAsync<UpdateException>(
            () => shorter.DownloadAsync(honest with { Size = package.Length + 10 }, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<UpdateException>(
            () => shorter.DownloadAsync(honest with { Size = package.Length - 10 }, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Leaves_the_app_untouched_when_the_package_is_not_the_app()
    {
        File.WriteAllText(Path.Combine(AppDirectory, "App.exe"), "old exe");
        var installer = Installer(Package(("readme.txt", "no executable here")), out var asset);
        var package = await installer.DownloadAsync(asset, null, TestContext.Current.CancellationToken);

        Assert.Throws<UpdateException>(() => installer.Apply(package));

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(AppDirectory, "App.exe")));
        Assert.Equal(["App.exe"], Directory.GetFiles(AppDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Refuses_a_package_that_writes_outside_its_folder()
    {
        File.WriteAllText(Path.Combine(AppDirectory, "App.exe"), "old exe");
        var installer = Installer(Package(("App.exe", "new exe"), ("../outside.txt", "escaped")), out var asset);
        var package = await installer.DownloadAsync(asset, null, TestContext.Current.CancellationToken);

        Assert.Throws<UpdateException>(() => installer.Apply(package));

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(AppDirectory, "App.exe")));
        Assert.False(File.Exists(Path.Combine(_directory, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(WorkDirectory, "outside.txt")));
    }

    [Fact]
    public async Task Puts_everything_back_when_a_file_cannot_be_replaced()
    {
        File.WriteAllText(Path.Combine(AppDirectory, "App.exe"), "old exe");
        File.WriteAllText(Path.Combine(AppDirectory, "locked.dll"), "old dll");
        var installer = Installer(Package(("App.exe", "new exe"), ("locked.dll", "new dll")), out var asset);
        var package = await installer.DownloadAsync(asset, null, TestContext.Current.CancellationToken);

        // Held open without sharing: it can be neither renamed nor replaced.
        using (new FileStream(Path.Combine(AppDirectory, "locked.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<UpdateException>(() => installer.Apply(package));
        }

        Assert.Equal("old exe", File.ReadAllText(Path.Combine(AppDirectory, "App.exe")));
        Assert.Equal("old dll", File.ReadAllText(Path.Combine(AppDirectory, "locked.dll")));
        Assert.False(File.Exists(Path.Combine(AppDirectory, "App.exe.old")));
    }

    [Theory]
    [InlineData("example/App", "App", "example.App")]
    [InlineData("Some-Owner/repo", "App", "Some-Owner.App")]
    [InlineData("", "App", null)]
    [InlineData(null, "App", null)]
    [InlineData("no-slash", "App", null)]
    [InlineData("a/b/c", "App", null)]
    [InlineData("own er/app", "App", null)]
    [InlineData("example/app", "Bad Name", null)]
    public void Names_the_winget_package_after_the_owner_and_the_app(string? repository, string appName, string? expected) =>
        Assert.Equal(expected, WingetPackage.IdentifierFor(repository, appName));

    [Fact]
    public void Knows_it_was_installed_by_winget_from_the_list_winget_keeps_beside_the_files()
    {
        Assert.Null(WingetPackage.Find(AppDirectory, "example.App"));

        // Another package's list, or one that only looks like it, says nothing about this one.
        File.WriteAllText(Path.Combine(AppDirectory, "other.App_Microsoft.Winget.Source_8wekyb3d8bbwe.db"), string.Empty);
        File.WriteAllText(Path.Combine(AppDirectory, "example.App.db"), string.Empty);
        Assert.Null(WingetPackage.Find(AppDirectory, "example.App"));

        File.WriteAllText(Path.Combine(AppDirectory, "example.App_Microsoft.Winget.Source_8wekyb3d8bbwe.db"), string.Empty);
        var package = WingetPackage.Find(AppDirectory, "example.App");
        Assert.Equal("example.App", package!.Identifier);
        Assert.Equal("winget upgrade example.App", package.UpgradeCommand);

        Assert.Null(WingetPackage.Find(AppDirectory, null));
        Assert.Null(WingetPackage.Find(AppDirectory, "*"));
        Assert.Null(WingetPackage.Find(Path.Combine(_directory, "missing"), "example.App"));
    }

    [Fact]
    public async Task Asks_winget_s_repository_whether_it_has_the_version_yet()
    {
        File.WriteAllText(Path.Combine(AppDirectory, "example.App_Microsoft.Winget.Source_8wekyb3d8bbwe.db"), string.Empty);
        var package = WingetPackage.Find(AppDirectory, "example.App")!;
        const string Address = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/e/example/App/1.5.0/example.App.yaml";
        Assert.Equal(Address, package.ManifestAddress("1.5.0"));
        Assert.Null(package.ManifestAddress("../1.5.0"));
        Assert.Null(package.ManifestAddress(string.Empty));

        var handler = new StubHandler(request => request.RequestUri!.AbsoluteUri == Address
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("PackageVersion: 1.5.0") }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = new HttpClient(handler);
        Assert.True(await package.HasVersionAsync(client, "1.5.0", TestContext.Current.CancellationToken));
        Assert.False(await package.HasVersionAsync(client, "1.6.0", TestContext.Current.CancellationToken));
        Assert.False(await package.HasVersionAsync(client, "../1.5.0", TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, static sent => Assert.Null(sent.Headers.Authorization));

        var failing = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<HttpRequestException>(() => package.HasVersionAsync(failing, "1.5.0", TestContext.Current.CancellationToken));
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
