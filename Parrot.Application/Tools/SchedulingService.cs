using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// An agent's booking, whichever tool it books through. New bookings go to the agent's own booking tool
/// (IAgentSchedulingProvider); a booking already made is cancelled or moved by the tool that made it. A tool that
/// can't do what's asked says which way of booking to use instead.
/// </summary>
public sealed class SchedulingService(
    IEnumerable<ISchedulingProvider> providers,
    IAgentSchedulingProvider agentTool,
    ICalendarEventRepository events,
    Payments.IPaymentOrderRepository? orders = null)
{
    public const string NoSchedulingTool = "No scheduling tool is connected. The owner can connect one on the Tools page.";
    public const string NotLinkBased = "Booking options and links are only available when booking_type is \"link\" or booking_options_required is true. Use check_availability and create_appointment.";
    public const string CheckNotDirect = "check_availability is only available when booking_type is \"direct\". Use get_booking_options for link-based booking.";
    public const string BookNotDirect = "create_appointment is only available when booking_type is \"direct\". Use get_booking_options and create_scheduling_link instead.";

    public async Task<AgentSchedulingStatus> GetStatusAsync(string workspaceId, string? agentId, CancellationToken ct)
    {
        if (await FindAsync(workspaceId, agentId, ct) is not { } provider)
        {
            return new AgentSchedulingStatus(new SchedulingStatus(CalendarStatus.NotConnected), null, false);
        }

        SchedulingStatus status = await provider.GetStatusAsync(workspaceId, ct);
        if (status.Status != CalendarStatus.Connected)
        {
            return new AgentSchedulingStatus(status, null, false);
        }

        return provider is IDirectBooking direct
            ? new AgentSchedulingStatus(status, "direct", direct.RequiresOption)
            : new AgentSchedulingStatus(status, "link", false);
    }

    public async Task<IReadOnlyList<BookingOption>> GetOptionsAsync(string workspaceId, string? agentId, CancellationToken ct) =>
        await (await LinksAsync(workspaceId, agentId, ct)).GetOptionsAsync(workspaceId, ct);

    public async Task<BookingLinkResponse> CreateLinkAsync(string workspaceId, string? agentId, string optionId, CancellationToken ct) =>
        await (await LinksAsync(workspaceId, agentId, ct)).CreateLinkAsync(workspaceId, optionId, ct);

    public async Task<SchedulingAvailability> CheckAvailabilityAsync(string workspaceId, string? agentId, AvailabilityRequest request, CancellationToken ct) =>
        await (await DirectAsync(workspaceId, agentId, CheckNotDirect, ct)).CheckAvailabilityAsync(workspaceId, request, ct);

    /// <param name="productId">The catalog service it's a booking for, when the agent named one: the booking keeps it, so a cart for it can be checked against it.</param>
    public async Task<CalendarEventResponse> BookAsync(
        string workspaceId, string? agentId, string authorName, Guid channelConnectionId, string? sender, BookAppointmentRequest request, CancellationToken ct,
        Guid? productId = null)
    {
        CalendarEventResponse booked = await (await DirectAsync(workspaceId, agentId, BookNotDirect, ct)).BookAsync(workspaceId, authorName, channelConnectionId, sender, request, ct);
        if (productId is { } service && service != Guid.Empty)
        {
            await events.TrySetProductAsync(workspaceId, booked.Id, service, CancellationToken.None);
        }

        return booked;
    }

    public async Task CancelAsync(string workspaceId, string authorName, Guid eventId, CancellationToken ct) =>
        await (await BookedWithAsync(workspaceId, eventId, ct)).CancelAsync(workspaceId, authorName, eventId, ct);

    /// <summary>Moves a booking; any order made for it gets the new time, so the rest of a deposit falls due from it.</summary>
    public async Task<CalendarEventResponse> RescheduleAsync(
        string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, int durationMinutes, CancellationToken ct)
    {
        CalendarEventResponse moved = await (await BookedWithAsync(workspaceId, eventId, ct)).RescheduleAsync(workspaceId, authorName, eventId, newStartUtc, durationMinutes, ct);
        if (orders is not null)
        {
            await orders.MoveAppointmentAsync(workspaceId, eventId, moved.StartsAt, CancellationToken.None);
        }

        return moved;
    }

    private async Task<ISchedulingProvider?> FindAsync(string workspaceId, string? agentId, CancellationToken ct) =>
        await agentTool.GetAsync(workspaceId, agentId, ct) is { } toolId ? providers.FirstOrDefault(provider => provider.ToolId == toolId) : null;

    private async Task<IBookingLinks> LinksAsync(string workspaceId, string? agentId, CancellationToken ct) =>
        await FindAsync(workspaceId, agentId, ct) switch
        {
            IBookingLinks links => links,
            null => throw new ValidationException(NoSchedulingTool),
            _ => throw new ValidationException(NotLinkBased),
        };

    private async Task<IDirectBooking> DirectAsync(string workspaceId, string? agentId, string notDirect, CancellationToken ct) =>
        await FindAsync(workspaceId, agentId, ct) switch
        {
            IDirectBooking direct => direct,
            null => throw new ValidationException(NoSchedulingTool),
            _ => throw new ValidationException(notDirect),
        };

    // The tool that made it, whatever the agent uses now. Another workspace's booking reads like one that doesn't
    // exist; bookings from before tools were recorded on them are Google Calendar's.
    private async Task<IDirectBooking> BookedWithAsync(string workspaceId, Guid eventId, CancellationToken ct)
    {
        CalendarEvent? booked = await events.FindAsync(workspaceId, eventId, ct);
        string toolId = booked?.ToolId ?? ToolCatalog.GoogleCalendar;
        return booked is not null && providers.OfType<IDirectBooking>().FirstOrDefault(provider => provider.ToolId == toolId) is { } direct
            ? direct
            : throw new NotFoundException(BookingJournal.EventNotFound);
    }
}
