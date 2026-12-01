namespace Parrot.Application.Contracts.Tools;

/// <summary>
/// Start connecting a tool. ConnectionId: the existing connection being reconnected or changed, if any.
/// SignInAgain: go to the provider even though it's connected (to use another account).
/// </summary>
public sealed record BeginToolSetupRequest(string? ToolId, Guid? ConnectionId, bool SignInAgain);
