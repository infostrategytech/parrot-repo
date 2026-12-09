using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Application.Tools;

/// <summary>
/// Google Calendar-specific settings stored in ToolConnection.SettingsJson.
/// </summary>
public sealed class GoogleCalendarConnectionSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>When true, the booking guard is bypassed: create_appointment and reschedule_appointment
    /// will add events even if the calendar already has an event at that time.</summary>
    [JsonPropertyName("allowDoubleBooking")]
    public bool AllowDoubleBooking { get; set; }

    public static GoogleCalendarConnectionSettings? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GoogleCalendarConnectionSettings>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
