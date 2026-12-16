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

    /// <summary>Keeps what the provider allowed, its encrypted token, and optional tool-specific settings JSON, and bumps the revision.
    /// The status is left as it is. SettingsJson is null for tools that have no settings (Google Calendar).</summary>
    Task<bool> TrySaveGrantAsync(
        string workspaceId, Guid connectionId, string? accountName, IReadOnlyList<string> granted, string refreshTokenEncrypted, string? settingsJson, DateTime now, CancellationToken ct);

    /// <summary>Saves the tool-specific settings JSON (e.g. Calendly event type selection), bumping the revision.
    /// Only changes the row that is at expectedRevision; returns false if already changed.</summary>
    Task<bool> TrySaveSettingsAsync(string workspaceId, Guid connectionId, string? settingsJson, int expectedRevision, DateTime now, CancellationToken ct);

    /// <summary>Marks it connected, if it has a token and is still at <paramref name="expectedRevision"/>.</summary>
    Task<bool> TryConnectAsync(string workspaceId, Guid connectionId, int expectedRevision, string? userId, DateTime now, CancellationToken ct);

    /// <summary>Replaces the stored refresh token with the one a provider rotated it to (Cal.com hands out a new one on
    /// every refresh), only if the stored one is still <paramref name="expectedEncrypted"/>. The revision is not bumped:
    /// nothing a person sees changed, so an open Tools window stays valid.</summary>
    Task<bool> TryReplaceRefreshTokenAsync(string workspaceId, Guid connectionId, string expectedEncrypted, string refreshTokenEncrypted, DateTime now, CancellationToken ct);

    /// <summary>Marks a connected tool as needing reconnection (the provider stopped accepting it), and bumps the revision.</summary>
    Task<bool> TryMarkNeedsAttentionAsync(string workspaceId, Guid connectionId, DateTime now, CancellationToken ct);

    Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct);
}
