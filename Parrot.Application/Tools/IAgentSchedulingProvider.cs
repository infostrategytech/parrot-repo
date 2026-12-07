namespace Parrot.Application.Tools;

/// <summary>
/// Which scheduling tool (google-calendar or calendly) to use for a given agent. Called from the agent's MCP tools
/// once per request. When the agent's service token does not carry an agent id, falls back to whichever scheduling
/// tool the workspace has connected.
/// </summary>
public interface IAgentSchedulingProvider
{
    Task<string?> GetAsync(string workspaceId, string? agentId, CancellationToken ct);
}
