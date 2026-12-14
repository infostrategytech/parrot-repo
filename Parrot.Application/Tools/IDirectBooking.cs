using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;

namespace Parrot.Application.Tools;

/// <summary>
/// A booking tool where the agent books the time itself, from a conversation. Each tool keeps its own rules (Google
/// Calendar's overlap guard, Cal.com's services). Failures are ValidationException when trying again won't help,
/// ServiceUnavailableException when it might, and NotFoundException for a conversation or appointment that isn't the
/// workspace's.
/// </summary>
public interface IDirectBooking : ISchedulingProvider
{
    /// <summary>Whether a booking is for one of the tool's services (IBookingLinks.GetOptionsAsync), chosen by OptionId.</summary>
    bool RequiresOption { get; }

    Task<SchedulingAvailability> CheckAvailabilityAsync(string workspaceId, AvailabilityRequest request, CancellationToken ct);

    Task<CalendarEventResponse> BookAsync(
        string workspaceId, string authorName, Guid channelConnectionId, string? sender, BookAppointmentRequest request, CancellationToken ct);

    /// <summary>Cancels an appointment this tool booked. Cancelling one already cancelled does nothing.</summary>
    Task CancelAsync(string workspaceId, string authorName, Guid eventId, CancellationToken ct);

    /// <summary>Moves an appointment this tool booked. Tools that book services keep the service's length and ignore
    /// durationMinutes.</summary>
    Task<CalendarEventResponse> RescheduleAsync(
        string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, int durationMinutes, CancellationToken ct);
}
