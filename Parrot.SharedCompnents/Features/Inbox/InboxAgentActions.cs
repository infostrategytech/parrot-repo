namespace Parrot.SharedComponents.Features.Inbox;

public enum InboxReplyOwner { Unknown, Agent, You, Teammate }
/// <summary>MarkDone: the agent's question is closed without a reply or anything learned (the web Inbox's Done).
/// Correct: a better answer for one of the agent's replies, used next time; what was sent stays as it is.</summary>
public enum InboxAgentAction { TakeOver, ReturnToAgent, Answer, Approve, Deny, MarkDone, Correct }
public enum InboxAgentQueueState { Replying, Paused, NeedsAnswer, NeedsApproval, Unknown }
/// <param name="Agent">The agent's look (avatar style and colour), so the Inbox list shows the same avatar as the conversation.</param>
public sealed record InboxAgentQueueHint(string AgentName, InboxAgentQueueState State, DateTimeOffset? ControlUntil = null, InboxAuthorIdentity? Agent = null)
{
    /// <summary>The agents on the conversation's channel when several share it (real API: summary.channelAgents).</summary>
    public IReadOnlyList<InboxAuthorIdentity> Agents { get; init; } = [];
    public bool Shared => Agents.Count > 1;
    /// <summary>Who replies, as the list says it: the agent, or "Nia and 2 others".</summary>
    public string Who => Shared ? InboxAgentNames.Of(Agents) : AgentName;
    public string Label => $"{Who} · " + (State switch {
        InboxAgentQueueState.Replying => "Replying", InboxAgentQueueState.Paused => "Paused",
        InboxAgentQueueState.NeedsAnswer => "Needs your answer", InboxAgentQueueState.NeedsApproval => "Needs approval", _ => "Check reply control"
    });
    public static InboxAgentQueueHint? From(InboxAgentControl? control, bool confirmed = true) => control is null || !confirmed || control.Owner == InboxReplyOwner.Unknown ? null :
        new(control.AgentName, control.Approval is not null ? InboxAgentQueueState.NeedsApproval :
            control.Question is not null ? InboxAgentQueueState.NeedsAnswer :
            control.Owner == InboxReplyOwner.Agent ? InboxAgentQueueState.Replying : InboxAgentQueueState.Paused, control.ControlUntil) { Agents = control.Agents };
}

/// <summary>Several agents on one channel are named as the web names them (designer, 23 November 2026): "Tobi and Kora",
/// "Tobi and 2 others". One agent is just its name.</summary>
public static class InboxAgentNames
{
    public static string Of(IReadOnlyList<InboxAuthorIdentity> agents) => agents.Count switch
    {
        0 => "Your agents",
        1 => agents[0].Name,
        2 => $"{agents[0].Name} and {agents[1].Name}",
        var count => $"{agents[0].Name} and {count - 1} others",
    };
    /// <summary>Every name, for a screen reader and the list of who worked on a reply: "Tobi, Nia and Kora".</summary>
    public static string All(IReadOnlyList<InboxAuthorIdentity> agents) => agents.Count < 3 ? Of(agents)
        : $"{string.Join(", ", agents.Take(agents.Count - 1).Select(agent => agent.Name))} and {agents[^1].Name}";
}
public sealed record InboxAgentQuestion(string Id, string Text);
public sealed record InboxAgentApproval(string Id, string Description, string? Tool = null);

/// <summary>Authoritative reply ownership and capabilities, never inferred from an agent's presence.</summary>
public sealed record InboxAgentControl(string AgentName, InboxReplyOwner Owner, string Revision,
    bool CanTakeOver = false, bool CanReturn = false, bool CanAnswer = false, bool CanDecide = false,
    DateTimeOffset? ControlUntil = null, string? TeammateName = null,
    InboxAgentQuestion? Question = null, InboxAgentApproval? Approval = null)
{
    /// <summary>Null for the older local fixture; live reads this permission from the signed-in workspace.</summary>
    public bool? CanSaveAnswer { get; init; }
    public bool CanCorrectMessages { get; init; } = true;
    public int MaxAnswerLength { get; init; } = InboxAgentCommand.MaxAnswerLength;
    /// <summary>Current assigned agent's configured appearance, not inferred from historical messages.</summary>
    public InboxAuthorIdentity? Agent { get; init; }
    /// <summary>The agents on the conversation's channel when several share it (real API: summary.channelAgents).
    /// Questions and approvals still come from one of them, named by AgentName.</summary>
    public IReadOnlyList<InboxAuthorIdentity> Agents { get; init; } = [];
    public bool Shared => Agents.Count > 1;
    /// <summary>Who replies: the agent, or "Nia and 2 others".</summary>
    public string Who => Shared ? InboxAgentNames.Of(Agents) : AgentName;
    public bool HumanReplyAllowed => Owner == InboxReplyOwner.You &&
        (ControlUntil is null || ControlUntil > DateTimeOffset.UtcNow);
}

/// <summary>Frontend action contract. Real adapters must supply atomic conflict/idempotency handling.</summary>
public sealed record InboxAgentCommand(Guid RequestId, string ExpectedRevision, InboxAgentAction Action,
    int? Minutes = null, string? ItemId = null, string? Answer = null, bool SaveForNextTime = false)
{
    public const int MaxAnswerLength = 4000;
    public string? Validate(InboxAgentControl control)
    {
        if (RequestId == Guid.Empty || string.IsNullOrWhiteSpace(ExpectedRevision) || ExpectedRevision != control.Revision)
            return "Refresh the conversation before trying again.";
        if (Action == InboxAgentAction.TakeOver)
            return !control.CanTakeOver || control.Owner is not (InboxReplyOwner.Agent or InboxReplyOwner.Teammate) ? "You cannot take over this conversation." :
                Minutes is not (null or 15 or 30 or 60) ? "Choose a takeover duration." : null;
        if (Action == InboxAgentAction.ReturnToAgent)
            return control.CanReturn && control.Owner == InboxReplyOwner.You ? null : "You cannot return this conversation yet.";
        if (Action == InboxAgentAction.Answer)
            return !control.CanAnswer || control.Question is null || string.IsNullOrWhiteSpace(ItemId) || control.Question.Id != ItemId ? "This question is no longer available." :
                string.IsNullOrWhiteSpace(Answer) || Answer.Length > control.MaxAnswerLength ? "Check the length of your answer." :
                SaveForNextTime && control.CanSaveAnswer != true ? "Your role can’t save answers for next time." : null;
        if (Action == InboxAgentAction.Correct)
            return string.IsNullOrWhiteSpace(ItemId) ? "This message can't be corrected." :
                string.IsNullOrWhiteSpace(Answer) || Answer.Length > MaxAnswerLength ? "Add the correction before saving." : null;
        if (Action == InboxAgentAction.MarkDone)
            return control.Question is not null && control.Question.Id == ItemId ? null : "This question is no longer available.";
        if (Action is InboxAgentAction.Approve or InboxAgentAction.Deny)
            return control.CanDecide && control.Approval?.Id == ItemId && !string.IsNullOrWhiteSpace(control.Approval?.Description)
                ? null : "This approval is no longer available.";
        return "This action is not available.";
    }
}

public sealed record InboxAgentResult(InboxAgentControl Control, string? SuggestedReply = null)
{
    /// <summary>Explicitly acknowledged agent reply, not merely an accepted knowledge write.</summary>
    public InboxChatMessage? CustomerReply { get; init; }
    /// <summary>Whether the server says the agent will send a reply, distinct from a delivered message.</summary>
    public bool? AgentWillReply { get; init; }
}
public sealed class InboxAgentConflictException() : InvalidOperationException("The conversation changed. Refresh it before trying again.");

/// <summary>Workspace-scoped, portable frontend boundary. No native API integration is implied.</summary>
public interface IInboxAgentActions
{
    Task<InboxAgentControl?> ReadAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken);
    Task<InboxAgentResult> ExecuteAsync(string workspace, InboxConversationKey key, InboxAgentCommand command, CancellationToken cancellationToken);
}

public sealed class UnavailableInboxAgentActions : IInboxAgentActions
{
    public Task<InboxAgentControl?> ReadAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Agent controls are not connected on this device yet.");
    public Task<InboxAgentResult> ExecuteAsync(string workspace, InboxConversationKey key, InboxAgentCommand command, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Agent controls are not connected on this device yet.");
}

/// <summary>Scoped in-memory interaction state, separate from customer reply drafts.</summary>
public sealed class InboxAgentSession
{
    private readonly Dictionary<(string, InboxConversationKey), InboxAgentInteraction> _items = [];
    public InboxAgentInteraction For(string workspace, InboxConversationKey key) =>
        _items.TryGetValue((workspace, key), out var item) ? item : _items[(workspace, key)] = new();
    public void Clear() => _items.Clear();
}

public sealed class InboxAgentInteraction
{
    public InboxAgentControl? Control { get; private set; }
    public bool Busy { get; private set; }
    public bool NeedsRefresh { get; private set; }
    public string? Error { get; private set; }
    public string Answer { get; set; } = "";
    public InboxAgentCommand? Pending { get; private set; }
    public void Apply(InboxAgentControl? control)
    {
        if (Busy) return;
        if (Control?.Question?.Id != control?.Question?.Id) Answer = "";
        if (Control?.Revision != control?.Revision) Pending = null;
        Control = control; NeedsRefresh = false; Error = null;
    }
    public void RequireRefresh()
    { NeedsRefresh = true; Error = "Reply control could not be checked. Refresh before continuing."; }

    public async Task<InboxAgentResult?> ExecuteAsync(IInboxAgentActions service, string workspace, InboxConversationKey key,
        InboxAgentAction action, int? minutes, string? itemId, string? answer, CancellationToken token, bool saveForNextTime = false)
    {
        if (Busy || NeedsRefresh || Control is null) return null;
        var command = new InboxAgentCommand(Guid.NewGuid(), Control.Revision, action, minutes, itemId, answer?.Trim(), saveForNextTime);
        if (Pending is { } pending && pending with { RequestId = command.RequestId } == command) command = pending;
        Error = command.Validate(Control);
        if (Error is not null) return null;
        Pending = command; Busy = true;
        try
        {
            var result = await service.ExecuteAsync(workspace, key, command, token);
            token.ThrowIfCancellationRequested();
            Control = result.Control; Pending = null; Error = null;
            if (action == InboxAgentAction.Answer && Answer.Trim() == command.Answer) Answer = "";
            return result;
        }
        catch (InboxAgentConflictException)
        { NeedsRefresh = true; Pending = null; Error = "This conversation changed. Refresh to see who is replying and what still needs you."; }
        catch (OperationCanceledException) { /* An uncertain result retains the exact request for safe reconciliation/retry. */ }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { Error = "That change could not be confirmed. Your text is safe. Try again or refresh."; }
        finally { Busy = false; }
        return null;
    }
}
