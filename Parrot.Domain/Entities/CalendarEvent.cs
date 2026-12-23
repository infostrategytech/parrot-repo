namespace Parrot.Domain.Entities;

/// <summary>
/// An appointment added from a conversation, to the workspace's Google Calendar or its Cal.com. Parrot keeps when it
/// is and where it came from; the notes went to the provider only. The key is the id the caller chose for the request
/// (for Google, also Google's event id), so a retry never makes a second appointment.
/// </summary>
public class CalendarEvent
{
    public required Guid Id { get; set; }

    public required string WorkspaceId { get; set; }

    /// <summary>The tool connection it went through. Kept when that connection is removed.</summary>
    public Guid ToolConnectionId { get; set; }

    /// <summary>Which tool it's in: "google-calendar" or "cal-com". Null on rows made before Cal.com, all Google.</summary>
    public string? ToolId { get; set; }

    /// <summary>The provider's own id when it differs from Id: Cal.com's booking uid. Null on a Cal.com booking still
    /// being made, so a retry looks it up at Cal.com before booking again.</summary>
    public string? ExternalId { get; set; }

    /// <summary>The conversation: its channel connection and the customer's sender id there.</summary>
    public Guid ChannelConnectionId { get; set; }

    public required string CustomerSender { get; set; }

    public required string Title { get; set; }

    public DateTime StartsAt { get; set; }

    public DateTime EndsAt { get; set; }

    /// <summary>The IANA zone it was made in ("Africa/Lagos"): the creator's, which is the business's.</summary>
    public required string TimeZone { get; set; }

    /// <summary>Opens the event in Google Calendar, or the booking on Cal.com.</summary>
    public string? Link { get; set; }

    public string? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The catalog service it's a booking for, when the agent named one; null for an appointment that isn't a service (a call, say).</summary>
    public Guid? ProductId { get; set; }

    /// <summary>Set when the event has been cancelled. Null means it is still active.</summary>
    public DateTime? CancelledAt { get; set; }
}
