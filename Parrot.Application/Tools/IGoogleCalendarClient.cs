namespace Parrot.Application.Tools;

/// <summary>
/// An event for the account's main calendar. Id: chosen by Parrot (lowercase hex), so sending it twice keeps one.
/// Start and End are wall-clock times in TimeZone, an IANA name.
/// </summary>
public sealed record GoogleCalendarEvent(string Id, string Summary, string? Description, DateTime Start, DateTime End, string TimeZone);

/// <summary>Why Google didn't take an event.</summary>
public enum GoogleCalendarFailure
{
    /// <summary>The access token was refused (401): a fresh one may still work.</summary>
    TokenRejected,

    /// <summary>The account no longer lets Parrot add events: it needs reconnecting.</summary>
    AccessLost,

    /// <summary>Too many requests, or Google is having trouble: worth trying again shortly.</summary>
    Busy,

    /// <summary>Anything else.</summary>
    Failed,
}

/// <summary>Google refused or couldn't be reached. The message is for logs; it never carries a token or event details.</summary>
public sealed class GoogleCalendarException(GoogleCalendarFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public GoogleCalendarFailure Failure { get; } = failure;
}

/// <summary>Google Calendar's events API, for one account's main calendar.</summary>
public interface IGoogleCalendarClient
{
    /// <summary>Adds the event and returns its link in Google Calendar. An event with this id already there is
    /// taken as this one (a retry), and its link returned. Throws GoogleCalendarException.</summary>
    Task<string?> InsertEventAsync(string accessToken, GoogleCalendarEvent calendarEvent, CancellationToken ct);

    /// <summary>Removes the event. A 404 (already gone or never existed) is treated as success. Throws GoogleCalendarException.</summary>
    Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct);

    /// <summary>Replaces the start, end and time zone of an existing event. Throws GoogleCalendarException.</summary>
    Task UpdateEventTimesAsync(string accessToken, string eventId, DateTime start, DateTime end, string timeZone, CancellationToken ct);

    /// <summary>Returns the busy intervals (UTC) on the main calendar that overlap [fromUtc, toUtc). Throws GoogleCalendarException.</summary>
    Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> ListBusyPeriodsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, CancellationToken ct);
}
