namespace Parrot.Application.Contracts.Tools;

/// <summary>
/// The workspace's tools as the Tools page shows them. CanManage: the caller may connect and disconnect them.
/// Connectable: the tool ids that can be connected from this server now; the others are "Coming soon".
/// AgentAccess: with an agent id, that agent's tools; without, every agent's booking tool (null only when the AI
/// service couldn't be asked about the agent named).
/// </summary>
public sealed record WorkspaceToolsResponse(
    IReadOnlyList<ToolConnectionResponse> Connections,
    bool CanManage,
    IReadOnlyList<string> Connectable,
    IReadOnlyList<AgentAccessResponse>? AgentAccess = null);
