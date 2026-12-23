using Microsoft.Extensions.Logging;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Lets go of a slot held for an unpaid checkout by cancelling its booking through the tool that made it, which leaves
/// the usual "Cancelled appointment" note in the conversation, by <see cref="Author"/>.
/// </summary>
public sealed class BookingSlots(SchedulingService scheduling, ICalendarEventRepository events, ILogger<BookingSlots> logger) : IBookingSlots
{
    /// <summary>Who the conversation's note says cancelled it.</summary>
    public const string Author = "Checkout";

    public async Task<SlotRelease> ReleaseAsync(string workspaceId, Guid appointmentId, CancellationToken ct)
    {
        CalendarEvent? booked = await events.FindAsync(workspaceId, appointmentId, ct);
        if (booked is null || booked.CancelledAt is not null)
        {
            return new SlotRelease(SlotReleaseOutcome.AlreadyGone);
        }

        try
        {
            await scheduling.CancelAsync(workspaceId, Author, appointmentId, ct);
            return new SlotRelease(SlotReleaseOutcome.Released);
        }
        catch (ValidationException ex)
        {
            return new SlotRelease(SlotReleaseOutcome.CouldNot, string.Join(" ", ex.Errors));
        }
        catch (NotFoundException)
        {
            return new SlotRelease(SlotReleaseOutcome.AlreadyGone);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "A held slot's booking wasn't cancelled. Workspace={Workspace} Event={Event}", workspaceId, appointmentId);
            return new SlotRelease(SlotReleaseOutcome.CouldNot, "The calendar couldn't be reached. Cancel the booking in the calendar.");
        }
    }
}
