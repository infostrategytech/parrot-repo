namespace Parrot.Application.Agents;

/// <summary>
/// A "Test as a customer" message to one agent, on the persisted topic (Omni handover, 11 December 2026): the same
/// envelope as <see cref="Messaging.MessagePersisted"/> v2, marked as a test (<see cref="AgentTestMessage.CommsType"/>
/// AgentTest with <see cref="AgentTestMessage.IsDemo"/>), so the AI service answers it through the agent's real answer
/// path and sends its reply to no customer. Nothing in Parrot stores it, and the inbox's reader skips it.
/// </summary>
public sealed record AgentTestMessagePersisted
{
    public int SchemaVersion { get; init; } = 2;

    public string Source { get; init; } = AgentTestMessage.WebPlatform;

    required public AgentTestMessage Data { get; init; }

    required public string CorrelationId { get; init; }
}

/// <summary>The message: from the person testing (<see cref="Sender"/>) to the workspace, with no connection.</summary>
public sealed record AgentTestMessage
{
    public const string WebPlatform = "web";
    public const string AgentTestCommsType = "AgentTest";

    /// <summary>"demo:agent:" and a new id; the service publishes a replay of the same id once only.</summary>
    required public string MessageId { get; init; }

    /// <summary>demo:{workspaceId}:agent:{agentId}:{sessionId}: one session is one conversation.</summary>
    required public string ConversationKey { get; init; }

    public string Platform { get; init; } = WebPlatform;

    /// <summary>Always null: a test reaches no channel.</summary>
    public Guid? ConnectionId { get; init; }

    required public string WorkspaceId { get; init; }

    /// <summary>The account that owns the workspace, as on every message the AI service reads.</summary>
    required public string TenantId { get; init; }

    public bool Outgoing { get; init; }

    /// <summary>The person testing.</summary>
    required public string Sender { get; init; }

    /// <summary>The workspace.</summary>
    required public string Receiver { get; init; }

    public string Type { get; init; } = "text";

    required public string Text { get; init; }

    required public DateTime SentAt { get; init; }

    required public DateTime PersistedAt { get; init; }

    public string CommsType { get; init; } = AgentTestCommsType;

    public bool IsDemo { get; init; } = true;

    required public AgentTestTarget TestTarget { get; init; }
}

/// <summary>The agent answering; the same one the conversation key names.</summary>
public sealed record AgentTestTarget(string AgentId);
