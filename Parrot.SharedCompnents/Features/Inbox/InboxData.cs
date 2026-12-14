namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Portable frontend projections of the existing conversation contract, not a new server API.</summary>
public readonly record struct InboxConversationKey(Guid ConnectionId, string Sender);

public sealed record InboxQueueItem(InboxConversationKey Key, string Name, string? Channel,
    string Preview, DateTimeOffset UpdatedAt, int? UnreadCount = null, InboxAgentQueueHint? AgentHint = null)
{
    /// <summary>Kept at the top of the list (the web's Pin to top; real API: summary.pinned).</summary>
    public bool Pinned { get; init; }
    /// <summary>Marked unread by a person, with nothing new in it (real API: summary.markedUnread).</summary>
    public bool MarkedUnread { get; init; }
    /// <summary>The task that hands this customer over to a person (real API: attention.handoverTaskId). An ordinary
    /// linked order or booking is not a hand-over.</summary>
    public string? HandoverTaskId { get; init; }
    /// <summary>Who the hand-over is for; null when it waits for anyone who can take over (attention.responsiblePersonId).</summary>
    public string? ResponsiblePersonId { get; init; }
    /// <summary>The signed-in person may take over this chat (the conversations.take-over permission), so a hand-over to
    /// nobody yet waits for them too.</summary>
    public bool CanTakeOver { get; init; }
    public bool IsUnread => UnreadCount > 0 || MarkedUnread;
}

public sealed record InboxQueuePage(IReadOnlyList<InboxQueueItem> Items, int? NextSkip);

public sealed record InboxChatMessage(string Id, string Text, bool Outgoing, string Status,
    DateTimeOffset ReceivedAt, string? Author = null, IReadOnlyList<InboxMediaAttachment>? Attachments = null,
    InboxAuthorIdentity? Identity = null, InboxMessageQuote? ReplyTo = null)
{
    /// <summary>An agent's reply someone corrected: the agent uses the correction next time (web: "Knowledge updated").</summary>
    public bool KnowledgeUpdated { get; init; }
    /// <summary>The agents that worked on an agent's reply (real API: message.agentsInvolved). Several show as a group.</summary>
    public IReadOnlyList<InboxAuthorIdentity> AgentsInvolved { get; init; } = [];
    /// <summary>
    /// What each of those agents was asked for this reply and what it answered (designer, 6 December 2026: the super agent
    /// answers in the background and the faces are the agents whose answers it used). Empty on older APIs: names only.
    /// </summary>
    public IReadOnlyList<InboxReplyAgent> ReplyAgents { get; init; } = [];
}

/// <summary>An agent whose answer an AI reply used: what the super agent asked it and what it answered.</summary>
public sealed record InboxReplyAgent(InboxAuthorIdentity Agent, string Question, string Answer);

/// <summary>Matches the web MessageQuote projection. Identity is optional historical context, never inferred from today's owner.</summary>
public sealed record InboxMessageQuote(string? Id, bool Outgoing, string? Text, string? Type, string? Author = null)
{
    public string Preview => !string.IsNullOrWhiteSpace(Text) ? Text : Type switch
    {
        // The web's words (QuoteLabels.Text).
        "image" => "Photo", "gif" => "GIF", "sticker" => "Sticker", "video" => "Video", "voice" or "audio" => "Voice message",
        "document" or "file" => "Document", "link" => "Shared post", _ => "Message",
    };
    public static InboxMessageQuote From(InboxChatMessage message, string customer) => new(message.Id, message.Outgoing,
        message.Text, message.Attachments?.FirstOrDefault() is { } file ? file.IsImage ? "image" : file.IsVoice ? "audio" : "document" : null,
        message.Outgoing ? InboxMessageAuthors.Name(message) : customer);
}

public sealed record InboxThreadPage(InboxQueueItem Conversation, IReadOnlyList<InboxChatMessage> Messages,
    string? NextBefore = null, bool CanReply = false, string? ReplyRestriction = null, InboxAgentControl? AgentControl = null,
    bool CanAttach = false, string? AttachmentRestriction = null, bool CanRecordVoice = false, string? VoiceRestriction = null,
    bool CanQuote = false)
{
    /// <summary>When the channel stops accepting replies (the customer's last message plus the channel's window,
    /// as the web reads lastCustomerMessageAt and replyWindowHours). Null when the channel has no window.</summary>
    public DateTimeOffset? ReplyWindowEndsAt { get; init; }
}
public sealed record InboxReadReceipt(int ConversationUnread, int TotalUnread);

/// <summary>Same RequestId/Text semantics as the web reply contract. A retry never changes its ID or body.</summary>
public sealed record InboxTextReply(Guid RequestId, string Text)
{
    public string? ReplyToMessageId { get; init; }
    public const int MaxLength = 4096;
}

/// <summary>
/// UI boundary shared by the phone hosts. Workspace is explicit on every call.
/// Real adaptation must validate the authenticated workspace, not trust this string as authorisation.
/// Native authentication, mark-read and realtime integration are not implied by this interface.
/// </summary>
public interface IInboxData
{
    Task<InboxQueuePage> ListAsync(string workspace, int skip, CancellationToken cancellationToken);
    Task<InboxThreadPage> ReadAsync(string workspace, InboxConversationKey key, string? before, CancellationToken cancellationToken);
    Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxTextReply reply, CancellationToken cancellationToken);
    Task<InboxReadReceipt> MarkReadAsync(string workspace, InboxConversationKey key, string upToMessageId, CancellationToken cancellationToken);
    Task<int?> UnreadAsync(string workspace, CancellationToken cancellationToken);
}

public sealed class UnavailableInboxData : IInboxData
{
    private static InvalidOperationException Unavailable() => new("Inbox access is not connected on this device yet.");
    public Task<InboxQueuePage> ListAsync(string workspace, int skip, CancellationToken cancellationToken) => throw Unavailable();
    public Task<InboxThreadPage> ReadAsync(string workspace, InboxConversationKey key, string? before, CancellationToken cancellationToken) => throw Unavailable();
    public Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxTextReply reply, CancellationToken cancellationToken) => throw Unavailable();
    public Task<InboxReadReceipt> MarkReadAsync(string workspace, InboxConversationKey key, string upToMessageId, CancellationToken cancellationToken) => throw Unavailable();
    public Task<int?> UnreadAsync(string workspace, CancellationToken cancellationToken) => throw Unavailable();
}

/// <summary>A person's own list order and unread mark, as on the web (PUT pin and marked-unread). Workspace is explicit.</summary>
public interface IInboxConversationActions
{
    Task SetPinnedAsync(string workspace, InboxConversationKey key, bool pinned, CancellationToken cancellationToken);
    /// <summary>Returns the new total unread count for the Inbox badge, when the server sends it.</summary>
    Task<int?> SetMarkedUnreadAsync(string workspace, InboxConversationKey key, bool markedUnread, CancellationToken cancellationToken);
}

public sealed class UnavailableInboxConversationActions : IInboxConversationActions
{
    public Task SetPinnedAsync(string workspace, InboxConversationKey key, bool pinned, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Pinning isn't connected on this device yet.");
    public Task<int?> SetMarkedUnreadAsync(string workspace, InboxConversationKey key, bool markedUnread, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Marking as unread isn't connected on this device yet.");
}

/// <summary>A message that matched a search: its words, who sent it, and when.</summary>
public sealed record InboxSearchSnippet(string Text, bool Outgoing, DateTimeOffset SentAt, string? MessageId = null);

/// <summary>A conversation that matched a search, by name or number or by up to two of its messages.</summary>
public sealed record InboxSearchHit(InboxConversationKey Key, string Name, string? Channel, IReadOnlyList<InboxSearchSnippet> Snippets);

public sealed record InboxSearchPage(IReadOnlyList<InboxSearchHit> Results, string? NextCursor);

/// <summary>
/// Search across every conversation and its messages, not only the ones loaded in the list (the API's
/// api/conversations/search: at least two characters, twenty at a time). Optional: without it the list filters what it
/// has loaded.
/// </summary>
public interface IInboxSearch
{
    bool Available { get; }
    Task<InboxSearchPage> SearchAsync(string workspace, string query, string? cursor, CancellationToken cancellationToken);
}
