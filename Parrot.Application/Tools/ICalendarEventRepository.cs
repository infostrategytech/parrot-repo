using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>The appointments added to a workspace's Google Calendar or Cal.com. Every lookup names the workspace.</summary>
public interface ICalendarEventRepository
{
    Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, CancellationToken ct);

    /// <summary>False when the workspace already has an event with this id (the same request, sent twice at once).</summary>
    Task<bool> TryAddAsync(CalendarEvent calendarEvent, CancellationToken ct);

    /// <summary>Marks the event cancelled. False when nothing matched (already cancelled or not found).</summary>
    Task<bool> TryCancelAsync(string workspaceId, Guid id, DateTime cancelledAt, CancellationToken ct);

    /// <summary>Updates start, end and time zone. False when the event wasn't found or is cancelled.</summary>
    Task<bool> TryUpdateTimesAsync(string workspaceId, Guid id, DateTime startsAt, DateTime endsAt, string timeZone, CancellationToken ct);

    /// <summary>Names the catalog service a booking is for. False when there's no such booking.</summary>
    Task<bool> TrySetProductAsync(string workspaceId, Guid id, Guid productId, CancellationToken ct);

    /// <summary>Records the provider's booking (its id and times) on an active appointment: after a Cal.com booking is
    /// made, or moved (Cal.com gives a moved booking a new id). False when it wasn't found or is cancelled.</summary>
    Task<bool> TrySetBookingAsync(string workspaceId, Guid id, string externalId, DateTime startsAt, DateTime endsAt, string? link, CancellationToken ct);

    /// <summary>Removes an appointment whose booking was never made (no provider id yet), after the provider refused
    /// it, so a retry books afresh. False when nothing matched.</summary>
    Task<bool> TryDeleteUnbookedAsync(string workspaceId, Guid id, CancellationToken ct);

    /// <summary>True when any active (non-cancelled) Google Calendar event in the workspace overlaps [startsAt, endsAt),
    /// optionally excluding one event (e.g. the one being rescheduled). Other tools' bookings are on other calendars.</summary>
    Task<bool> HasOverlapAsync(string workspaceId, DateTime startsAt, DateTime endsAt, Guid? excludeId, CancellationToken ct);
}
