using System.Text.Json;
using Parrot.Application.Conversations;

namespace Parrot.Application.Agents;

/// <summary>The owner's answer to an approval the agent asked for: "approved" or "denied", with anything they want the agent told.</summary>
public sealed record ApprovalDecision(string Decision, string DecidedBy, string? Instruction);

/// <summary>What the orchestrator did with the decision: the turn it resumed, where it ended, and what it told the customer.</summary>
public sealed record ApprovalDecisionResult(string? TurnId, string? Status, string? Reply);

/// <summary>A message typed on a test screen, answered by the owner's live configuration but delivered to no customer.</summary>
public sealed record TestTurnRequest(string ConversationKey, string CustomerRef, string Text, string? CustomerName = null);

public sealed record TestTurnResult(string? TurnId, string? Status, string? Decision, string? Reply, double Confidence);

/// <summary>
/// The AI orchestrator (Omni-AI) as this API calls it, always on an owner's
/// behalf: the token presented names the owner as the tenant. Every failure
/// to reach it or to get an answer is a <see cref="Parrot.Domain.Exceptions.ServiceUnavailableException"/>;
/// what the orchestrator said in its error body never reaches a client.
/// </summary>
public interface IAgentOrchestratorClient
{
    Task<ApprovalDecisionResult> DecideApprovalAsync(string ownerUserId, string approvalId, ApprovalDecision decision, CancellationToken cancellationToken = default);

    /// <summary>A turn's trace, as the orchestrator renders it.</summary>
    Task<JsonElement> GetTraceAsync(string ownerUserId, string traceId, CancellationToken cancellationToken = default);

    /// <summary>The specialists' capability cards.</summary>
    Task<JsonElement> GetRegistryAsync(string ownerUserId, CancellationToken cancellationToken = default);

    Task<TestTurnResult> RunTestTurnAsync(string ownerUserId, TestTurnRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The live agents covering each channel platform (whatsapp, facebook, instagram, tiktok) for this workspace.
    /// Keyed by platform (lowercase). Returns an empty dictionary when OmniAi is not enabled.
    /// </summary>
    Task<IReadOnlyDictionary<string, ConversationAgentRef>> GetChannelAgentMapAsync(string ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The live agents switched on for each of the workspace's connections, read in full: several can share one.
    /// A connection no live agent answers on is left out. The AI service's hidden super agent is never among them:
    /// the service leaves it out of its agent list, and it has no channel links. Empty when OmniAi is not enabled.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConversationAgentRef>>> GetConnectionAgentsAsync(string ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every agent of the workspace, live or not, with its name: for naming an agent by its id after the fact (one
    /// switched off since still raised what it raised). Empty when OmniAi is not enabled.
    /// </summary>
    Task<IReadOnlyList<ConversationAgentRef>> ListAgentsAsync(string ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>The specialist tool ids currently connected to an agent (e.g. "google-calendar"). Empty when the agent
    /// has none, or when OmniAi is not enabled.</summary>
    Task<IReadOnlyList<string>> ListAgentSpecialistsAsync(string ownerUserId, string agentId, CancellationToken cancellationToken = default);

    /// <summary>Registers a specialist with an agent in the orchestrator so it routes scheduling tool calls to the right
    /// provider for that agent.</summary>
    Task ConnectSpecialistAsync(string ownerUserId, string agentId, string specialistId, CancellationToken cancellationToken = default);

    /// <summary>Removes a specialist from an agent. Safe to call when the specialist isn't connected.</summary>
    Task DisconnectSpecialistAsync(string ownerUserId, string agentId, string specialistId, CancellationToken cancellationToken = default);
}
