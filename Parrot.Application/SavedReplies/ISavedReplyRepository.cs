using Parrot.Application.Contracts.SavedReplies;

namespace Parrot.Application.SavedReplies;

public interface ISavedReplyRepository
{
    /// <summary>All saved replies for the workspace, optionally filtered by a case-insensitive keyword match on title or body.</summary>
    Task<IReadOnlyList<SavedReplyResponse>> ListAsync(string businessId, string? query, CancellationToken ct);

    Task<SavedReplyResponse> AddAsync(string businessId, string createdByUserId, string title, string body, CancellationToken ct);

    /// <summary>Returns the updated reply, or null when it does not exist in this workspace.</summary>
    Task<SavedReplyResponse?> UpdateAsync(string businessId, string id, string title, string body, CancellationToken ct);

    /// <summary>Returns false when the reply does not exist in this workspace.</summary>
    Task<bool> DeleteAsync(string businessId, string id, CancellationToken ct);
}
