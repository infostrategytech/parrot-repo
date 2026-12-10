namespace Parrot.Application.Agents;

public interface ITenantIdLookup
{
    /// <summary>
    /// Returns the root user account that owns <paramref name="workspaceId"/>,
    /// or null when the workspace does not exist.
    /// </summary>
    Task<string?> FindOwnerIdAsync(string workspaceId, CancellationToken ct);

    /// <summary>
    /// The owner and workspace to call the AI service as. Callers hold a workspace id or the
    /// owner's user id; a user id resolves to the oldest workspace that user owns. Null when
    /// <paramref name="workspaceOrOwnerId"/> is neither.
    /// </summary>
    Task<AiServiceIdentity?> FindAiServiceIdentityAsync(string workspaceOrOwnerId, CancellationToken ct);
}
