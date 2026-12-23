namespace Parrot.Application.Payments;

/// <summary>What became of letting a held slot go.</summary>
public enum SlotReleaseOutcome
{
    /// <summary>The booking was cancelled: the time is free again.</summary>
    Released,

    /// <summary>The booking was already cancelled, or isn't there any more: nothing to do.</summary>
    AlreadyGone,

    /// <summary>The booking couldn't be cancelled (the calendar isn't connected, or refused): someone has to.</summary>
    CouldNot,
}

public sealed record SlotRelease(SlotReleaseOutcome Outcome, string? Problem = null);

/// <summary>Lets go of a slot booked for a checkout that ran out unpaid, by cancelling its booking.</summary>
public interface IBookingSlots
{
    /// <summary>Cancels the booking create_appointment made. Never throws for the calendar's sake: a failure comes back as CouldNot.</summary>
    Task<SlotRelease> ReleaseAsync(string workspaceId, Guid appointmentId, CancellationToken ct);
}
