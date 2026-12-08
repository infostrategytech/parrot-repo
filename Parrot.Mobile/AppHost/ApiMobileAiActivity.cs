using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>Read-only workspace totals. The current API aggregates across all channels, so only owners see it here.</summary>
public sealed class ApiMobileAiActivity(MobileApiSession api) : IMobileAiActivity
{
    public bool Available => true;

    public Task<MobileAiActivitySnapshot> ReadAsync(CancellationToken cancellationToken) => ReadScopedAsync(null, null, includeWeek: true, cancellationToken);

    public Task<MobileAiActivitySnapshot> ReadTodayAsync(CancellationToken cancellationToken) => ReadScopedAsync(null, null, includeWeek: false, cancellationToken);

    public Task<MobileAiActivitySnapshot> ReadAgentAsync(string agentId, string? channel, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(agentId) ? Task.FromResult(new MobileAiActivitySnapshot()) : ReadScopedAsync(agentId, channel, includeWeek: true, cancellationToken);

    private async Task<MobileAiActivitySnapshot> ReadScopedAsync(string? agentId, string? channel, bool includeWeek, CancellationToken cancellationToken)
    {
        var session = api.Current;
        if (session is null || string.IsNullOrWhiteSpace(session.CurrentWorkspaceId)) return new();

        var access = await ReadAsync<WorkspaceAccess>("api/workspaces/current/access", session, cancellationToken);
        EnsureSameSession(session, cancellationToken);
        if (access.Status == HttpStatusCode.Forbidden) return new(OwnerOnly: true);
        if (access.Value is not { IsCustomRole: not null, Role: not null } grant ||
            !string.Equals(grant.WorkspaceId, session.CurrentWorkspaceId, StringComparison.Ordinal))
            return new();
        if (grant.IsCustomRole is true || !string.Equals(grant.Role, "Owner", StringComparison.Ordinal))
            return new(OwnerOnly: true);

        var query = agentId is null ? "" : $"?agentId={Uri.EscapeDataString(agentId)}";
        if (channel is not null && agentId is not null) query += $"&channel={Uri.EscapeDataString(channel)}";
        var today = ReadAsync<TodayPayload>($"api/ai-operations/today{query}", session, cancellationToken);
        var week = includeWeek ? ReadAsync<int?[]>($"api/ai-operations/week{query}", session, cancellationToken)
            : Task.FromResult(default(ActivityRead<int?[]>));
        await Task.WhenAll(today, week);
        EnsureSameSession(session, cancellationToken);

        var day = (await today).Value is
            { Conversations: >= 0, AnsweredAlone: >= 0, PassedToTeam: >= 0, TasksCreated: >= 0, TeamReplyMinutes: null or >= 0 } row
            ? new Parrot.Web.Features.Dashboard.AiAgents.AgentToday(row.Conversations.Value, row.AnsweredAlone.Value,
                row.PassedToTeam.Value, row.TasksCreated.Value, row.TeamReplyMinutes)
            : null;
        var days = await week;
        return days.Value is { Length: 7 } counts && counts.All(count => count is >= 0)
            ? new(day, counts.Select(count => count!.Value).ToArray(),
                DateOnly.FromDateTime((days.ServerTime ?? DateTimeOffset.UtcNow).UtcDateTime))
            : new(day);
    }

    private async Task<ActivityRead<T>> ReadAsync<T>(string path, MobileApiSessionData session, CancellationToken cancellationToken) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            EnsureSameSession(session, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            using var response = await api.SendAsync(request, timeout.Token, session);
            return new(response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(timeout.Token) : null,
                response.StatusCode, response.Headers.Date);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { return new(); }
    }

    private void EnsureSameSession(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, session)) throw new OperationCanceledException("The workspace changed.");
    }

    private readonly record struct ActivityRead<T>(T? Value, HttpStatusCode? Status, DateTimeOffset? ServerTime);
    private sealed record WorkspaceAccess(string? WorkspaceId, string? Role, bool? IsCustomRole);
    private sealed record TodayPayload(int? Conversations, int? AnsweredAlone, int? PassedToTeam, int? TasksCreated, int? TeamReplyMinutes);
}
