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

/// <summary>A reply the business reuses (delivery fees, bank details, a price list). No backend service exists yet.</summary>
public sealed record InboxSavedReply(string Id, string Title, string Text);

public interface IInboxSavedReplies
{
    bool Available => true;
    Task<IReadOnlyList<InboxSavedReply>> ListAsync(string workspace, CancellationToken cancellationToken);
}

public sealed class UnavailableInboxSavedReplies : IInboxSavedReplies
{
    public bool Available => false;
    public Task<IReadOnlyList<InboxSavedReply>> ListAsync(string workspace, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Saved replies aren’t connected on this device yet.");
}
