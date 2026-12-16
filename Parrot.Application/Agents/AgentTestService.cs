using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.AgentTests;
using Parrot.Application.Integrations;
using Parrot.Application.Logging;
using Parrot.Application.Messaging;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Agents;

/// <summary>
/// "Test as a customer" for one agent: the owner's message goes to the AI service on the persisted topic, and the
/// agent answers it as it would a customer, live or still a draft. The reply is the AI service's to keep; the screen
/// reads it from the session's history there. Only an agent of the caller's workspace can be tested: any other id is
/// not found, the same as one that doesn't exist.
/// </summary>
public sealed partial class AgentTestService(
    IAgentOrchestratorClient orchestrator,
    IMessageBus bus,
    IOptions<KafkaSettings> kafka,
    TimeProvider clock,
    IAppLogger<AgentTestService> logger)
{
    /// <summary>The AI service reads this much of a message and no more.</summary>
    public const int MaxTextLength = 4000;

    public async Task<AgentTestMessageResponse> SendAsync(
        string workspaceId, string aiTenantId, string userId, string agentId, SendAgentTestMessageRequest request, CancellationToken cancellationToken)
    {
        (string sessionId, string text) = Validate(request);

        // Scoped to the workspace by the AI service's own list (drafts included), so another workspace's agent is
        // never found and the answer matches an id that doesn't exist.
        IReadOnlyList<Conversations.ConversationAgentRef> agents = await orchestrator.ListAgentsAsync(workspaceId, cancellationToken);
        if (!agents.Any(agent => string.Equals(agent.Id, agentId, StringComparison.Ordinal)))
            throw new NotFoundException("Agent not found.");

        DateTime now = clock.GetUtcNow().UtcDateTime;
        string conversationKey = $"demo:{workspaceId}:agent:{agentId}:{sessionId}";
        AgentTestMessagePersisted message = new()
        {
            CorrelationId = InboundMessagePublisher.CurrentCorrelationId(),
            Data = new AgentTestMessage
            {
                MessageId = $"demo:agent:{Guid.NewGuid():N}",
                ConversationKey = conversationKey,
                WorkspaceId = workspaceId,
                TenantId = aiTenantId,
                Sender = userId,
                Receiver = workspaceId,
                Text = text,
                SentAt = now,
                PersistedAt = now,
                TestTarget = new AgentTestTarget(agentId),
            },
        };

        // Keyed by the conversation, as every persisted message is, so a session's messages stay in order.
        await bus.PublishAsync(kafka.Value.PersistedTopic, conversationKey, message, cancellationToken);
        logger.LogInformation("agent_test.sent AgentId={AgentId} SessionId={SessionId} MessageId={MessageId}",
            agentId, sessionId, message.Data.MessageId);
        return new AgentTestMessageResponse(message.Data.MessageId, sessionId, now);
    }

    private static (string SessionId, string Text) Validate(SendAgentTestMessageRequest request)
    {
        List<string> errors = [];
        string sessionId = request.SessionId?.Trim() ?? string.Empty;
        string text = request.Text?.Trim() ?? string.Empty;
        // The AI service's rule; it also keeps the id from changing the conversation key's shape.
        if (!SessionIdPattern().IsMatch(sessionId)) errors.Add("Start a new test chat and try again.");
        if (text.Length == 0) errors.Add("Type a message to send.");
        else if (text.Length > MaxTextLength) errors.Add("Keep your message to 4,000 characters or fewer.");
        if (errors.Count > 0) throw new ValidationException(errors);
        return (sessionId, text);
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$")]
    private static partial Regex SessionIdPattern();
}
