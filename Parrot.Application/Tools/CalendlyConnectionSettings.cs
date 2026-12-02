using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Application.Tools;

/// <summary>
/// Calendly-specific settings stored in ToolConnection.SettingsJson. Pending is true while the workspace is still
/// choosing which event types to offer (between CompleteAsync and ConfigureAsync); false once confirmed.
/// </summary>
public sealed class CalendlyConnectionSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [JsonPropertyName("userUri")]
    public string UserUri { get; set; } = string.Empty;

    [JsonPropertyName("eventTypes")]
    public List<CalendlyStoredEventType> EventTypes { get; set; } = [];

    [JsonPropertyName("booksInChat")]
    public bool BooksInChat { get; set; }

    [JsonPropertyName("pending")]
    public bool Pending { get; set; }

    public static CalendlyConnectionSettings? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<CalendlyConnectionSettings>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>One event type kept in the connection's settings, with enough data to generate links without re-fetching.</summary>
public sealed class CalendlyStoredEventType
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("schedulingUrl")]
    public string SchedulingUrl { get; set; } = string.Empty;

    [JsonPropertyName("durationMinutes")]
    public int DurationMinutes { get; set; }

    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("hidden")]
    public bool Hidden { get; set; }

    [JsonPropertyName("paid")]
    public bool Paid { get; set; }
}
