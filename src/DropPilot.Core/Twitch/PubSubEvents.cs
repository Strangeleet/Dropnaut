using System.Globalization;
using System.Text.Json;

namespace DropPilot.Core.Twitch;

/// <summary>A real-time event, already parsed.</summary>
public abstract record PubSubEvent;

/// <summary>Twitch reports the minutes watched for a drop (roughly once a minute).</summary>
public sealed record DropProgressEvent(string DropId, int CurrentMinutes, int RequiredMinutes) : PubSubEvent;

/// <summary>A drop was completed and can now be claimed.</summary>
public sealed record DropClaimReadyEvent(string DropId, string DropInstanceId) : PubSubEvent;

public sealed record StreamDownEvent(string ChannelId) : PubSubEvent;

public sealed record StreamUpEvent(string ChannelId) : PubSubEvent;

public sealed record ViewerCountEvent(string ChannelId, int Viewers) : PubSubEvent;

/// <summary>The channel changed its title or game.</summary>
public sealed record BroadcastChangedEvent(string ChannelId, string? OldGameId, string? NewGameId, string? NewGameName) : PubSubEvent;

/// <summary>On-site notification; reward ones signal that the inventory should be reloaded.</summary>
public sealed record NotificationEvent(string NotificationType) : PubSubEvent
{
    public bool IsDropReward => NotificationType is
        "user_drop_reward_reminder_notification" or
        "quests_viewer_reward_campaign_earned_emote";
}

/// <summary>Names of the topics the app subscribes to.</summary>
public static class PubSubTopics
{
    public const string UserDropsPrefix = "user-drop-events";
    public const string UserNotificationsPrefix = "onsite-notifications";
    public const string StreamStatePrefix = "video-playback-by-id";
    public const string StreamUpdatePrefix = "broadcast-settings-update";

    public static string UserDrops(string userId) => $"{UserDropsPrefix}.{userId}";

    public static string UserNotifications(string userId) => $"{UserNotificationsPrefix}.{userId}";

    public static string StreamState(string channelId) => $"{StreamStatePrefix}.{channelId}";

    public static string StreamUpdate(string channelId) => $"{StreamUpdatePrefix}.{channelId}";
}

/// <summary>Translates the content of a topic message into a typed event.</summary>
public static class PubSubParser
{
    /// <summary>Returns null for messages the app does not need.</summary>
    public static PubSubEvent? Parse(string topic, string messageJson)
    {
        var dot = topic.LastIndexOf('.');
        if (dot <= 0 || dot == topic.Length - 1)
        {
            return null;
        }

        var prefix = topic.AsSpan(0, dot);
        var target = topic[(dot + 1)..];
        try
        {
            using var document = JsonDocument.Parse(messageJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var type = ReadString(root, "type");
            if (prefix.SequenceEqual(PubSubTopics.UserDropsPrefix))
            {
                return ParseDrops(type, root);
            }

            if (prefix.SequenceEqual(PubSubTopics.StreamStatePrefix))
            {
                return type switch
                {
                    "stream-down" => new StreamDownEvent(target),
                    "stream-up" => new StreamUpEvent(target),
                    "viewcount" => new ViewerCountEvent(target, ReadInt(root, "viewers") ?? 0),
                    _ => null,
                };
            }

            if (prefix.SequenceEqual(PubSubTopics.StreamUpdatePrefix))
            {
                return new BroadcastChangedEvent(
                    target,
                    ReadString(root, "old_game_id"),
                    ReadString(root, "game_id"),
                    ReadString(root, "game"));
            }

            if (prefix.SequenceEqual(PubSubTopics.UserNotificationsPrefix))
            {
                if (type == "create-notification" &&
                    root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("notification", out var notification) && notification.ValueKind == JsonValueKind.Object &&
                    ReadString(notification, "type") is { Length: > 0 } notificationType)
                {
                    return new NotificationEvent(notificationType);
                }

                return null;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static PubSubEvent? ParseDrops(string? type, JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            ReadString(data, "drop_id") is not { Length: > 0 } dropId)
        {
            return null;
        }

        return type switch
        {
            "drop-progress" => new DropProgressEvent(
                dropId,
                ReadInt(data, "current_progress_min") ?? 0,
                ReadInt(data, "required_progress_min") ?? 0),
            "drop-claim" when ReadString(data, "drop_instance_id") is { Length: > 0 } instance =>
                new DropClaimReadyEvent(dropId, instance),
            _ => null,
        };
    }

    // The same fields sometimes arrive as text and sometimes as numbers; both are accepted.
    private static string? ReadString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
    }

    private static int? ReadInt(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out var number) => number,
            JsonValueKind.Number when element.TryGetDouble(out var real) => (int)real,
            JsonValueKind.String when int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }
}
