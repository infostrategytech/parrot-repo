namespace Parrot.Domain.Entities;

/// <summary>
/// An event a team member added to the workspace's Google Calendar from a conversation. Parrot keeps when it is and
/// where it came from; the notes went to Google only. The key is the id the browser chose for the request, which is
/// also Google's event id, so a retry never makes a second event.
/// </summary>
public class CalendarEvent
{
    public required Guid Id { get; set; }

    public required string WorkspaceId { get; set; }

    /// <summary>The Google Calendar connection it went through. Kept when that connection is removed.</summary>
    public Guid ToolConnectionId { get; set; }

    /// <summary>The conversation: its channel connection and the customer's sender id there.</summary>
    public Guid ChannelConnectionId { get; set; }

    public required string CustomerSender { get; set; }

    public required string Title { get; set; }

    public DateTime StartsAt { get; set; }

    public DateTime EndsAt { get; set; }

    /// <summary>The IANA zone it was made in ("Africa/Lagos"): the creator's, which is the business's.</summary>
    public required string TimeZone { get; set; }

    /// <summary>Opens the event in Google Calendar.</summary>
    public string? Link { get; set; }

    public string? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Set when the event has been cancelled. Null means it is still active.</summary>
    public DateTime? CancelledAt { get; set; }
}
