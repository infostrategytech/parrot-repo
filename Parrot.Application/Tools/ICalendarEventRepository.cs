using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>The events a workspace's team added to Google Calendar. Every lookup names the workspace.</summary>
public interface ICalendarEventRepository
{
    Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, CancellationToken ct);

    /// <summary>False when the workspace already has an event with this id (the same request, sent twice at once).</summary>
    Task<bool> TryAddAsync(CalendarEvent calendarEvent, CancellationToken ct);
}
