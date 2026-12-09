using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

public sealed class ApiMobileAgentQuestions(MobileApiSession api) : IMobileAgentQuestions
{
    // The last answer per agent (or "" for all), for this sign-in only (designer, 7 December 2026: the card appeared last
    // and pushed the list down).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<MobileAgentQuestion>> _kept = new();
    private MobileApiSessionData? _keptFor;
    public IReadOnlyList<MobileAgentQuestion>? Kept(string? agentId) =>
        _keptFor is { } kept && api.Current?.Account == kept.Account
            ? _kept.TryGetValue(agentId ?? "", out var rows) ? rows
            // One agent's, from everyone's (read when the app opens), until its own are read.
            : agentId is not null && _kept.TryGetValue("", out var all) ? all.Where(row => string.Equals(row.AgentId, agentId, StringComparison.Ordinal)).ToList() : null
            : null;

    public async Task<IReadOnlyList<MobileAgentQuestion>> ReadAsync(string? agentId, CancellationToken cancellationToken)
    {
        var rows = await ReadFreshAsync(agentId, cancellationToken);
        if (api.Current is { } session)
        {
            if (_keptFor?.Account != session.Account) _kept.Clear();
            _keptFor = session;
            _kept[agentId ?? ""] = rows;
        }
        return rows;
    }

    private async Task<IReadOnlyList<MobileAgentQuestion>> ReadFreshAsync(string? agentId, CancellationToken cancellationToken)
    {
        if (api.Current is not { } session || string.IsNullOrWhiteSpace(session.CurrentWorkspaceId)) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(11));
        try
        {
            var access = await ReadAsync<Access>("api/workspaces/current/access", session, timeout.Token);
            if (!(api.Current?.Account == session.Account) || access?.WorkspaceId != session.CurrentWorkspaceId ||
                access.Permissions is not { } permissions || !permissions.Contains("conversations.view", StringComparer.Ordinal) ||
                !permissions.Contains("conversations.take-over", StringComparer.Ordinal)) return [];

            // Parrot already filters the waiting list to the caller's allowed connections. Do not use
            // Omni's workspace-wide count or try to infer a question from conversation previews or Tasks.
            var open = await ReadAsync<List<WaitingItem>>("api/ai-operations/waiting", session, timeout.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (open is null || !(api.Current?.Account == session.Account)) return [];
            return open.Where(row => row is not null && row.ApprovalId is null &&
                    (agentId is null || string.Equals(agentId, row.AgentId, StringComparison.Ordinal)))
                .Select(row => ParseKey(row.ConversationId) is { } key
                    ? new MobileAgentQuestion(key, row.AgentId, row.Question ?? "") : null)
                .OfType<MobileAgentQuestion>().DistinctBy(item => item.Key).ToList();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is (HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)) { return []; }
    }

    private async Task<T?> ReadAsync<T>(string path, MobileApiSessionData session, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!(api.Current?.Account == session.Account)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using var response = await api.SendAsync(request, cancellationToken, session);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(cancellationToken) : null;
    }

    private static InboxConversationKey? ParseKey(string? value)
    {
        var split = value?.IndexOf(':') ?? -1;
        if (split != 36 || value is null || !Guid.TryParseExact(value[..split], "D", out var connection) || connection == Guid.Empty) return null;
        var sender = value[(split + 1)..];
        return string.IsNullOrWhiteSpace(sender) ? null : new InboxConversationKey(connection, sender);
    }

    private sealed record Access(string? WorkspaceId, List<string>? Permissions);
    private sealed record WaitingItem(string? AgentId, string? Question, string? ApprovalId, string? ConversationId);
}
