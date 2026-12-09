namespace Parrot.Application.Contracts.Tools;

/// <summary>One tool an agent can use, as it comes back in the tools response when an agent id is passed.</summary>
public sealed record AgentAccessResponse(
    string AgentId,
    Guid ConnectionId,
    IReadOnlyList<string> Actions,
    string Mode);
