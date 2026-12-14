using Parrot.Application.Contracts.Tools;

namespace Parrot.Application.Tools;

/// <summary>
/// A tool an agent books appointments through. Each one also offers booking links (IBookingLinks), direct booking
/// (IDirectBooking) or both; SchedulingService picks the agent's by ToolId and asks it. The workspace always comes
/// from the caller, and another workspace's connection reads like none.
/// </summary>
public interface ISchedulingProvider
{
    /// <summary>The tool's id in ToolCatalog.</summary>
    string ToolId { get; }

    Task<SchedulingStatus> GetStatusAsync(string workspaceId, CancellationToken ct);
}
