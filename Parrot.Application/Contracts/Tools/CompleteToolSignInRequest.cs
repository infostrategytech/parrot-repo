namespace Parrot.Application.Contracts.Tools;

/// <summary>What the provider put on the web app's callback page: its code, the sealed state, and an error if the
/// person declined. Passed on as it came.</summary>
public sealed record CompleteToolSignInRequest(string? Code, string? State, string? Error);
