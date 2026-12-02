using Parrot.Application.Conversations;

namespace Parrot.Application.Tasks;

/// <summary>
/// Names the agent behind a task it raised when the task didn't say. Agents live in the AI service, so Parrot asks it.
/// </summary>
public interface ITaskAgentDirectory
{
    /// <summary>
    /// With <paramref name="agentId"/>: that agent of the workspace, live or not. Without: the agent answering on
    /// <paramref name="connectionId"/>, only when exactly one does, so a task is never put down to the wrong agent.
    /// Null when there's no such agent, or the AI service can't be asked.
    /// </summary>
    Task<ConversationAgentRef?> FindAsync(string workspaceId, string? agentId, Guid connectionId, CancellationToken ct);
}
