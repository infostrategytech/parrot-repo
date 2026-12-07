using Parrot.Application.Logging;
using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// Resolves the scheduling provider from the workspace's tool connections. Used as the fallback implementation
/// when the agent's service token does not carry an agent id; once it does, replace this with an agent-specialist
/// cache lookup so each agent uses only the scheduling tool it has connected.
/// </summary>
public sealed class WorkspaceSchedulingProvider(
    IToolConnectionRepository connections,
    IAppLogger<WorkspaceSchedulingProvider> logger) : IAgentSchedulingProvider
{
    private static readonly string[] Scheduling = [ToolCatalog.GoogleCalendar, ToolCatalog.Calendly];

    public async Task<string?> GetAsync(string workspaceId, string? agentId, CancellationToken ct)
    {
        if (agentId is not null)
        {
            // The token carries an agent id but per-agent routing is not yet wired; fall through to workspace routing.
            // Once agent.specialist.* events are cached here, return the agent's connected specialist instead.
            logger.LogDebug(
                "Agent-level scheduling routing not yet wired; using workspace fallback. WorkspaceId={WorkspaceId} AgentId={AgentId}",
                workspaceId, agentId);
        }

        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        // Include NeedsAttention so the tool can report "needs_attention" rather than "not_connected".
        return all.FirstOrDefault(c => Scheduling.Contains(c.ToolId) &&
            c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention)?.ToolId;
    }
}
