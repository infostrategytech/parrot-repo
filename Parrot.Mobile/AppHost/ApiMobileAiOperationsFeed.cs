using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The agents' day on the real app, from the same API as the web's (ApiAiOperationsFeed: api/ai-operations/today,
/// week, recent and waiting), so the phone's Agents screens work as the demo's (designer, 6 December 2026): each
/// agent's chats today, its week, its recent conversations, and whether it has replied yet. A figure asked for the
/// first time loads in the background and <see cref="Changed"/> says when it's there.
/// The figures cover every channel of the workspace, so only its owner sees them (as <see cref="ApiMobileAiActivity"/>):
/// for anyone else the feed stays unavailable and the screens say who can see it.
/// </summary>
public sealed class ApiMobileAiOperationsFeed(MobileApiSession api) : IAiOperationsFeed
{
    private const string AllChannels = "*";
    // No agent: the workspace's day, each reply counted once.
    private const string EveryAgent = "";

    private readonly ConcurrentDictionary<string, AgentDay> _days = new();
    private readonly ConcurrentDictionary<string, byte> _loading = new();
    private IReadOnlyList<WaitingQuestion> _waiting = [];
    private MobileApiSessionData? _session;
    private volatile bool _loaded;

    public bool Available => _loaded && Same(_session);

    // The same person and workspace: a renewed sign-in keeps the figures already read.
    private bool Same(MobileApiSessionData? session) => session is not null && api.Current is { } now && now.Account == session.Account;

    /// <summary>Signed in as someone other than the owner: the figures aren't theirs to see.</summary>
    public bool OwnerOnly { get; private set; }

    public event Action? Changed;

    // Agents whose day is read with every refresh, so their "chats today" is there when the list first draws.
    private readonly ConcurrentDictionary<string, byte> _wanted = new();
    public void Want(IEnumerable<string> agentIds) { foreach (var id in agentIds) _wanted.TryAdd(id, 0); }

    public AgentToday Today(AiAgent agent, string? channel = null) => Day(agent.Id, channel)?.Today ?? AgentToday.None;

    public AgentToday WorkspaceToday() => Day(EveryAgent, null)?.Today ?? AgentToday.None;

    public IReadOnlyList<int> Week(AiAgent agent, string? channel = null) => Day(agent.Id, channel)?.Week ?? [];

    public IReadOnlyList<RecentConversation> Recent(AiAgent agent, string? channel = null) => Day(agent.Id, channel)?.Recent ?? [];

    public IReadOnlyList<WaitingQuestion> Waiting(IReadOnlyList<AiAgent> agents) => Available ? _waiting : [];

    /// <summary>Reads every figure asked for so far again. Never throws: a failed read keeps the last figures.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (api.Current is not { } session || string.IsNullOrWhiteSpace(session.CurrentWorkspaceId)) return;
        if (session.Account != _session?.Account)
        {
            // Another workspace or sign-in: nothing of the last one's is shown for it.
            _session = session;
            _days.Clear();
            _waiting = [];
            _loaded = false;
            OwnerOnly = false;
        }
        _session = session;
        try
        {
            if (!await IsOwnerAsync(session, cancellationToken))
            {
                OwnerOnly = true;
                _loaded = false;
                return;
            }
            // The workspace's day and every agent asked for ahead (Want), with the waiting list: the page draws once, complete
            // (designer, 7 December 2026: it showed 0 and then moved twice).
            var keys = _days.Keys.Append(Key(EveryAgent, null)).Concat(_wanted.Keys.Select(id => Key(id, null))).Distinct();
            List<Task> loads = [.. keys.Select(key => LoadDayAsync(key, session, cancellationToken)), LoadWaitingAsync(session, cancellationToken)];
            await Task.WhenAll(loads);
            if (Same(session)) _loaded = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException) { }
        finally { if (Same(session)) Changed?.Invoke(); }
    }

    private AgentDay? Day(string agentId, string? channel)
    {
        if (!Available) return null;
        string key = Key(agentId, channel);
        if (_days.TryGetValue(key, out AgentDay? day)) return day;
        if (_loading.TryAdd(key, 0)) _ = LoadLaterAsync(key);
        return null;
    }

    // Asked for the first time: loaded, then the screens are told. A failed load leaves zeros, so a screen settles rather
    // than asking on every draw; the next refresh reads it again.
    private async Task LoadLaterAsync(string key)
    {
        MobileApiSessionData? session = _session;
        try
        {
            if (session is not null) await LoadDayAsync(key, session, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            _days.TryAdd(key, AgentDay.None);
        }
        finally
        {
            _loading.TryRemove(key, out _);
        }
        if (Same(session)) Changed?.Invoke();
    }

    private async Task LoadDayAsync(string key, MobileApiSessionData session, CancellationToken cancellationToken)
    {
        (string agentId, string? channel) = Split(key);
        List<string> filters = [];
        if (agentId != EveryAgent) filters.Add($"agentId={Uri.EscapeDataString(agentId)}");
        if (channel is not null) filters.Add($"channel={Uri.EscapeDataString(channel)}");
        string query = string.Join("&", filters);
        Task<TodayRow> today = GetAsync<TodayRow>($"api/ai-operations/today?{query}", session, cancellationToken);
        Task<List<int>> week = GetAsync<List<int>>($"api/ai-operations/week?{query}", session, cancellationToken);
        Task<List<RecentRow>> recent = GetAsync<List<RecentRow>>($"api/ai-operations/recent?{string.Join("&", filters.Append("limit=20"))}", session, cancellationToken);
        await Task.WhenAll(today, week, recent);
        if (!Same(session)) return;
        TodayRow t = await today;
        _days[key] = new AgentDay(
            new AgentToday(Math.Max(0, t.Conversations), Math.Max(0, t.AnsweredAlone), Math.Max(0, t.PassedToTeam), Math.Max(0, t.TasksCreated), t.TeamReplyMinutes),
            (await week) is { Count: 7 } days ? days : [],
            (await recent).Where(row => !string.IsNullOrWhiteSpace(row.Customer)).Select(row => new RecentConversation(
                row.Customer!, row.Channel ?? "", Enum.TryParse(row.Outcome, true, out ConversationOutcome outcome) ? outcome : ConversationOutcome.PassedToTeam,
                row.Task, Math.Max(0, row.MinutesAgo))).ToList());
    }

    private async Task LoadWaitingAsync(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        List<WaitingRow> waiting = await GetAsync<List<WaitingRow>>("api/ai-operations/waiting", session, cancellationToken);
        if (!Same(session)) return;
        _waiting = [.. waiting.Where(row => row is not null).Select(row => new WaitingQuestion(row.AgentName ?? "", row.Customer ?? "", row.Question ?? "")
        { AgentId = row.AgentId, ConversationId = row.ConversationId, MessageId = row.MessageId })];
    }

    // The owner only, as the workspace activity on the phone: the API counts every channel, not only the viewer's.
    private async Task<bool> IsOwnerAsync(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        Access access = await GetAsync<Access>("api/workspaces/current/access", session, cancellationToken);
        return string.Equals(access.WorkspaceId, session.CurrentWorkspaceId, StringComparison.Ordinal)
            && access.IsCustomRole is false && string.Equals(access.Role, "Owner", StringComparison.Ordinal);
    }

    private async Task<T> GetAsync<T>(string path, MobileApiSessionData session, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using HttpResponseMessage response = await api.SendAsync(request, timeout.Token, session);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(timeout.Token) ?? throw new JsonException("The server returned an empty response.");
    }

    private static string Key(string agentId, string? channel) => $"{agentId}|{(string.IsNullOrWhiteSpace(channel) ? AllChannels : channel.ToLowerInvariant())}";

    private static (string AgentId, string? Channel) Split(string key)
    {
        int at = key.LastIndexOf('|');
        string channel = key[(at + 1)..];
        return (key[..at], channel == AllChannels ? null : channel);
    }

    private sealed record AgentDay(AgentToday Today, IReadOnlyList<int> Week, IReadOnlyList<RecentConversation> Recent)
    {
        public static readonly AgentDay None = new(AgentToday.None, [], []);
    }

    private sealed record TodayRow(int Conversations, int AnsweredAlone, int PassedToTeam, int TasksCreated, int? TeamReplyMinutes);
    private sealed record RecentRow(string? Customer, string? Channel, string? Outcome, string? Task, int MinutesAgo);
    private sealed record WaitingRow(string? AgentName, string? Customer, string? Question, string? AgentId, string? ConversationId, string? MessageId);
    private sealed record Access(string? WorkspaceId, string? Role, bool? IsCustomRole);
}
