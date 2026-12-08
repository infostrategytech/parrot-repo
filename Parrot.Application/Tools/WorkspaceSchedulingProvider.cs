using Parrot.Application.Agents;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Resolves which scheduling tool to use for an agent. When the token carries an agent id, asks the orchestrator
/// which specialist is registered for that agent and verifies it is connected in this workspace. Falls back to
/// whichever scheduling tool the workspace has connected when no agent id is present or the agent has no
/// specialist registered.
/// </summary>
public sealed class WorkspaceSchedulingProvider(
    IToolConnectionRepository connections,
    IAgentOrchestratorClient orchestrator,
    IAppLogger<WorkspaceSchedulingProvider> logger) : IAgentSchedulingProvider
{
    private static readonly string[] Scheduling = [ToolCatalog.GoogleCalendar, ToolCatalog.Calendly];

    public async Task<string?> GetAsync(string workspaceId, string? agentId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);

        if (agentId is not null)
        {
            try
            {
                IReadOnlyList<string> specialists = await orchestrator.ListAgentSpecialistsAsync(workspaceId, agentId, ct);
                // Use the first specialist that is actually connected in this workspace.
                foreach (string specialistId in specialists)
                {
                    ToolConnection? match = all.FirstOrDefault(c =>
                        c.ToolId == specialistId &&
                        c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention);
                    if (match is not null)
                    {
                        logger.LogInformation(
                            "scheduling.provider.resolved Source=specialist WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId}",
                            workspaceId, agentId, match.ToolId);
                        return match.ToolId;
                    }
                }
                // Agent has specialists registered but none are connected in this workspace; fall through.
                logger.LogInformation(
                    "scheduling.provider.fallback Reason=no_specialist_connected WorkspaceId={WorkspaceId} AgentId={AgentId} RegisteredSpecialists={Count}",
                    workspaceId, agentId, specialists.Count);
            }
            catch (ServiceUnavailableException)
            {
                logger.LogWarning(
                    "scheduling.provider.fallback Reason=orchestrator_unavailable WorkspaceId={WorkspaceId} AgentId={AgentId}",
                    workspaceId, agentId);
            }
        }

        // Include NeedsAttention so the tool can report "needs_attention" rather than "not_connected".
        return all.FirstOrDefault(c => Scheduling.Contains(c.ToolId) &&
            c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention)?.ToolId;
    }
}
