using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

public sealed record MobileAgentQuestion(InboxConversationKey Key, string? AgentId, string Question);

public interface IMobileAgentQuestions
{
    /// <summary>Pending questions the signed-in person can act on in Inbox, not tasks or approvals.</summary>
    Task<IReadOnlyList<MobileAgentQuestion>> ReadAsync(string? agentId, CancellationToken cancellationToken);
    /// <summary>The questions as last read for this agent (or all), shown at once while they're read again; null before.</summary>
    IReadOnlyList<MobileAgentQuestion>? Kept(string? agentId) => null;
}
