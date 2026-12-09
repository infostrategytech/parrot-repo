using Parrot.Application.DTOs.Agents;

namespace Parrot.Application.Agents;

public interface IAgentService
{
    /// <param name="ownerUserId">The workspace owner's user id (sub claim). Used as the orchestrator tenant id.</param>
    Task<AgentResponse> CreateAsync(string workspaceId, string ownerUserId, AgentInfo request);

    Task<IReadOnlyList<AgentResponse>> GetAllAsync(string workspaceId);

    Task<AgentResponse> GetByIdAsync(string workspaceId, Guid agentId);

    /// <summary>Saves everything about an existing agent except whether it is on; see <see cref="SetLiveAsync"/>.</summary>
    /// <param name="ownerUserId">The workspace owner's user id (sub claim). Used as the orchestrator tenant id.</param>
    Task<AgentResponse> UpdateAsync(string workspaceId, string ownerUserId, Guid agentId, AgentInfo request);

    /// <summary>Turns an agent on or off. Either way it stops being a draft: the owner has decided about it.</summary>
    /// <param name="ownerUserId">The workspace owner's user id (sub claim). Used as the orchestrator tenant id.</param>
    Task<AgentResponse> SetLiveAsync(string workspaceId, string ownerUserId, Guid agentId, bool on);

    /// <summary>Deletes an agent for the owner. The row stays, marked deleted, so past activity still names it.</summary>
    /// <param name="ownerUserId">The workspace owner's user id (sub claim). Used as the orchestrator tenant id.</param>
    Task DeleteAsync(string workspaceId, string ownerUserId, Guid agentId);

    /// <summary>The turned-on agent answering <paramref name="channel"/> for the owner, or null when none does.</summary>
    Task<AgentResponse?> ResolveForChannelAsync(string ownerUserId, string channel);
}
