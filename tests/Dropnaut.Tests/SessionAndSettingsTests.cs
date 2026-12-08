using System.Text;
using Dropnaut.Core.Auth;
using Dropnaut.Core.Config;
using Dropnaut.Core.Infra;
using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

public sealed class SessionAndSettingsTests : IDisposable
{
    // Made-up values with the same shape as real ones.
    private const string FakeToken = "abcdefghij0123456789klmnopqrst";
    private const string FakeDevice = "0123456789abcdef0123456789abcdef";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dropnaut-tests-" + Guid.NewGuid().ToString("N"));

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
    public void A_session_saved_under_an_earlier_name_of_the_app_is_read_and_moves_to_the_current_name()
    {
        var path = Path.Combine(_directory, "renamed.bin");
        new SessionStore(path, "EarlierName", []).Save(new StoredSession { AccessToken = FakeToken, DeviceId = FakeDevice, Login = "someone" });
        var saved = File.ReadAllBytes(path);

        // Without knowing the earlier name the file cannot be read, and it is left as it was.
        Assert.Null(new SessionStore(path, "NewName", []).Load());
        Assert.Equal(saved, File.ReadAllBytes(path));

        var session = new SessionStore(path, "NewName", ["Unrelated", "EarlierName"]).Load();
        Assert.NotNull(session);
        Assert.Equal(FakeToken, session.AccessToken);
        Assert.Equal(FakeDevice, session.DeviceId);
        Assert.Equal("someone", session.Login);

        // Reading it saved it again under the current name: the earlier one is no longer needed.
        Assert.NotEqual(saved, File.ReadAllBytes(path));
        Assert.Equal(FakeToken, new SessionStore(path, "NewName", []).Load()!.AccessToken);
        Assert.Null(new SessionStore(path, "EarlierName", []).Load());
    }

    [Fact]
    public void A_renamed_app_takes_over_the_data_folder_of_its_earlier_name()
    {
        var root = Path.Combine(_directory, "local");
        Directory.CreateDirectory(Path.Combine(root, "EarlierName", "cache"));
        File.WriteAllText(Path.Combine(root, "EarlierName", "settings.json"), "{}");
        File.WriteAllText(Path.Combine(root, "EarlierName", "cache", "games.json"), "[]");

        var adopted = FormerName.AdoptDataDirectory(root, "NewName", ["NeverUsed", "EarlierName"]);

        Assert.Equal(Path.Combine(root, "EarlierName"), adopted);
        Assert.False(Directory.Exists(Path.Combine(root, "EarlierName")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "NewName", "settings.json")));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(root, "NewName", "cache", "games.json")));

        // Once the current folder exists nothing is taken over again.
        Directory.CreateDirectory(Path.Combine(root, "EarlierName"));
        File.WriteAllText(Path.Combine(root, "EarlierName", "settings.json"), "{\"language\":\"es\"}");
        Assert.Null(FormerName.AdoptDataDirectory(root, "NewName", ["EarlierName"]));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "NewName", "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(root, "EarlierName")));

        Assert.Null(FormerName.AdoptDataDirectory(root, "Another", ["NeverUsed"]));
        Assert.False(Directory.Exists(Path.Combine(root, "Another")));
    }

    [Fact]
    public void A_data_folder_that_cannot_be_moved_whole_is_moved_file_by_file()
    {
        var root = Path.Combine(_directory, "busy");
        var old = Path.Combine(root, "EarlierName");
        Directory.CreateDirectory(Path.Combine(old, "logs"));
        Directory.CreateDirectory(Path.Combine(old, "cache", "images"));
        File.WriteAllText(Path.Combine(old, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(old, "cache", "images", "one.img"), "picture");
        using (new FileStream(Path.Combine(old, "logs", "today.log"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(old, FormerName.AdoptDataDirectory(root, "NewName", ["EarlierName"]));
        }

        // What could be moved is under the new name and no longer under the old one.
        Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "NewName", "settings.json")));
        Assert.Equal("picture", File.ReadAllText(Path.Combine(root, "NewName", "cache", "images", "one.img")));
        Assert.False(File.Exists(Path.Combine(old, "settings.json")));
        Assert.False(Directory.Exists(Path.Combine(old, "cache")));

        // The file that was in use stayed where it was, and so did the folders around it.
        Assert.True(File.Exists(Path.Combine(old, "logs", "today.log")));
        Assert.False(File.Exists(Path.Combine(root, "NewName", "logs", "today.log")));
    }

    [Fact]
    public void A_data_folder_none_of_whose_files_can_be_moved_is_not_taken_over()
    {
        var root = Path.Combine(_directory, "all-busy");
        var old = Path.Combine(root, "EarlierName");
        Directory.CreateDirectory(Path.Combine(old, "logs"));
        using (new FileStream(Path.Combine(old, "logs", "today.log"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Null(FormerName.AdoptDataDirectory(root, "NewName", ["EarlierName"]));
        }

        // No empty folder under the new name: the next start tries again.
        Assert.False(Directory.Exists(Path.Combine(root, "NewName")));
        Assert.Equal(Path.Combine(root, "EarlierName"), FormerName.AdoptDataDirectory(root, "NewName", ["EarlierName"]));
        Assert.True(File.Exists(Path.Combine(root, "NewName", "logs", "today.log")));
    }

    [Theory]
    [InlineData("\"C:\\Apps\\Thing\\Thing.exe\" --minimized", "C:\\Apps\\Thing\\Thing.exe")]
    [InlineData("\"C:\\Program Files\\Thing\\Thing.exe\"", "C:\\Program Files\\Thing\\Thing.exe")]
    [InlineData("C:\\Apps\\Thing.exe --flag", "C:\\Apps\\Thing.exe")]
    [InlineData("  C:\\Apps\\Thing.exe  ", "C:\\Apps\\Thing.exe")]
    [InlineData("\"unfinished", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_program_of_a_start_up_command_is_found(string? command, string? expected)
    {
        Assert.Equal(expected, FormerName.ExecutableOf(command));
    }

    [Fact]
    public void Only_the_apps_own_start_up_entry_under_an_earlier_name_is_taken_for_a_leftover()
    {
        var own = Path.Combine(_directory, "app");
        var elsewhere = Path.Combine(_directory, "other-program");
        Directory.CreateDirectory(own);
        Directory.CreateDirectory(elsewhere);
        var current = Path.Combine(own, "NewName.exe");
        File.WriteAllText(Path.Combine(elsewhere, "EarlierName.exe"), "another program with the same name");

        // The earlier executable in this copy's folder (updated in place), still there or not.
        Assert.True(FormerName.IsLeftoverStartupCommand($"\"{Path.Combine(own, "EarlierName.exe")}\" --minimized", "EarlierName", current));
        Assert.True(FormerName.IsLeftoverStartupCommand($"\"{Path.Combine(own.ToUpperInvariant(), "earliername.EXE")}\"", "EarlierName", current));

        // Somewhere else: only when that file is gone, as after moving the app's folder.
        Assert.True(FormerName.IsLeftoverStartupCommand($"\"{Path.Combine(_directory, "moved-away", "EarlierName.exe")}\" --minimized", "EarlierName", current));
        Assert.False(FormerName.IsLeftoverStartupCommand($"\"{Path.Combine(elsewhere, "EarlierName.exe")}\" --minimized", "EarlierName", current));

        // Entries that run something else are never the app's.
        Assert.False(FormerName.IsLeftoverStartupCommand($"\"{Path.Combine(own, "Launcher.exe")}\" EarlierName.exe", "EarlierName", current));
        Assert.False(FormerName.IsLeftoverStartupCommand(null, "EarlierName", current));
        Assert.False(FormerName.IsLeftoverStartupCommand("", "EarlierName", current));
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
        fresh.SkippedUpdate = "v1.5.0";
        fresh.SeenVersion = "1.4.0";
        store.Save(fresh.Clone());

        var loaded = store.Load();
        Assert.Equal("v1.5.0", loaded.SkippedUpdate);
        Assert.Equal("1.4.0", loaded.SeenVersion);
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
    public void The_sign_in_browser_is_not_started_as_an_automated_one()
    {
        var folder = Path.Combine(Path.GetTempPath(), "sign-in profile");
        var arguments = BrowserLogin.BuildArguments(ClientProfile.AndroidApp, folder, 50123);
        Assert.Contains("--remote-debugging-port=50123", arguments);
        Assert.Contains("--user-data-dir=" + folder, arguments);
        Assert.Equal(BrowserLogin.BuildLoginUri(ClientProfile.AndroidApp).AbsoluteUri, arguments[^1]);

        // Each of these makes the browser tell pages it is automated, and Google then refuses to
        // sign in: nobody whose Twitch account uses Google could get in.
        Assert.DoesNotContain(arguments, static argument =>
            argument is "--enable-automation" or "--remote-debugging-pipe" or "--remote-debugging-port=0"
            || argument.StartsWith("--headless", StringComparison.Ordinal));
        Assert.Throws<ArgumentOutOfRangeException>(() => BrowserLogin.BuildArguments(ClientProfile.AndroidApp, folder, 0));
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
