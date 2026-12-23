using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Web.Services;

/// <summary>
/// What the AI says once a form is approved (/orientation/messages/stream, AI team, 23 December 2026): the next
/// topic's opening, or that it knows enough. EventId is where the stream got to (sent back as Last-Event-ID);
/// MessageId is the same for every copy of one message. Channel is where it was said: "text" for the chat, or
/// "voice" when a live call said it aloud, whose transcript already put it in the chat.
/// </summary>
public sealed record OrientationMessage(string EventId, string MessageId, string Text, string Channel)
{
    /// <summary>Said in the chat, not aloud in a call; a "ready" event has no words to show.</summary>
    public bool ShowsInChat => Channel == "text" && Text.Length > 0;

    /// <summary>The event's data, or null when it doesn't read or has no id to keep it once by.</summary>
    public static OrientationMessage? Read(string? eventId, string json)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return null;
        try
        {
            Data? data = JsonSerializer.Deserialize<Data>(json);
            if (data is not { MessageId.Length: > 0 }) return null;
            return new OrientationMessage(eventId, data.MessageId, data.Text?.Trim() ?? "", data.Channel ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Data(
        [property: JsonPropertyName("message_id")] string? MessageId,
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("channel")] string? Channel);
}
