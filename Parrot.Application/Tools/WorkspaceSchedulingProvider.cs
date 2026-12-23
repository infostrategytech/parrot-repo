using Parrot.Application.Logging;
using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// Resolves which scheduling tool to use for an agent. A workspace may connect several scheduling tools, but each agent
/// books through one: the one Parrot keeps for it, while that is still connected, otherwise the workspace's only one.
/// With several and none of its own, picking one would be a guess, so the agent reports nothing connected. The AI
/// service isn't asked: it knows only that an agent has bookings, not which tool (see ToolCatalog.BookingsSpecialist).
/// </summary>
public sealed class WorkspaceSchedulingProvider(
    IToolConnectionRepository connections,
    IAgentBookingToolRepository bookingTools,
    IAppLogger<WorkspaceSchedulingProvider> logger) : IAgentSchedulingProvider
{
    public async Task<string?> GetAsync(string workspaceId, string? agentId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        string? chosen = agentId is null ? null : await bookingTools.FindAsync(workspaceId, agentId, ct);

        ToolConnection? tool = ToolCatalog.BookingToolFor(chosen, all);
        if (tool is null)
        {
            // With none connected there is nothing to choose; with several, the agent needs one chosen in Tools.
            int bookingToolCount = all.Count(c => ToolCatalog.Scheduling.Contains(c.ToolId)
                && c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention);
            if (bookingToolCount > 1)
            {
                logger.LogWarning(
                    "scheduling.provider.unresolved Reason=several_workspace_tools WorkspaceId={WorkspaceId} AgentId={AgentId} ChosenToolId={ChosenToolId} BookingTools={BookingTools}",
                    workspaceId, agentId, chosen, bookingToolCount);
            }

            return null;
        }

        logger.LogInformation(
            "scheduling.provider.resolved Source={Source} WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId}",
            tool.ToolId == chosen ? "agent" : "workspace", workspaceId, agentId, tool.ToolId);
        return tool.ToolId;
    }
}
