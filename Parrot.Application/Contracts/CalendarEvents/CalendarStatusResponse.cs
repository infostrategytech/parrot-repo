using System.Text.Json.Serialization;

namespace Parrot.Application.Contracts.CalendarEvents;

/// <summary>Whether the team can add events now.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CalendarStatus>))]
public enum CalendarStatus
{
    /// <summary>No Google Calendar connected (or connecting wasn't finished): the owner connects it on the Tools page.</summary>
    NotConnected,

    Connected,

    /// <summary>Google stopped accepting it: the owner reconnects it on the Tools page.</summary>
    NeedsAttention,
}

/// <summary>Whether the workspace's Google Calendar can take events, for the inbox's event form.
/// AllowDoubleBooking: when true, the booking guard is bypassed and events can be added to any time slot.</summary>
public sealed record CalendarStatusResponse(CalendarStatus Status, bool AllowDoubleBooking = false);
