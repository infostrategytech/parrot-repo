using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Parrot.Application.Agents;
using Parrot.Application.Conversations;
using Parrot.Application.Tasks;

namespace Parrot.Infrastructure.Agents;

/// <summary>
/// Names a task's agent from the AI service's agent list (by id) or its channel links (by connection). Both are cached
/// per workspace for a minute: tasks come in bursts and agents rarely change. Any failure is an unknown agent, never an
/// error, so a task is raised whether or not the AI service answers.
/// </summary>
public sealed class OmniAiTaskAgentDirectory(
    IAgentOrchestratorClient orchestrator,
    IMemoryCache cache,
    ILogger<OmniAiTaskAgentDirectory> logger) : ITaskAgentDirectory
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    public async Task<ConversationAgentRef?> FindAsync(string workspaceId, string? agentId, Guid connectionId, CancellationToken ct)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(agentId))
            {
                IReadOnlyList<ConversationAgentRef> agents = await CachedAsync(
                    $"task_agents:{workspaceId}", () => orchestrator.ListAgentsAsync(workspaceId, ct));
                return agents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
            }

            IReadOnlyDictionary<Guid, IReadOnlyList<ConversationAgentRef>> byConnection = await CachedAsync(
                $"task_connection_agents:{workspaceId}", () => orchestrator.GetConnectionAgentsAsync(workspaceId, ct));
            return byConnection.TryGetValue(connectionId, out IReadOnlyList<ConversationAgentRef>? onIt) && onIt.Count == 1 ? onIt[0] : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "task_agent_lookup.unavailable WorkspaceId={WorkspaceId} AgentId={AgentId} ConnectionId={ConnectionId}",
                workspaceId, agentId, connectionId);
            return null;
        }
    }

    private async Task<T> CachedAsync<T>(string key, Func<Task<T>> load)
        where T : class
    {
        if (cache.TryGetValue(key, out T? cached) && cached is not null)
        {
            return cached;
        }

        T loaded = await load();
        cache.Set(key, loaded, FreshFor);
        return loaded;
    }
}
