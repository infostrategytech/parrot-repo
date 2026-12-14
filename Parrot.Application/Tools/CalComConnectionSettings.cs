using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Application.Tools;

/// <summary>
/// Cal.com settings stored in ToolConnection.SettingsJson. Pending is true while the workspace is still choosing which
/// services (event types) to offer, between signing in and saving; false once confirmed.
/// </summary>
public sealed class CalComConnectionSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The account's Cal.com username: event types and free times are looked up by it.</summary>
    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    /// <summary>The account's own time zone, as Cal.com gives it.</summary>
    [JsonPropertyName("timeZone")]
    public string? TimeZone { get; set; }

    [JsonPropertyName("eventTypes")]
    public List<CalComStoredEventType> EventTypes { get; set; } = [];

    [JsonPropertyName("pending")]
    public bool Pending { get; set; }

    public static CalComConnectionSettings? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<CalComConnectionSettings>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>One Cal.com event type kept in the connection's settings, with enough to share or book it without
/// asking Cal.com again. Id is Cal.com's number for it, as text (the id the Tools page sends back when choosing).</summary>
public sealed class CalComStoredEventType
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("bookingUrl")]
    public string BookingUrl { get; set; } = string.Empty;

    [JsonPropertyName("durationMinutes")]
    public int DurationMinutes { get; set; }

    [JsonPropertyName("hidden")]
    public bool Hidden { get; set; }
}
