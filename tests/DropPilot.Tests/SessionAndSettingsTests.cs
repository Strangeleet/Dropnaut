using System.Text;
using DropPilot.Core.Auth;
using DropPilot.Core.Config;
using DropPilot.Core.Infra;
using DropPilot.Core.Twitch;

namespace DropPilot.Tests;

public sealed class SessionAndSettingsTests : IDisposable
{
    // Made-up values with the same shape as real ones.
    private const string FakeToken = "abcdefghij0123456789klmnopqrst";
    private const string FakeDevice = "0123456789abcdef0123456789abcdef";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "droppilot-tests-" + Guid.NewGuid().ToString("N"));

    public SessionAndSettingsTests() => Directory.CreateDirectory(_directory);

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

    private static byte[] Jar(bool withToken = true, bool withDevice = true)
    {
        var builder = new StringBuilder("{\"twitch.tv|\":{");
        if (withDevice)
        {
            builder.Append($"\"unique_id\":{{\"key\":\"unique_id\",\"value\":\"{FakeDevice}\",\"domain\":\"twitch.tv\"}}");
        }

        builder.Append("},\"www.twitch.tv|\":{\"persistent\":{\"key\":\"persistent\",\"value\":\"1%3A%3Axyz\"}");
        if (withToken)
        {
            builder.Append($",\"auth-token\":{{\"key\":\"auth-token\",\"value\":\"{FakeToken}\",\"domain\":\"www.twitch.tv\"}}");
        }

        builder.Append("},\"example.com|\":{\"auth-token\":{\"key\":\"auth-token\",\"value\":\"de-otro-sitio-000000\"}}}");
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    [Fact]
    public void Cookie_jar_yields_token_and_device_id()
    {
        var credentials = ExistingSessionImporter.ParseCredentials(Jar());
        Assert.NotNull(credentials);
        Assert.Equal(FakeToken, credentials.AccessToken);
        Assert.Equal(FakeDevice, credentials.DeviceId);
    }

    [Fact]
    public void Cookie_jar_with_byte_order_mark_is_accepted()
    {
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Jar()];
        Assert.Equal(FakeToken, ExistingSessionImporter.ParseCredentials(withBom)!.AccessToken);
    }

    [Fact]
    public void Cookie_jar_without_twitch_token_yields_nothing()
    {
        Assert.Null(ExistingSessionImporter.ParseCredentials(Jar(withToken: false)));
        Assert.Null(ExistingSessionImporter.ParseCredentials("no es json"u8));
        Assert.Null(ExistingSessionImporter.ParseCredentials("[]"u8));
        Assert.Null(ExistingSessionImporter.ParseCredentials(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Cookie_jar_without_device_id_still_yields_the_token()
    {
        var credentials = ExistingSessionImporter.ParseCredentials(Jar(withDevice: false));
        Assert.Equal(FakeToken, credentials!.AccessToken);
        Assert.Null(credentials.DeviceId);
    }

    [Fact]
    public void Preferences_are_read_with_their_type_wrappers()
    {
        const string json = """
            {
              "autostart_tray": true,
              "exclude": {"__type": "set", "data": ["Juego Aburrido"]},
              "priority": ["Fortnite", "Diablo IV", "fortnite", ""],
              "priority_mode": {"__type": "PriorityMode", "data": 0},
              "available_drops_check": false,
              "enable_badges_emotes": true,
              "tray_notifications": false,
              "language": "English"
            }
            """;
        var preferences = ExistingSessionImporter.ParsePreferences(Encoding.UTF8.GetBytes(json));
        Assert.NotNull(preferences);
        Assert.Equal(PriorityMode.PriorityOnly, preferences.PriorityMode);
        Assert.Equal(["Juego Aburrido"], preferences.Exclude);
        Assert.False(preferences.VerifyChannelDrops);
        Assert.True(preferences.IncludeBadgesAndEmotes);

        var settings = new AppSettings();
        ExistingSessionImporter.Apply(preferences, settings);
        Assert.Equal(["Fortnite", "Diablo IV"], settings.Priority);
        Assert.Equal(["Juego Aburrido"], settings.Exclude);
        Assert.Equal(PriorityMode.PriorityOnly, settings.PriorityMode);
        Assert.False(settings.VerifyChannelDrops);
        Assert.False(settings.Notifications);
        // How the app starts and what its window does are never changed by an import.
        Assert.False(settings.StartWithWindows);
        Assert.True(settings.StartHiddenWithWindows);
        Assert.Equal(CloseAction.Ask, settings.CloseAction);
    }

    [Fact]
    public void Preferences_tolerate_plain_values_and_missing_keys()
    {
        var preferences = ExistingSessionImporter.ParsePreferences("""{"priority":["A"],"exclude":["B"],"priority_mode":2}"""u8);
        Assert.NotNull(preferences);
        Assert.Equal(PriorityMode.LowAvailabilityFirst, preferences.PriorityMode);
        Assert.Equal(["B"], preferences.Exclude);
        Assert.Null(preferences.Notifications);

        var settings = new AppSettings { Notifications = true, PriorityMode = PriorityMode.EndingSoonest };
        ExistingSessionImporter.Apply(ExistingSessionImporter.ParsePreferences("{}"u8)!, settings);
        Assert.True(settings.Notifications);
        Assert.Equal(PriorityMode.EndingSoonest, settings.PriorityMode);

        Assert.Null(ExistingSessionImporter.ParsePreferences("[1]"u8));
        Assert.Null(ExistingSessionImporter.ParsePreferences("roto"u8));
    }

    [Fact]
    public void Source_directory_is_found_in_the_preferred_folder_or_a_parent()
    {
        var nested = Path.Combine(_directory, "a", "b", "c");
        Directory.CreateDirectory(nested);
        Assert.Null(ExistingSessionImporter.FindSourceDirectory(null, nested, maxLevels: 2));

        File.WriteAllBytes(Path.Combine(_directory, "a", ExistingSessionImporter.CookieJarFileName), Jar());
        Assert.Equal(Path.Combine(_directory, "a"), ExistingSessionImporter.FindSourceDirectory(null, nested, maxLevels: 2));
        Assert.Null(ExistingSessionImporter.FindSourceDirectory(null, nested, maxLevels: 1));

        var other = Path.Combine(_directory, "otro");
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(other, ExistingSessionImporter.CookieJarFileName), Jar());
        Assert.Equal(other, ExistingSessionImporter.FindSourceDirectory(other, nested));
    }

    [Fact]
    public void Session_is_stored_encrypted_and_survives_a_round_trip()
    {
        var path = Path.Combine(_directory, "session.bin");
        var store = new SessionStore(path);
        Assert.False(store.Exists);
        Assert.Null(store.Load());

        store.Save(new StoredSession
        {
            AccessToken = FakeToken,
            DeviceId = FakeDevice,
            UserId = "100000001",
            Login = "sampleuser",
            SavedAt = Make.Now,
        });

        Assert.True(store.Exists);
        var raw = File.ReadAllBytes(path);
        Assert.DoesNotContain(FakeToken, Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain(FakeToken, Encoding.Latin1.GetString(raw));
        Assert.DoesNotContain(FakeToken, Encoding.Unicode.GetString(raw));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(FakeToken, loaded.AccessToken);
        Assert.Equal(FakeDevice, loaded.DeviceId);
        Assert.Equal("sampleuser", loaded.Login);

        store.Clear();
        Assert.False(store.Exists);
    }

    [Fact]
    public void Corrupt_session_file_is_treated_as_missing()
    {
        var path = Path.Combine(_directory, "session.bin");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]);
        Assert.Null(new SessionStore(path).Load());
    }

    [Fact]
    public void Settings_round_trip_and_survive_a_corrupt_file()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new SettingsStore(path);
        var fresh = store.Load();
        Assert.False(fresh.StartWithWindows);
        Assert.Empty(fresh.Priority);

        fresh.Priority = ["Fortnite", "Palworld"];
        fresh.Exclude = ["X"];
        fresh.PriorityMode = PriorityMode.LowAvailabilityFirst;
        fresh.CloseAction = CloseAction.Exit;
        store.Save(fresh);

        var loaded = store.Load();
        Assert.Equal(["Fortnite", "Palworld"], loaded.Priority);
        Assert.Equal(PriorityMode.LowAvailabilityFirst, loaded.PriorityMode);
        Assert.Equal(CloseAction.Exit, loaded.CloseAction);
        Assert.Contains("\"priorityMode\": \"LowAvailabilityFirst\"", File.ReadAllText(path));
        Assert.Contains("\"closeAction\": \"Exit\"", File.ReadAllText(path));

        File.WriteAllText(path, "{ esto no es json");
        var recovered = store.Load();
        Assert.Empty(recovered.Priority);
    }

    [Fact]
    public void A_new_installation_asks_what_the_close_button_does_and_starts_hidden_only_with_Windows()
    {
        var fresh = new SettingsStore(Path.Combine(_directory, "settings.json")).Load();
        Assert.Equal(CloseAction.Ask, fresh.CloseAction);
        Assert.True(fresh.MinimizeToTray);
        Assert.False(fresh.StartWithWindows);
        Assert.True(fresh.StartHiddenWithWindows);
    }

    [Theory]
    [InlineData("\"closeToTray\": true", CloseAction.Ask)]
    [InlineData("\"closeToTray\": false", CloseAction.Exit)]
    [InlineData("\"closeToTray\": false, \"closeAction\": \"Tray\"", CloseAction.Tray)]
    [InlineData("\"closeToTray\": true, \"closeAction\": \"Exit\"", CloseAction.Exit)]
    [InlineData("\"closeAction\": \"Tray\"", CloseAction.Tray)]
    public void Settings_of_an_earlier_version_keep_only_a_deliberate_choice(string json, CloseAction expected)
    {
        var path = Path.Combine(_directory, "settings.json");

        // "startMinimized" used to hide the window on every start; it is no longer an option.
        File.WriteAllText(path, "{ \"startMinimized\": true, \"startWithWindows\": true, " + json + " }");
        var store = new SettingsStore(path);
        var loaded = store.Load();
        Assert.Equal(expected, loaded.CloseAction);
        Assert.Null(loaded.CloseToTray);
        Assert.True(loaded.StartWithWindows);
        Assert.True(loaded.StartHiddenWithWindows);

        // Once saved, the old names are gone and the choice stays as it was read.
        store.Save(loaded);
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("closeToTray", text);
        Assert.DoesNotContain("startMinimized", text);
        Assert.Equal(expected, store.Load().CloseAction);
    }

    [Fact]
    public void Login_url_and_token_extraction()
    {
        var profile = ClientProfile.AndroidApp;
        var login = BrowserLogin.BuildLoginUri(profile);
        Assert.Equal("www.twitch.tv", login.Host);
        Assert.Equal("/login", login.AbsolutePath);
        Assert.Contains("client_id=" + profile.ClientId, login.Query);
        Assert.Contains("response_type%3Dtoken", login.Query);
        Assert.Contains("redirect_uri%3Dhttps%253A%252F%252Fwww.twitch.tv%252F", login.Query);

        Assert.Equal(FakeToken, BrowserLogin.ExtractToken($"https://www.twitch.tv/#access_token={FakeToken}&scope=&token_type=bearer", profile));
        Assert.Equal(FakeToken, BrowserLogin.ExtractToken($"https://www.twitch.tv/#scope=&access_token={FakeToken}", profile));
        Assert.Null(BrowserLogin.ExtractToken("https://www.twitch.tv/login?client_id=x", profile));
        Assert.Null(BrowserLogin.ExtractToken("https://www.twitch.tv/#error=access_denied", profile));
        // A foreign page cannot pass itself off as the redirect page.
        Assert.Null(BrowserLogin.ExtractToken($"https://example.com/#access_token={FakeToken}", profile));
        Assert.Null(BrowserLogin.ExtractToken($"https://www.twitch.tv.example.com/#access_token={FakeToken}", profile));
    }

    [Fact]
    public void Secrets_never_reach_the_log()
    {
        var redactor = new SecretRedactor();
        redactor.Register(FakeToken);
        var log = new ActivityLog(redactor: redactor);
        LogEntry? seen = null;
        log.EntryAdded += entry => seen = entry;

        log.Error($"failure with Authorization: OAuth {FakeToken}", $"detail {FakeToken}");

        Assert.NotNull(seen);
        Assert.DoesNotContain(FakeToken, seen.Message);
        Assert.DoesNotContain(FakeToken, seen.Detail);
        Assert.Contains("[redacted]", seen.Message);
        Assert.All(log.Snapshot(), entry => Assert.DoesNotContain(FakeToken, ActivityLog.FormatLine(entry)));
    }

    [Fact]
    public void Device_cookie_is_read_from_a_set_cookie_header()
    {
        Assert.Equal("abc123", AuthApi.ParseCookie("unique_id=abc123; Path=/; Domain=.twitch.tv; Secure", "unique_id"));
        Assert.Null(AuthApi.ParseCookie("unique_id_durable=abc123; Path=/", "unique_id"));
        Assert.Equal(32, AuthApi.GenerateDeviceId().Length);
        Assert.NotEqual(AuthApi.GenerateDeviceId(), AuthApi.GenerateDeviceId());
    }

    [Fact]
    public void User_agent_is_stable_per_device()
    {
        var profile = ClientProfile.AndroidApp;
        Assert.Equal(profile.UserAgentFor(FakeDevice), profile.UserAgentFor(FakeDevice));
        Assert.Contains(profile.UserAgentFor(FakeDevice), profile.UserAgents);
    }
}
