using Parrot.Application.Agents;
using Parrot.Application.Auth;

namespace Parrot.Infrastructure.Agents;

internal static class AiServiceTokens
{
    // Callers of the AI service hold a workspace id or the owner's user id, not always both. The token needs
    // both, told apart: the AI service asks Parrot whether its sub may act in its workspace_id. An id that names
    // neither keeps the old one-id token; the AI service then refuses it, as it would have anyway.
    public static async Task<string> MintForAiServiceAsync(
        this IServiceTokenFactory tokens, ITenantIdLookup lookup, string workspaceOrOwnerId, CancellationToken cancellationToken)
    {
        AiServiceIdentity? identity = await lookup.FindAiServiceIdentityAsync(workspaceOrOwnerId, cancellationToken);
        return identity is null
            ? tokens.MintForAiService(workspaceOrOwnerId, workspaceOrOwnerId)
            : tokens.MintForAiService(identity.OwnerUserId, identity.WorkspaceId);
    }
}
