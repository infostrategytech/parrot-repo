using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

public sealed partial class ApiMobileAgentDirectory
{
    private const string CreatePermission = "agents.create";
    private const string EditPermission = "agents.edit";
    private MobileApiSessionData? _workspace;
    private Access? _access;
    private bool _channelsLoaded;
    private readonly Dictionary<string, SavedAgent> _remembered = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writes = new(1);
    private readonly Dictionary<string, string> _unconfirmedCreates = new(StringComparer.Ordinal);

    // Who and which workspace, the same across sign-in renewals, so a renewal doesn't empty the agents ("Agent not found").
    public object? WorkspaceSession => api.Current?.Account;
    public bool CanCreate => Allowed(CreatePermission);
    public bool CanEdit => Allowed(EditPermission);
    public bool ChannelsLoaded => _channelsLoaded && SameAccount(_workspace, api.Current);
    public bool CanDelete(AiAgent agent) => CanEdit && _remembered.TryGetValue(agent.Id, out var saved) && saved.Row.Status == "draft";

    public async Task<IReadOnlyList<AiAgent>> ListAsync(CancellationToken cancellationToken = default)
    {
        var session = Session();
        if (!SameAccount(session, _workspace))
        {
            _access = null;
            _remembered.Clear();
            _unconfirmedCreates.Clear();
            _channelsLoaded = false;
        }
        // The latest sign-in for this person and workspace. A renewal (every few minutes) keeps what was read: the agents,
        // whether they can be edited and where they answer (designer, 7 December 2026: "Not on the phone yet" mid-chat).
        _workspace = session;
        var access = ReadAccessAsync(session, cancellationToken);
        var result = await ReadAsync(cancellationToken);
        var grant = await access;
        EnsureSameSession(session, cancellationToken);
        _access = grant;
        if (result.Status != MobileAgentDirectoryStatus.Loaded)
            throw Failure(result.Status == MobileAgentDirectoryStatus.Forbidden ? HttpStatusCode.Forbidden : null);
        if (result.Agents.Count == 0) _remembered.Clear();
        _channelsLoaded = result.ChannelsLoaded;
        return result.Agents;
    }

    public async Task<AiAgent> CreateAsync(AiAgent agent, CancellationToken cancellationToken = default)
    {
        var session = Session();
        await _writes.WaitAsync(cancellationToken);
        try
        {
            var grant = await RequireAsync(session, CreatePermission, cancellationToken);
            var wanted = Keys(agent);
            var connections = wanted.Count == 0 ? [] : await ConnectionsAsync(session, wanted, grant, cancellationToken);
            var body = Fields(agent);
            body["settings"] = Settings(agent.Settings);
            body["connection_ids"] = connections.Select(connection => connection.Id).ToArray();
            var signature = JsonSerializer.Serialize(body, Json);
            if (!_unconfirmedCreates.TryGetValue(signature, out var key))
                _unconfirmedCreates[signature] = key = Guid.NewGuid().ToString("N");
            AgentRow saved;
            try { saved = await SendAsync<AgentRow>(HttpMethod.Post, "api/v1/agents", session, body, null, key, cancellationToken); }
            catch (MobileAgentSaveException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            { _unconfirmedCreates.Remove(signature); throw; }
            var mapped = Remember(saved, connections.Select(connection => connection.Channel!));
            _unconfirmedCreates.Remove(signature);
            return mapped;
        }
        finally { _writes.Release(); }
    }

    public async Task SaveAsync(AiAgent agent, CancellationToken cancellationToken = default)
    {
        var session = Session();
        await _writes.WaitAsync(cancellationToken);
        try
        {
            var grant = await RequireAsync(session, EditPermission, cancellationToken);
            var before = Baseline(agent.Id);
            if (!ReferenceEquals(before.Presented, agent))
                throw new MobileAgentSaveException("This agent was refreshed. Open its latest settings and try again.");
            var wanted = Keys(agent);
            var channelChange = !wanted.SetEquals(Keys(before.Model));
            if (channelChange && !ChannelsLoaded)
                throw new MobileAgentSaveException("Reload the agent’s channel assignments before changing them.");
            var plan = channelChange ? await PlanChannelsAsync(agent.Id, session, wanted, grant, cancellationToken) : null;

            var patch = Delta(Fields(before.Model), Fields(agent));
            var settings = Delta(Settings(before.Model.Settings), Settings(agent.Settings));
            if (settings.ContainsKey("big_order_naira") && agent.Settings.BigOrderCurrency is { Length: > 0 } currency && currency != "NGN")
                throw new MobileAgentSaveException("Change this threshold on the web. The mobile amount field currently saves naira only.");
            if (settings.Count > 0) patch["settings"] = settings;
            if (patch.Count > 0)
            {
                var saved = await SendAsync<AgentRow>(HttpMethod.Patch, PathOf(agent.Id), session, patch, VersionOf(before.Row), null, cancellationToken);
                Remember(saved, Keys(before.Model), agent.Id);
            }
            if (plan is not null)
            {
                try
                {
                    foreach (var item in plan.Add)
                        await SendAsync<JsonElement>(HttpMethod.Post, "api/v1/channels", session,
                            new { agent_id = agent.Id, connection_id = item.Id }, null, null, cancellationToken);
                    foreach (var item in plan.Resume)
                        await SendAsync<JsonElement>(HttpMethod.Patch, AssignmentPath(item.ConnectionId!.Value, agent.Id), session,
                            new { enabled = true }, item.Version, null, cancellationToken);
                    foreach (var item in plan.Remove)
                        await SendAsync<JsonElement>(HttpMethod.Delete, AssignmentPath(item.ConnectionId!.Value, agent.Id), session,
                            null, item.Version, null, cancellationToken);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    EnsureSameSession(session, cancellationToken);
                    _channelsLoaded = false;
                    throw new MobileAgentSaveException("Some channel changes couldn’t be confirmed. Check the current assignments before trying again.", (ex as HttpRequestException)?.StatusCode);
                }
                Remember(Baseline(agent.Id).Row, wanted, agent.Id);
            }
        }
        finally { _writes.Release(); }
    }

    public Task SetLiveAsync(string agentId, bool on, CancellationToken cancellationToken = default) =>
        ChangeAsync(agentId, async (session, before) =>
        {
            if (on && (!ChannelsLoaded || Keys(before.Model).Count == 0))
                throw new MobileAgentSaveException("Choose a connected channel before turning this agent on.");
            var saved = await SendAsync<AgentRow>(HttpMethod.Patch, $"{PathOf(agentId)}/live", session,
                new { is_live = on }, VersionOf(before.Row), null, cancellationToken);
            Remember(saved, Keys(before.Model), agentId);
        }, cancellationToken);

    public Task DeleteAsync(string agentId, CancellationToken cancellationToken = default) =>
        ChangeAsync(agentId, async (session, before) =>
        {
            if (before.Row.Status != "draft") throw new MobileAgentSaveException("Only agents that are still drafts can be deleted from the phone.");
            await SendAsync<JsonElement>(HttpMethod.Delete, PathOf(agentId), session, null, VersionOf(before.Row), null, cancellationToken);
            _remembered.Remove(agentId);
        }, cancellationToken);

    private async Task ChangeAsync(string id, Func<MobileApiSessionData, SavedAgent, Task> change, CancellationToken token)
    {
        var session = Session();
        await _writes.WaitAsync(token);
        try
        {
            await RequireAsync(session, EditPermission, token);
            await change(session, Baseline(id));
        }
        finally { _writes.Release(); }
    }

    private async Task<ChannelPlan> PlanChannelsAsync(string id, MobileApiSessionData session, HashSet<string> wanted, Access grant, CancellationToken token)
    {
        var existing = (await ReadPagesAsync<ChannelRow>("api/v1/channels", session, token))
            .Where(link => string.Equals(link.AgentId, id, StringComparison.Ordinal)).ToList();
        if (existing.Any(link => link.ConnectionId is not { } cid || cid == Guid.Empty || link.Version is not > 0 ||
                link.Platform is null || link.Enabled is null) ||
            existing.Select(link => link.ConnectionId).Distinct().Count() != existing.Count)
            throw new MobileAgentSaveException("The saved channel assignments couldn’t be verified. No changes were made.");
        var before = Keys(Baseline(id).Model);
        var addedKinds = wanted.Except(before, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Leave every untouched platform and its exact individual accounts alone.
        var choices = addedKinds.Count == 0 ? [] : await ConnectionsAsync(session, addedKinds, grant, token);
        var byId = existing.ToDictionary(link => link.ConnectionId!.Value);
        var remove = existing.Where(link => link.Enabled == true && !wanted.Contains(link.Platform!)).ToList();
        if (remove.Any(link => !CanReach(grant, link.Platform!)))
            throw Failure(HttpStatusCode.Forbidden);
        return new(choices.Where(link => !byId.ContainsKey(link.Id)).ToList(),
            choices.Where(link => byId.TryGetValue(link.Id, out var assigned) && assigned.Enabled == false).Select(link => byId[link.Id]).ToList(), remove);
    }

    private async Task<List<Connection>> ConnectionsAsync(MobileApiSessionData session, HashSet<string> wanted, Access grant, CancellationToken token)
    {
        var links = await ReadMainAsync<List<Connection>>("api/connections", session, token);
        var matches = links.Where(link => link.Id != Guid.Empty && link.Channel is not null &&
            wanted.Contains(link.Channel) && CanReach(grant, link.Channel)).DistinctBy(link => link.Id).ToList();
        if (!wanted.SetEquals(matches.Select(link => link.Channel!)))
            throw new MobileAgentSaveException("One of these channels isn’t available to you. Check the workspace connections and try again.");
        return matches;
    }

    private async Task<Access?> ReadAccessAsync(MobileApiSessionData session, CancellationToken token)
    {
        try
        {
            var access = await ReadMainAsync<Access>("api/workspaces/current/access", session, token);
            return string.Equals(access.WorkspaceId, session.CurrentWorkspaceId, StringComparison.Ordinal) &&
                access.Permissions is not null && access.Channels is not null ? access : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        { EnsureSameSession(session, token); return null; }
    }

    private async Task<Access> RequireAsync(MobileApiSessionData session, string permission, CancellationToken token)
    {
        EnsureSameSession(session, token);
        if (!SameAccount(_workspace, session)) throw new MobileAgentSaveException("Reopen Agents in this workspace before making changes.");
        _access = await ReadAccessAsync(session, token);
        if (!Allowed(permission)) throw Failure(HttpStatusCode.Forbidden);
        return _access!;
    }

    private bool Allowed(string permission) => SameAccount(_workspace, api.Current) && _access?.Permissions?.Contains(permission, StringComparer.Ordinal) == true;
    private static bool CanReach(Access grant, string channel) => grant.Channels is { Count: 0 } || grant.Channels?.Contains(channel, StringComparer.OrdinalIgnoreCase) == true;

    private MobileApiSessionData Session() => Available && api.Current is { } session ? session
        : throw new MobileAgentSaveException("Sign in to see your agents.");

    private async Task<T> ReadMainAsync<T>(string path, MobileApiSessionData session, CancellationToken token) where T : class
    {
        EnsureSameSession(session, token);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        using var response = await api.SendAsync(request, token, session);
        EnsureSameSession(session, token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<T>(token) ?? throw new JsonException("Expected a response.");
        EnsureSameSession(session, token);
        return result;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, MobileApiSessionData session, object? body, int? version, string? key, CancellationToken token)
    {
        EnsureSameSession(session, token);
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        if (version is { } value) request.Headers.TryAddWithoutValidation("If-Match", value.ToString(CultureInfo.InvariantCulture));
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        using var response = await omni.SafeSendAsync(request, token);
        EnsureSameSession(session, token);
        if (!response.IsSuccessStatusCode)
        {
            string? code = null;
            try { code = (await response.Content.ReadFromJsonAsync<ApiError>(token))?.ErrorCode; }
            catch (JsonException) { }
            EnsureSameSession(session, token);
            throw Failure(response.StatusCode, code);
        }
        if (typeof(T) == typeof(JsonElement)) return default!; // This action has no payload the phone needs.
        try
        {
            var result = await response.Content.ReadFromJsonAsync<T>(Json, token);
            EnsureSameSession(session, token);
            return result ?? throw new JsonException("Expected a saved agent.");
        }
        catch (JsonException)
        { throw new MobileAgentSaveException("We couldn’t confirm the save. Check Agents before trying again."); }
    }

    private AiAgent Remember(AgentRow row, IEnumerable<string> channels, string? expectedId = null)
    {
        if (string.IsNullOrWhiteSpace(row.AgentId) || (expectedId is not null && row.AgentId != expectedId) ||
            string.IsNullOrWhiteSpace(row.Name) || row.Status is not ("draft" or "published") || row.IsLive is null)
            throw new MobileAgentSaveException("We couldn’t confirm the saved agent. Reopen Agents before trying again.");
        var keys = channels.ToArray();
        var presented = expectedId is not null ? Baseline(expectedId).Presented : ToAgent(row, keys);
        _remembered[row.AgentId] = new(row, ToAgent(row, keys), presented);
        return presented;
    }

    private SavedAgent Baseline(string id) => _remembered.TryGetValue(id, out var saved) ? saved
        : throw new MobileAgentSaveException("Reopen this agent before making changes.");
    private static int VersionOf(AgentRow row) => row.Version is > 0 and int version ? version
        : throw new MobileAgentSaveException("Reopen this agent to get the latest settings before making changes.");
    private static HashSet<string> Keys(AiAgent agent) => AgentStates.Channels(agent).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static string PathOf(string id) => $"api/v1/agents/{Uri.EscapeDataString(id)}";
    private static string AssignmentPath(Guid connection, string id) => $"api/v1/channels/{connection:D}/agents/{Uri.EscapeDataString(id)}";

    private static MobileAgentSaveException Failure(HttpStatusCode? status, string? code = null) => new(code switch
    {
        "NAME_TAKEN" => "An agent already has that name. Choose another name.",
        "USE_CASE_TAKEN" => "You already have an agent for that job. Choose another job.",
        "ORIENTATION_INCOMPLETE" => "Finish telling this agent its job before turning it on.",
        "CHANNEL_TAKEN" => "One of those channels can’t be assigned here. Check your connected channels.",
        "VERSION_CONFLICT" => "This agent changed since you opened it. Reopen it and try again.",
        _ => status switch
        {
            HttpStatusCode.Forbidden => "You don’t have permission to make this change.",
            HttpStatusCode.Unauthorized => "We couldn’t verify your sign-in for Agents. Sign out and back in if it keeps happening.",
            HttpStatusCode.Conflict => "This agent changed or the setting conflicts with another one. Reopen Agents and check.",
            HttpStatusCode.UnprocessableEntity => "One of the settings isn’t accepted. Check what you entered.",
            _ => "We couldn’t confirm the change. Check Agents before trying again.",
        },
    }, status);

    private sealed record SavedAgent(AgentRow Row, AiAgent Model, AiAgent Presented);
    private sealed record ApiError(string? ErrorCode);
    private sealed record Access(string? WorkspaceId, List<string>? Permissions, List<string>? Channels);
    private sealed record Connection(Guid Id, string? Channel);
    private sealed record ChannelPlan(List<Connection> Add, List<ChannelRow> Resume, List<ChannelRow> Remove);
}
