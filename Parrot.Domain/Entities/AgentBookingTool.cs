namespace Parrot.Domain.Entities;

/// <summary>
/// The booking tool an agent books through, when the workspace has more than one. The AI service only knows that an
/// agent has bookings (one "bookings" specialist for every booking tool), so which tool it is lives here. One row per
/// agent: giving an agent another booking tool replaces it. The tool, not its connection, so the choice survives the
/// tool being reconnected.
/// </summary>
public class AgentBookingTool
{
    public required string WorkspaceId { get; set; }

    /// <summary>The AI service's agent id (agt_…).</summary>
    public required string AgentId { get; set; }

    /// <summary>"google-calendar", "calendly" or "cal-com".</summary>
    public required string ToolId { get; set; }

    public DateTime UpdatedAt { get; set; }
}
