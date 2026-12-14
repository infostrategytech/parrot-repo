namespace Parrot.Application.Tools;

/// <summary>The signed-in Cal.com account: its username (event types are looked up by it), email and time zone.</summary>
public sealed record CalComUser(string Username, string Email, string? TimeZone);

/// <summary>An event type (service) on a Cal.com account. Id is Cal.com's number for it.</summary>
public sealed record CalComEventType(long Id, string Slug, string Name, int DurationMinutes, string BookingUrl, bool Hidden);

/// <summary>A booking to make. Cal.com needs the attendee's name and time zone, and each event type asks for an email
/// or a phone number (international format). RequestId goes in the booking's metadata, so a retry can find it.</summary>
public sealed record CalComNewBooking(
    long EventTypeId, DateTime StartUtc, string AttendeeName, string? AttendeeEmail, string? AttendeePhone, string AttendeeTimeZone, string? Notes, Guid RequestId);

/// <summary>A booking as Cal.com has it. Status is Cal.com's own ("accepted", "cancelled", ...), lower-cased.</summary>
public sealed record CalComBooking(string Uid, DateTime StartUtc, DateTime EndUtc, string? Status);

/// <summary>Why a Cal.com API call failed.</summary>
public enum CalComFailure
{
    /// <summary>The access token was rejected (401).</summary>
    TokenRejected,

    /// <summary>The account no longer lets Parrot make this call (403): it needs signing in again.</summary>
    AccessLost,

    /// <summary>Too many requests or Cal.com is having trouble.</summary>
    Busy,

    /// <summary>Cal.com says the time can't be booked (no one is free then).</summary>
    SlotTaken,

    /// <summary>Anything else.</summary>
    Failed,
}

/// <summary>Cal.com refused or couldn't be reached. The message is for logs; it never carries token details.</summary>
public sealed class CalComException(CalComFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public CalComFailure Failure { get; } = failure;
}

/// <summary>Cal.com's API v2, for one account's profile, event types and bookings.</summary>
public interface ICalComClient
{
    /// <summary>Returns the signed-in account. Throws CalComException.</summary>
    Task<CalComUser> GetCurrentUserAsync(string accessToken, CancellationToken ct);

    /// <summary>Returns the account's event types. Throws CalComException.</summary>
    Task<IReadOnlyList<CalComEventType>> GetEventTypesAsync(string accessToken, string username, CancellationToken ct);

    /// <summary>The start times (UTC) the event type can be booked at within [fromUtc, toUtc). Throws CalComException.</summary>
    Task<IReadOnlyList<DateTime>> GetAvailableStartsAsync(string accessToken, long eventTypeId, DateTime fromUtc, DateTime toUtc, CancellationToken ct);

    /// <summary>Books it. Cal.com has no idempotency: a retry can book twice, so look for it first with
    /// FindBookingAsync. Throws CalComException (SlotTaken when the time isn't free).</summary>
    Task<CalComBooking> CreateBookingAsync(string accessToken, CalComNewBooking booking, CancellationToken ct);

    /// <summary>The booking made for this request id, around this start, if any. Throws CalComException.</summary>
    Task<CalComBooking?> FindBookingAsync(string accessToken, long eventTypeId, DateTime startUtc, Guid requestId, CancellationToken ct);

    /// <summary>The booking, or null when Cal.com has none by that uid. Throws CalComException.</summary>
    Task<CalComBooking?> GetBookingAsync(string accessToken, string uid, CancellationToken ct);

    /// <summary>Cancels it. Throws CalComException.</summary>
    Task CancelBookingAsync(string accessToken, string uid, CancellationToken ct);

    /// <summary>Moves it. Cal.com answers with the booking at its new time, under a new uid. rescheduledBy: the account
    /// owner's email, so the move doesn't wait for the owner to confirm it. Throws CalComException.</summary>
    Task<CalComBooking> RescheduleBookingAsync(string accessToken, string uid, DateTime startUtc, string? rescheduledBy, CancellationToken ct);
}
