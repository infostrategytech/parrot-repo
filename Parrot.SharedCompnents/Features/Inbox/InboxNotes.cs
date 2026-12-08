namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>
/// A note for the team about a customer's conversation. Never sent to the customer. Mirrors the backend's
/// conversation notes (GET/POST/DELETE api/conversations/{connectionId}/notes?sender=...). <see cref="About"/> is a
/// short quote of the message a note was added from (long-press); the backend has no such field yet, so a real client
/// keeps it in the text until it does.
/// </summary>
public sealed record InboxNote(string Id, string Text, string Author, DateTimeOffset CreatedAt, string? About = null)
{
    public const int MaxLength = 2000;
}

/// <summary>Notes live in customer details (designer, 13 November 2026), not in the reply bar.</summary>
public interface IInboxNotes
{
    bool CanAddNote => true;
    bool CanDeleteNote => false;
    Task<IReadOnlyList<InboxNote>> ListAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken);
    Task<InboxNote> AddAsync(string workspace, InboxConversationKey key, string text, string? about, CancellationToken cancellationToken);
    Task DeleteAsync(string workspace, InboxConversationKey key, string noteId, CancellationToken cancellationToken)
        => throw new NotSupportedException("Deleting notes isn't available.");
}

public sealed class UnavailableInboxNotes : IInboxNotes
{
    public bool CanAddNote => false;
    private static InvalidOperationException Unavailable() => new("Notes aren’t connected on this device yet.");
    public Task<IReadOnlyList<InboxNote>> ListAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken) => throw Unavailable();
    public Task<InboxNote> AddAsync(string workspace, InboxConversationKey key, string text, string? about, CancellationToken cancellationToken) => throw Unavailable();
}

/// <summary>A reply the business reuses (delivery fees, bank details, a price list), shared by the whole workspace.</summary>
public sealed record InboxSavedReply(string Id, string Title, string Text)
{
    public const int MaxTitle = 100;
    public const int MaxText = 2000;
}

public interface IInboxSavedReplies
{
    bool Available => true;
    Task<IReadOnlyList<InboxSavedReply>> ListAsync(string workspace, CancellationToken cancellationToken);

    /// <summary>Whether this person may add, change and delete the workspace's saved replies (the reply permission).</summary>
    bool CanManage => false;
    Task<InboxSavedReply> CreateAsync(string workspace, string title, string text, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Saved replies can’t be added here yet.");
    Task<InboxSavedReply> UpdateAsync(string workspace, string id, string title, string text, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Saved replies can’t be changed here yet.");
    Task DeleteAsync(string workspace, string id, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Saved replies can’t be deleted here yet.");
}

public sealed class UnavailableInboxSavedReplies : IInboxSavedReplies
{
    public bool Available => false;
    public Task<IReadOnlyList<InboxSavedReply>> ListAsync(string workspace, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Saved replies aren’t connected on this device yet.");
}
