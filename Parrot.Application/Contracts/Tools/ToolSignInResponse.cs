namespace Parrot.Application.Contracts.Tools;

/// <summary>How a provider sign-in went. SetupId: the connection, or empty when it can't be told. Result: allowed,
/// refused or expired, as the Tools page's return expects.</summary>
public sealed record ToolSignInResponse(Guid SetupId, string Result);
