using Parrot.Application.Contracts.SavedReplies;
using Parrot.Application.Logging;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.SavedReplies;

public sealed class SavedReplyService(ISavedReplyRepository repository, IAppLogger<SavedReplyService> logger)
{
    public const int MaxTitleLength = 100;
    public const int MaxBodyLength = 2000;

    public Task<IReadOnlyList<SavedReplyResponse>> ListAsync(string businessId, string? query, CancellationToken ct) =>
        repository.ListAsync(businessId, string.IsNullOrWhiteSpace(query) ? null : query.Trim(), ct);

    public async Task<SavedReplyResponse> CreateAsync(string businessId, string userId, SavedReplyRequest request, CancellationToken ct)
    {
        (string title, string body) = Validate(request);
        SavedReplyResponse created = await repository.AddAsync(businessId, userId, title, body, ct);
        logger.LogInformation("Saved reply created. BusinessId={BusinessId} UserId={UserId} SavedReplyId={SavedReplyId}", businessId, userId, created.Id);
        return created;
    }

    public async Task<SavedReplyResponse> UpdateAsync(string businessId, string id, SavedReplyRequest request, CancellationToken ct)
    {
        (string title, string body) = Validate(request);
        SavedReplyResponse? updated = await repository.UpdateAsync(businessId, id, title, body, ct);
        if (updated is null) throw new NotFoundException("Saved reply not found.");
        return updated;
    }

    public async Task DeleteAsync(string businessId, string id, CancellationToken ct)
    {
        bool deleted = await repository.DeleteAsync(businessId, id, ct);
        if (!deleted) throw new NotFoundException("Saved reply not found.");
        logger.LogInformation("Saved reply deleted. BusinessId={BusinessId} SavedReplyId={SavedReplyId}", businessId, id);
    }

    private static (string Title, string Body) Validate(SavedReplyRequest request)
    {
        string title = request.Title?.Trim() ?? "";
        string body = request.Body?.Trim() ?? "";
        List<string> errors = [];
        if (title.Length == 0) errors.Add("Title is required.");
        if (title.Length > MaxTitleLength) errors.Add($"Title can be at most {MaxTitleLength} characters.");
        if (body.Length == 0) errors.Add("Body is required.");
        if (body.Length > MaxBodyLength) errors.Add($"Body can be at most {MaxBodyLength} characters.");
        if (errors.Count > 0) throw new ValidationException(string.Join(" ", errors));
        return (title, body);
    }
}
