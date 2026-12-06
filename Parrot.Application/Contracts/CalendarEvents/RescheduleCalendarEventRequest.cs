namespace Parrot.Application.Contracts.CalendarEvents;

/// <summary>
/// New time for an existing calendar event. NewStartsAt is the wall-clock time in TimeZone (the creator's browser
/// zone, an IANA name such as "Africa/Lagos"). DurationMinutes: 5 to 720.
/// </summary>
public sealed record RescheduleCalendarEventRequest(
    DateTime NewStartsAt,
    int DurationMinutes,
    string? TimeZone);
