namespace Parrot.Application.Tools;

/// <summary>Which booking tool each agent books through. Every read and write names the workspace, so another
/// workspace's agent is never read or changed.</summary>
public interface IAgentBookingToolRepository
{
    /// <summary>The agent's booking tool id, or null when it has none of its own.</summary>
    Task<string?> FindAsync(string workspaceId, string agentId, CancellationToken ct);

    /// <summary>Makes this the agent's booking tool, replacing any other. Two at once leave one row.</summary>
    Task SetAsync(string workspaceId, string agentId, string toolId, DateTime now, CancellationToken ct);

    /// <summary>Removes the agent's booking tool only while it is still <paramref name="toolId"/>; false otherwise.</summary>
    Task<bool> TryDeleteAsync(string workspaceId, string agentId, string toolId, CancellationToken ct);
}
