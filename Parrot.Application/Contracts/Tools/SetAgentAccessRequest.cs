namespace Parrot.Application.Contracts.Tools;

/// <summary>Connect or disconnect a tool for an agent. Empty actions disconnect the specialist.</summary>
public sealed record SetAgentAccessRequest(
    IReadOnlyList<string> Actions,
    string Mode);
