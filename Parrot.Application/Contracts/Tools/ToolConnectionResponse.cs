using Parrot.Domain.Entities;

namespace Parrot.Application.Contracts.Tools;

/// <summary>A connected tool. Granted: the action ids the provider allowed. Credentials never leave the server.</summary>
public sealed record ToolConnectionResponse(
    Guid Id,
    string ToolId,
    string? AccountName,
    IReadOnlyList<string> Granted,
    ToolConnectionStatus Status,
    DateTime? ConnectedAt,
    int Revision);
