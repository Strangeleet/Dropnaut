using Dropnaut.Core.Twitch;

namespace Dropnaut.Tests;

public class PubSubParserTests
{
    [Fact]
    public void Drop_progress_is_parsed()
    {
        const string message = """{"type":"drop-progress","data":{"drop_id":"d1","channel_id":"7","current_progress_min":14,"required_progress_min":60}}""";
        var parsed = Assert.IsType<DropProgressEvent>(PubSubParser.Parse("user-drop-events.123", message));
        Assert.Equal(new DropProgressEvent("d1", 14, 60), parsed);
    }

    [Fact]
    public void Drop_progress_accepts_numbers_as_text()
    {
        const string message = """{"type":"drop-progress","data":{"drop_id":"d1","current_progress_min":"15","required_progress_min":"60"}}""";
        Assert.Equal(new DropProgressEvent("d1", 15, 60), PubSubParser.Parse("user-drop-events.123", message));
    }

    [Fact]
    public void Drop_claim_carries_the_instance_id()
    {
        const string message = """{"type":"drop-claim","data":{"drop_id":"d1","drop_instance_id":"123#camp#d1"}}""";
        Assert.Equal(new DropClaimReadyEvent("d1", "123#camp#d1"), PubSubParser.Parse("user-drop-events.123", message));
    }

    [Fact]
    public void Drop_claim_without_instance_id_is_ignored()
    {
        const string message = """{"type":"drop-claim","data":{"drop_id":"d1"}}""";
        Assert.Null(PubSubParser.Parse("user-drop-events.123", message));
    }

    [Theory]
    [InlineData("""{"type":"stream-down","server_time":1}""", typeof(StreamDownEvent))]
    [InlineData("""{"type":"stream-up","server_time":1,"play_delay":0}""", typeof(StreamUpEvent))]
    [InlineData("""{"type":"viewcount","server_time":1.5,"viewers":321}""", typeof(ViewerCountEvent))]
    public void Stream_state_messages_are_parsed(string message, Type expected)
    {
        var parsed = PubSubParser.Parse("video-playback-by-id.555", message);
        Assert.IsType(expected, parsed);
        if (parsed is ViewerCountEvent viewers)
        {
            Assert.Equal(new ViewerCountEvent("555", 321), viewers);
        }

        if (parsed is StreamDownEvent down)
        {
            Assert.Equal("555", down.ChannelId);
        }
    }

    [Fact]
    public void Unknown_stream_state_is_ignored()
    {
        Assert.Null(PubSubParser.Parse("video-playback-by-id.555", """{"type":"commercial","length":30}"""));
    }

    [Fact]
    public void Broadcast_change_reports_the_new_game()
    {
        const string message = """{"channel_id":"555","type":"broadcast_settings_update","channel":"x","old_status":"a","status":"b","old_game":"Fortnite","game":"Just Chatting","old_game_id":33214,"game_id":509658}""";
        var parsed = Assert.IsType<BroadcastChangedEvent>(PubSubParser.Parse("broadcast-settings-update.555", message));
        Assert.Equal("555", parsed.ChannelId);
        Assert.Equal("33214", parsed.OldGameId);
        Assert.Equal("509658", parsed.NewGameId);
        Assert.Equal("Just Chatting", parsed.NewGameName);
    }

    [Fact]
    public void Reward_notifications_are_recognised()
    {
        const string reward = """{"type":"create-notification","data":{"notification":{"type":"user_drop_reward_reminder_notification"}}}""";
        var parsed = Assert.IsType<NotificationEvent>(PubSubParser.Parse("onsite-notifications.123", reward));
        Assert.True(parsed.IsDropReward);

        const string other = """{"type":"create-notification","data":{"notification":{"type":"streamup"}}}""";
        Assert.False(Assert.IsType<NotificationEvent>(PubSubParser.Parse("onsite-notifications.123", other)).IsDropReward);

        Assert.Null(PubSubParser.Parse("onsite-notifications.123", """{"type":"read-notifications"}"""));
    }

    [Theory]
    [InlineData("user-drop-events.123", "no es json")]
    [InlineData("user-drop-events.123", "[1,2,3]")]
    [InlineData("tema-desconocido.123", """{"type":"drop-progress","data":{"drop_id":"d"}}""")]
    [InlineData("sin-punto", """{"type":"stream-down"}""")]
    public void Garbage_never_throws(string topic, string message) =>
        Assert.Null(PubSubParser.Parse(topic, message));

    [Fact]
    public void Topics_are_built_from_ids()
    {
        Assert.Equal("user-drop-events.9", PubSubTopics.UserDrops("9"));
        Assert.Equal("onsite-notifications.9", PubSubTopics.UserNotifications("9"));
        Assert.Equal("video-playback-by-id.7", PubSubTopics.StreamState("7"));
        Assert.Equal("broadcast-settings-update.7", PubSubTopics.StreamUpdate("7"));
    }
}

public class HlsPlaylistTests
{
    private const string Master = """
        #EXTM3U
        #EXT-X-TWITCH-INFO:NODE="video-edge",CLUSTER="x"
        #EXT-X-MEDIA:TYPE=VIDEO,GROUP-ID="chunked",NAME="1080p60 (source)",AUTOSELECT=YES,DEFAULT=YES
        #EXT-X-STREAM-INF:BANDWIDTH=8534030,RESOLUTION=1920x1080,CODECS="avc1.64002A,mp4a.40.2",VIDEO="chunked"
        https://video-edge.example.net/v1/playlist/source.m3u8
        #EXT-X-MEDIA:TYPE=VIDEO,GROUP-ID="480p30",NAME="480p",AUTOSELECT=YES,DEFAULT=YES
        #EXT-X-STREAM-INF:BANDWIDTH=1427999,RESOLUTION=852x480,VIDEO="480p30"
        https://video-edge.example.net/v1/playlist/480.m3u8
        #EXT-X-MEDIA:TYPE=VIDEO,GROUP-ID="160p30",NAME="160p",AUTOSELECT=YES,DEFAULT=YES
        #EXT-X-STREAM-INF:BANDWIDTH=288409,RESOLUTION=284x160,VIDEO="160p30"
        https://video-edge.example.net/v1/playlist/160.m3u8
        """;

    private const string Media = """
        #EXTM3U
        #EXT-X-VERSION:3
        #EXT-X-TARGETDURATION:6
        #EXT-X-MEDIA-SEQUENCE:1200
        #EXT-X-PROGRAM-DATE-TIME:2026-12-06T12:00:00.000Z
        #EXTINF:2.000,live
        https://video-edge.example.net/v1/segment/1200.ts
        #EXTINF:2.000,live
        https://video-edge.example.net/v1/segment/1201.ts
        #EXT-X-TWITCH-PREFETCH:https://video-edge.example.net/v1/segment/1202.ts
        """;

    [Fact]
    public void Master_playlist_lists_variants_and_the_lightest_is_last()
    {
        var variants = HlsPlaylist.ParseVariants(Master);
        Assert.Equal(3, variants.Count);
        Assert.Equal("https://video-edge.example.net/v1/playlist/160.m3u8", HlsPlaylist.PickLightestVariant(Master)!.AbsoluteUri);
    }

    [Fact]
    public void Media_playlist_lists_segments_without_prefetch_hints()
    {
        var segments = HlsPlaylist.ParseSegments(Media);
        Assert.Equal(2, segments.Count);
        Assert.EndsWith("/1201.ts", segments[^1].AbsoluteUri);
        Assert.False(HlsPlaylist.IsEnded(Media));
        Assert.True(HlsPlaylist.IsEnded(Media + "\n#EXT-X-ENDLIST\n"));
    }

    [Fact]
    public void Relative_urls_resolve_against_the_playlist_url()
    {
        var segments = HlsPlaylist.ParseSegments("#EXTM3U\n#EXTINF:2.0,\nseg/9.ts\n", new Uri("https://host.example/a/b/list.m3u8"));
        Assert.Equal("https://host.example/a/b/seg/9.ts", Assert.Single(segments).AbsoluteUri);
        Assert.Empty(HlsPlaylist.ParseSegments("#EXTM3U\n#EXTINF:2.0,\nseg/9.ts\n"));
    }

    [Fact]
    public void Empty_or_foreign_text_yields_nothing()
    {
        Assert.Null(HlsPlaylist.PickLightestVariant(string.Empty));
        Assert.Empty(HlsPlaylist.ParseSegments("<html>503</html>"));

        // Only encrypted addresses are followed, wherever they come from.
        const string Mixed = "#EXTM3U\nhttp://plain.example/1.ts\nfile:///C:/Windows/win.ini\nhttps://safe.example/2.ts\n";
        Assert.Equal(["https://safe.example/2.ts"], HlsPlaylist.ParseSegments(Mixed).Select(static uri => uri.AbsoluteUri));
        Assert.Empty(HlsPlaylist.ParseSegments("#EXTM3U\nseg/9.ts\n", new Uri("http://plain.example/a/list.m3u8")));
        Assert.True(HlsPlaylist.LooksLikePlaylist("\n  #EXTM3U\n"));
        Assert.False(HlsPlaylist.LooksLikePlaylist("<html>"));
    }

    [Fact]
    public void Error_documents_are_recognised()
    {
        const string offline = """[{"url":"/api/channel/hls/x.m3u8","error":"Can not find channel","error_code":"transcode_does_not_exist","type":"error"}]""";
        Assert.Equal("Can not find channel", HlsPlaylist.TryReadError(offline));
        Assert.Equal("nope", HlsPlaylist.TryReadError("""{"error":"nope"}"""));
        Assert.Null(HlsPlaylist.TryReadError(Master));
        Assert.NotNull(HlsPlaylist.TryReadError("[{ roto"));
    }
}
