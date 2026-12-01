namespace Parrot.Application.Contracts.CalendarEvents;

/// <summary>An event added to Google Calendar. StartsAt and EndsAt are UTC; Link opens it in Google Calendar.</summary>
public sealed record CalendarEventResponse(Guid Id, string Title, DateTime StartsAt, DateTime EndsAt, string TimeZone, string? Link);
