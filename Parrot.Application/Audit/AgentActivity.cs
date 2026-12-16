using System.Text.Json.Serialization;

namespace Parrot.Application.Audit;

/// <summary>
/// A message on Omni-AI's <c>activity.events</c> topic: something an agent did that never reaches Parrot's API (a
/// tool call refused by policy, a question for a person, a hand-over, a change made inside Omni-AI), or what happened
/// to the business's knowledge (an upload processed, a suggestion decided). Named as Omni sends it; <c>workspace_id</c> is the same id as <c>tenant_id</c> on agent.events.
/// </summary>
public sealed record AgentActivityMessage(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("event_id")] string? EventId,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("workspace_id")] string? WorkspaceId,
    [property: JsonPropertyName("occurred_at")] DateTime OccurredAt,
    [property: JsonPropertyName("actor")] AgentActivityActor? Actor,
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("detail")] string? Detail,
    [property: JsonPropertyName("conversation")] AgentActivityConversation? Conversation,
    [property: JsonPropertyName("severity")] string? Severity);

/// <summary>
/// <c>kind</c> is agent (with its id and name), person (with its id, the <c>sub</c> of the token Omni was called
/// with, which is the user's id here; no name) or system.
/// </summary>
public sealed record AgentActivityActor(
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? Name);

/// <summary>The customer conversation it happened in: the channel connection and the customer's reference on it.</summary>
public sealed record AgentActivityConversation(
    [property: JsonPropertyName("connection_id")] string? ConnectionId,
    [property: JsonPropertyName("sender")] string? Sender);

/// <summary>
/// Turns an Omni-AI activity event into its activity log entry: as the agent or person that did it (or yára), at the time it
/// happened, under Omni's event id so a second delivery isn't logged twice. The tool is named in words ("the refund
/// tool"), and the customer's chat is added to the detail when it happened in one.
/// </summary>
public static class AgentActivity
{
    /// <summary>The schema this reads; a later one is read for the fields it shares.</summary>
    public const int SchemaVersion = 1;

    private const int DetailMax = 200;

    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["agents.tool_denied"] = AuditActions.AgentToolDenied,
        ["agents.question_asked"] = AuditActions.AgentQuestionAsked,
        ["agents.handoff"] = AuditActions.AgentHandoff,
        ["agents.tool_executed"] = AuditActions.AgentToolExecuted,
        ["agents.tool_failed"] = AuditActions.AgentToolFailed,
        ["knowledge.ingestion_completed"] = AuditActions.KnowledgeIngestionCompleted,
        ["knowledge.ingestion_failed"] = AuditActions.KnowledgeIngestionFailed,
        ["knowledge.suggestion_approved"] = AuditActions.KnowledgeSuggestionApproved,
        ["knowledge.suggestion_rejected"] = AuditActions.KnowledgeSuggestionRejected,
        ["knowledge.suggestion_published"] = AuditActions.KnowledgeSuggestionPublished,
        // agents.deployed is left out on purpose: switching an agent on goes through SetLiveAsync, which already logs
        // agents.turned_on as the person, so Omni's entry would show the owner the same thing twice.
    };

    // Tools as an owner would name them. Any other is named from its last part ("bookings.create_appointment" is
    // "the create appointment tool").
    private static readonly Dictionary<string, string> Tools = new(StringComparer.Ordinal)
    {
        ["payments.refund"] = "refund",
        ["memory.write"] = "customer notes",
        ["bookings.create_appointment"] = "booking",
        ["bookings.reschedule_appointment"] = "reschedule",
        ["bookings.cancel_appointment"] = "cancel booking",
    };

    /// <summary>The conversation's channel and customer, when it happened in one and both are readable.</summary>
    public static (Guid ConnectionId, string Sender)? ConversationOf(AgentActivityMessage message) =>
        message.Conversation is { ConnectionId: { } connection, Sender: { Length: > 0 } sender } && Guid.TryParse(connection, out Guid id)
            ? (id, sender.Trim())
            : null;

    /// <summary>
    /// The log entry for <paramref name="message"/>, or null when it can't be logged (a type this doesn't know, or no
    /// id or workspace). <paramref name="customer"/> is who the conversation was with, named as the customer list or
    /// the channel names them.
    /// </summary>
    public static AuditImport? ToImport(AgentActivityMessage message, string? customer)
    {
        if (message.SchemaVersion < SchemaVersion
            || message.Type is null || !Types.TryGetValue(message.Type, out string? action)
            || !Guid.TryParse(message.EventId, out Guid id) || id == Guid.Empty
            || string.IsNullOrWhiteSpace(message.WorkspaceId))
        {
            return null;
        }

        bool byAgent = string.Equals(message.Actor?.Kind, AuditActorKinds.Agent, StringComparison.Ordinal);
        // A person is named from the user list; one it doesn't know is logged as yára.
        string? person = string.Equals(message.Actor?.Kind, AuditActorKinds.Person, StringComparison.Ordinal)
            ? Text(message.Actor!.Id)
            : null;
        string? subject = Text(message.Subject);
        // A tool is named in words; a question to the owner names its topic, a hand-over its team member.
        bool aboutTool = action is AuditActions.AgentToolDenied or AuditActions.AgentToolExecuted or AuditActions.AgentToolFailed
            || (action == AuditActions.AgentQuestionAsked && byAgent);
        if (aboutTool && subject is not null)
        {
            subject = ToolName(subject);
        }

        string? detail = Text(message.Detail);
        if (action == AuditActions.AgentHandoff)
        {
            // Omni words it; should it not, the log still reads as a sentence.
            detail ??= $"Handed the conversation to {subject ?? "the team"}";
        }

        return new AuditImport(
            id,
            message.OccurredAt == default ? DateTime.UtcNow : message.OccurredAt.ToUniversalTime(),
            message.WorkspaceId.Trim(),
            OwnerId: null,
            ActorUserId: person,
            action,
            subject,
            InChat(detail, customer),
            Client: "unknown",
            AgentId: byAgent ? Text(message.Actor!.Id) : null,
            AgentName: byAgent ? Text(message.Actor!.Name) ?? "AI agent" : null);
    }

    /// <summary>"payments.refund" is "the refund tool".</summary>
    public static string ToolName(string tool)
    {
        string key = tool.Trim();
        string words = Tools.TryGetValue(key, out string? known)
            ? known
            : key[(key.LastIndexOf('.') + 1)..].Replace('_', ' ').Trim();
        return words.Length == 0 ? key : $"the {words} tool";
    }

    // "the reason (Ada Obi's chat)", cutting the reason, not the chat, to fit.
    private static string? InChat(string? detail, string? customer)
    {
        if (string.IsNullOrWhiteSpace(customer))
        {
            return Clip(detail, DetailMax);
        }

        string chat = $"{customer.Trim()}'s chat";
        if (detail is null)
        {
            return Clip($"in {chat}", DetailMax);
        }

        string suffix = $" ({chat})";
        int room = DetailMax - suffix.Length;
        return room < 20 ? Clip(detail, DetailMax) : Clip(detail, room) + suffix;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Clip(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..(max - 1)] + "…";
}
