using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>The events a workspace's team added to Google Calendar. Every lookup names the workspace.</summary>
public interface ICalendarEventRepository
{
    Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, CancellationToken ct);

    /// <summary>False when the workspace already has an event with this id (the same request, sent twice at once).</summary>
    Task<bool> TryAddAsync(CalendarEvent calendarEvent, CancellationToken ct);

    /// <summary>Marks the event cancelled. False when nothing matched (already cancelled or not found).</summary>
    Task<bool> TryCancelAsync(string workspaceId, Guid id, DateTime cancelledAt, CancellationToken ct);

    /// <summary>Updates start, end and time zone. False when the event wasn't found or is cancelled.</summary>
    Task<bool> TryUpdateTimesAsync(string workspaceId, Guid id, DateTime startsAt, DateTime endsAt, string timeZone, CancellationToken ct);

    /// <summary>True when any active (non-cancelled) event in the workspace overlaps [startsAt, endsAt),
    /// optionally excluding one event (e.g. the one being rescheduled).</summary>
    Task<bool> HasOverlapAsync(string workspaceId, DateTime startsAt, DateTime endsAt, Guid? excludeId, CancellationToken ct);
}
