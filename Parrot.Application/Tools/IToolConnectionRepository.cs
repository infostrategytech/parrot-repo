using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// A workspace's tool connections. Every read and write names the workspace, so another workspace's row is never
/// loaded. The Try methods change nothing and return false when the row isn't there or no longer matches.
/// </summary>
public interface IToolConnectionRepository
{
    /// <summary>At most one per tool, so a handful.</summary>
    Task<IReadOnlyList<ToolConnection>> GetByWorkspaceAsync(string workspaceId, CancellationToken ct);

    Task<ToolConnection?> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct);

    /// <summary>The workspace's connection for this tool, made (setup incomplete) the first time. Two at once get the same row.</summary>
    Task<ToolConnection> GetOrAddAsync(string workspaceId, string toolId, DateTime now, CancellationToken ct);

    /// <summary>Keeps what the provider allowed and its encrypted token, and bumps the revision. The status is left as it is.</summary>
    Task<bool> TrySaveGrantAsync(
        string workspaceId, Guid connectionId, string? accountName, IReadOnlyList<string> granted, string refreshTokenEncrypted, DateTime now, CancellationToken ct);

    /// <summary>Marks it connected, if it has a token and is still at <paramref name="expectedRevision"/>.</summary>
    Task<bool> TryConnectAsync(string workspaceId, Guid connectionId, int expectedRevision, string? userId, DateTime now, CancellationToken ct);

    /// <summary>Marks a connected tool as needing reconnection (the provider stopped accepting it), and bumps the revision.</summary>
    Task<bool> TryMarkNeedsAttentionAsync(string workspaceId, Guid connectionId, DateTime now, CancellationToken ct);

    Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct);
}
