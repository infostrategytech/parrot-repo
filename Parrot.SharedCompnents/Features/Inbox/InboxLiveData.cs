using System.Runtime.CompilerServices;

namespace Parrot.SharedComponents.Features.Inbox;

public enum InboxAuthorKind { Unknown, Human, Agent }

/// <summary>Message-time authorship. Never infer old authors from today's reply owner.</summary>
public sealed record InboxAuthorIdentity(string Id, string Name, InboxAuthorKind Kind,
    string? AvatarStyle = null, string? AvatarTone = null);

/// <summary>A short, server-confirmed preparing lease, not inferred from assignment.</summary>
public sealed record InboxAgentActivity(string RunId, InboxAuthorIdentity Agent, string ControlRevision,
    DateTimeOffset ExpiresAt)
{
    public bool VisibleFor(InboxAgentControl? control, DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(RunId) && Agent.Kind == InboxAuthorKind.Agent &&
        !string.IsNullOrWhiteSpace(Agent.Id) && !string.IsNullOrWhiteSpace(Agent.Name) &&
        control is { Owner: InboxReplyOwner.Agent, Question: null, Approval: null } &&
        control.AgentName == Agent.Name && ControlRevision == control.Revision && ExpiresAt > now;
}

/// <summary>Ordered per subscription. Activity is a snapshot: null clears it. Messages deduplicate by ID.</summary>
public sealed record InboxLiveUpdate(long Sequence, InboxChatMessage? Message = null, InboxAgentActivity? Activity = null,
    bool RequiresControlRefresh = false)
{
    public InboxThreadPage? FreshThread { get; init; }
    public bool NewIncoming { get; init; }
}

/// <summary>Workspace-scoped Inbox invalidations; the authenticated API remains the source of truth.</summary>
public interface IInboxLiveData
{
    bool ResumesAutomatically => false;
    event Action<string>? QueueChanged { add { } remove { } }
    IAsyncEnumerable<InboxLiveUpdate> WatchAsync(string workspace, InboxConversationKey key, CancellationToken token);
}

public sealed class UnavailableInboxLiveData : IInboxLiveData
{
    public async IAsyncEnumerable<InboxLiveUpdate> WatchAsync(string workspace, InboxConversationKey key,
        [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        yield break; // No invented activity, replies or successful connection in Release.
    }
}

public static class InboxMessageAuthors
{
    public static bool IsCurrentUser(InboxChatMessage message, string? userId) => message.Outgoing &&
        (message.Identity is { Kind: InboxAuthorKind.Human } person && !string.IsNullOrWhiteSpace(userId) &&
         string.Equals(person.Id, userId, StringComparison.Ordinal) ||
         message.Identity is null && string.Equals(message.Author, "You", StringComparison.Ordinal));

    // A reply the API doesn't name: "Your team" where words are needed (a screen reader, a quote), never "Business".
    public static string Name(InboxChatMessage message) =>
        !string.IsNullOrWhiteSpace(message.Identity?.Name) ? message.Identity.Name
        : !string.IsNullOrWhiteSpace(message.Author) ? message.Author
        : message.Identity?.Kind == InboxAuthorKind.Agent ? "Your agents" : "Your team";

    /// <summary>Who sent it is known: the person's or agent's name. A reply without one shows no name or face.</summary>
    public static bool Named(InboxChatMessage message) => !string.IsNullOrWhiteSpace(message.Identity?.Name) || !string.IsNullOrWhiteSpace(message.Author);

    public static bool StartsGroup(InboxChatMessage? previous, InboxChatMessage current) => current.Outgoing &&
        // A reply that quotes starts its own block, so its sender shows above the quote (designer, 7 December 2026).
        (previous is null || current.ReplyTo is not null || !previous.Outgoing || previous.Identity?.Id != current.Identity?.Id ||
         previous.Identity?.Kind != current.Identity?.Kind || Name(previous) != Name(current) ||
         !previous.AgentsInvolved.Select(agent => agent.Id).SequenceEqual(current.AgentsInvolved.Select(agent => agent.Id)) ||
         current.ReceivedAt - previous.ReceivedAt > TimeSpan.FromMinutes(5));

    /// <summary>
    /// Follows the message before it in one sender's run (as the web's thread, designer, 9 December 2026): the same side,
    /// within five minutes; a reply that quotes starts a run of its own. A run is drawn as one: the point only on its
    /// first bubble, tighter corners where its bubbles meet, and close together.
    /// </summary>
    public static bool Continues(InboxChatMessage? previous, InboxChatMessage current) =>
        previous is not null && previous.Outgoing == current.Outgoing &&
        (current.Outgoing ? !StartsGroup(previous, current)
            : current.ReplyTo is null && current.ReceivedAt - previous.ReceivedAt <= TimeSpan.FromMinutes(5));
}
