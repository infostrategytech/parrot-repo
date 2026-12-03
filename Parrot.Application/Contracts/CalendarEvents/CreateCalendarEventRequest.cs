namespace Parrot.Application.Contracts.CalendarEvents;

/// <summary>
/// An event for the workspace's Google Calendar, from a conversation. RequestId: chosen once per form, so sending it
/// again never makes a second event. StartsAt: the wall-clock time in TimeZone (the creator's browser zone, an IANA
/// name such as "Africa/Lagos"). Notes go to Google only.
/// </summary>
public sealed record CreateCalendarEventRequest(
    Guid RequestId,
    string? Title,
    DateTime? StartsAt,
    int DurationMinutes,
    string? TimeZone,
    string? Notes);
