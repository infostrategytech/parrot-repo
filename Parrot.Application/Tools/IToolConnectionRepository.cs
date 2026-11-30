using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// A workspace's tool connections. Every read and write names the workspace, so another workspace's row is never
/// loaded. TryDeleteAsync changes nothing and returns false when the row isn't there or its revision is no longer
/// the one expected.
/// </summary>
public interface IToolConnectionRepository
{
    /// <summary>At most one per tool, so a handful.</summary>
    Task<IReadOnlyList<ToolConnection>> GetByWorkspaceAsync(string workspaceId, CancellationToken ct);

    Task<ToolConnection?> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct);

    Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct);
}
