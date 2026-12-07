namespace Parrot.Application.Contracts.SavedReplies;

public sealed record SavedReplyRequest(string? Title, string? Body);

public sealed record SavedReplyResponse(string Id, string Title, string Body, string CreatedByUserId, DateTime CreatedAt, DateTime UpdatedAt);
