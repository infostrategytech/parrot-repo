using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The business's agents on the phone (designer, 29–30 November 2026): read and changed through the same agent store
/// and activity feed as the web (IAgentStore, IAiOperationsFeed, in the shared library), so connecting the agents API
/// changes no screen. Kept for the session; the Agents list and an agent's page share it, so a switch flipped on one
/// shows on the other.
/// </summary>
public sealed class MobileAgents(IAgentStore store, IAiOperationsFeed activity, AgentReadiness readiness,
    Parrot.SharedComponents.Features.Inbox.InboxSession inbox, IMobileShellData shell, Microsoft.AspNetCore.Components.NavigationManager nav,
    Parrot.SharedComponents.Features.Channels.IChannelConnections connections, IWorkspaceCurrencyCode? currency = null,
    IMobileOrientation? orientation = null)
{
    /// <summary>
    /// Inbox, showing just what an agent's link is about (designer, 30 November 2026: land on the exact thing, not the
    /// whole Inbox): its questions waiting for you, its conversations, or one customer's. Uses Inbox's own filters, so
    /// they show there and clear there.
    /// </summary>
    public async Task OpenInboxAsync(string? agentName = null, bool needsYou = false, string? customer = null, bool questionsOnly = false)
    {
        try
        {
            var workspace = (await shell.ReadAsync()).WorkspaceId;
            if (workspace.Length > 0)
            {
                var queue = inbox.Queue(workspace);
                queue.NeedsYouOnly = needsYou;
                queue.AgentQuestionsOnly = needsYou && questionsOnly;
                queue.UnreadOnly = false;
                queue.Channel = null;
                queue.Agent = agentName;
                queue.Search = customer ?? "";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { }
        nav.NavigateTo(MobileRoutes.Inbox);
    }

    private IReadOnlyList<AiAgent> _agents = [];
    private readonly AgentJobSummaries _jobSummaries = new();
    private Task? _loading;
    private object? _scope;
    private bool _loaded, _failed;
    private IMobileAgentManagement? Management => store as IMobileAgentManagement;
    public bool IsLive => Management is not null;
    public bool CanCreate => Available && (Management?.CanCreate ?? true);
    public bool CanEdit => Available && (Management?.CanEdit ?? true);
    public bool ChannelsLoaded => Management?.ChannelsLoaded ?? true;
    public bool CanDelete(AiAgent agent) => Management?.CanDelete(agent) ?? true;
    private bool InScope => Management is null || Equals(_scope, Management.WorkspaceSession);

    /// <summary>Agents can be reached here (false in real mode until the phone is connected to the agents API).</summary>
    public bool Available => store.Available;
    public bool Loaded => InScope && _loaded;
    public bool Failed => InScope && _failed;
    public IReadOnlyList<AiAgent> All => InScope ? _agents : [];
    public IAiOperationsFeed Activity => activity;
    public AgentReadiness Readiness => readiness;

    /// <summary>An agent turned on or off, or saved: screens draw again.</summary>
    public event Action? Changed;

    public AiAgent? Find(string? id) => All.FirstOrDefault(agent => agent.Id == id);

    /// <summary>Reads the agents once (again on request). Never throws: a failed read is <see cref="Failed"/>.</summary>
    public Task LoadAsync(bool again = false)
    {
        if (!Available) return Task.CompletedTask;
        if (!InScope)
        {
            _scope = Management?.WorkspaceSession;
            _loading = null;
            _agents = [];
            _loaded = _failed = false;
            _justCreated = null;
            _orientation.Clear();
        }
        if (_loading is { IsCompleted: false }) return _loading;
        if (!again && Loaded) return Task.CompletedTask;
        return _loading = ReadAsync(_scope);
    }

    private async Task ReadAsync(object? scope)
    {
        try
        {
            var agents = await store.ListAsync();
            if (!Current(scope)) return;
            _jobSummaries.Track(agents);
            _agents = agents;
            _failed = false;
            _loaded = true;
            RelayActivity();
            // Each live agent's day comes with the refresh, not a moment after the list draws.
            if (activity is ApiMobileAiOperationsFeed feed) feed.Want(agents.Where(agent => AgentStates.Of(agent) == AgentState.Live).Select(agent => agent.Id));
            await activity.RefreshAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (Current(scope)) { _failed = true; _loaded = false; }
        }
        finally
        {
            if (Current(scope)) Changed?.Invoke();
        }
    }

    /// <summary>
    /// Turns it on or off. The screen changes at once (the switch has already moved under the thumb); if the store
    /// refuses, it changes back and this throws, so the screen can say so.
    /// </summary>
    public async Task SetLiveAsync(AiAgent agent, bool on)
    {
        EnsureEditable(agent);
        if (IsLive)
        {
            var scope = _scope;
            try { await store.SetLiveAsync(agent.Id, on); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            { if (Current(scope)) await LoadAsync(again: true); throw; }
            if (!Current(scope)) throw new MobileAgentSaveException("The workspace changed.");
            agent.IsActive = on;
            if (on) agent.IsDraft = false;
            Changed?.Invoke();
            return;
        }
        var (wasActive, wasDraft) = (agent.IsActive, agent.IsDraft);
        agent.IsActive = on;
        if (on) agent.IsDraft = false;
        Changed?.Invoke();
        try { await store.SetLiveAsync(agent.Id, on); }
        catch
        {
            (agent.IsActive, agent.IsDraft) = (wasActive, wasDraft);
            Changed?.Invoke();
            throw;
        }
    }

    /// <summary>Deletes it for good; its conversations stay in Inbox. Throws if the store refuses.</summary>
    public async Task DeleteAsync(AiAgent agent)
    {
        EnsureEditable(agent);
        var scope = _scope;
        await store.DeleteAsync(agent.Id);
        if (!Current(scope)) throw new MobileAgentSaveException("The workspace changed.");
        _agents = _agents.Where(other => other.Id != agent.Id).ToList();
        Changed?.Invoke();
    }

    /// <summary>Saves a setting as it changes; a failed save says so in a toast (the change stays on screen to try again).</summary>
    public async Task<bool> TrySaveAsync(AiAgent agent, Parrot.SharedComponents.Services.ToastService toasts)
    {
        try { await SaveAsync(agent); return true; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            toasts.ShowError(ex is MobileAgentSaveException ? ex.Message : $"We couldn't save that change to {agent.Name}. Reopen the agent before trying again.");
            return false;
        }
    }

    /// <summary>Saves a change made to the agent (its settings save themselves, as on the web).</summary>
    public async Task SaveAsync(AiAgent agent)
    {
        EnsureEditable(agent);
        var scope = _scope;
        if (!IsLive) Changed?.Invoke();
        try { await store.SaveAsync(agent); }
        catch (Exception ex) when (IsLive && ex is (HttpRequestException or OperationCanceledException or System.Text.Json.JsonException))
        { if (Current(scope)) await LoadAsync(again: true); throw; }
        if (!Current(scope)) throw new MobileAgentSaveException("The workspace changed.");
        _jobSummaries.SetAsideIfJobChanged(agent);
        if (IsLive) Changed?.Invoke();
    }

    // ── Knowing its job ───────────────────────────────────────────────────────────────────────────────────────
    // On the real app the AI service teaches it (orientation) and says when it knows enough: that stands in for a
    // saved job description, as on the web (designer, 6 December 2026). Read once per agent as screens ask, again
    // after a conversation; not known yet, the saved job description decides.
    private readonly Dictionary<string, MobileOrientationProgress?> _orientation = new(StringComparer.Ordinal);

    // What the AI service last said about each agent's job conversation, kept on the phone between launches, so after a
    // cold start the screens show the right step at once (Continue, Turn on, "Shall we carry on?") and refresh it
    // quietly, instead of showing Start first (designer, 8 December 2026). Only how far it got; no words of it.
    private sealed record Kept(int Percent, int ReviewedCount, bool CanActivate);
    private const string KeptKey = "yara.agent-orientation";
    private static Dictionary<string, Kept>? _kept;
    private static Dictionary<string, Kept> KeptAll
    {
        get
        {
            if (_kept is not null) return _kept;
            try { _kept = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Kept>>(Preferences.Default.Get(KeptKey, "{}")) ?? []; }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException) { _kept = []; }
            return _kept;
        }
    }
    private static void Keep(string agentId, MobileOrientationProgress progress)
    {
        KeptAll[agentId] = new Kept(progress.Percent, progress.ReviewedCount, progress.CanActivate);
        try { Preferences.Default.Set(KeptKey, System.Text.Json.JsonSerializer.Serialize(KeptAll)); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
    }
    // Known now, or as last known on this phone (read again meanwhile).
    private MobileOrientationProgress? Known(string agentId)
    {
        if (_orientation.TryGetValue(agentId, out var progress)) return progress;
        _ = ReadOrientationAsync(agentId);
        return KeptAll.TryGetValue(agentId, out var kept) ? new MobileOrientationProgress(kept.Percent, kept.CanActivate, 0, kept.ReviewedCount, CanActivate: kept.CanActivate) : null;
    }
    private readonly HashSet<string> _orientationLoading = new(StringComparer.Ordinal);
    private IMobileOrientation? Orientation => orientation is { Available: true } live && IsLive ? live : null;

    /// <summary>Its job is taught through the AI service's conversation (the real app), not a saved job description.</summary>
    public bool TaughtByAi => Orientation is not null;

    /// <summary>Knows its job: the AI service says it can be turned on, or (the demo) its job description is saved.</summary>
    public bool Told(AiAgent agent)
    {
        if (Orientation is null) return AgentStates.Told(agent);
        return Known(agent.Id)?.CanActivate ?? AgentStates.Told(agent);
    }

    /// <summary>Something's been said to it already (its conversation picks up where it left off).</summary>
    public bool Started(AiAgent agent) =>
        Orientation is not null ? Known(agent.Id) is { } progress && (progress.Percent > 0 || progress.ReviewedCount > 0)
        : Drafts.ProgressOf(agent.Id) is not null;

    /// <summary>Why it can't be turned on yet, in the owner's words, or null when it can (AgentStates.WhyNotOn, with <see cref="Told"/>).</summary>
    public string? WhyNotOn(AiAgent agent) =>
        !Told(agent) ? $"Tell {agent.Name} its job first."
        : agent.ChannelCount == 0 ? $"Choose where {agent.Name} answers first."
        : null;

    /// <summary>
    /// Reads again what the AI service knows about it (after its conversation), keeping what was known meanwhile: its
    /// page said Start and then jumped to Continue while the old answer was thrown away (designer, 8 December 2026).
    /// </summary>
    public void RefreshOrientation(string agentId) => _ = ReadOrientationAsync(agentId);

    private async Task ReadOrientationAsync(string agentId)
    {
        if (Orientation is not { } live || !_orientationLoading.Add(agentId)) return;
        object? scope = _scope;
        try
        {
            var progress = await live.ProgressAsync(agentId, CancellationToken.None);
            _orientation[agentId] = progress;
            Keep(agentId, progress);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or IOException)
        {
            // Not read: what was known stays; with nothing known, nothing is held back here (the service still refuses
            // if it isn't ready, and says why).
            if (!_orientation.ContainsKey(agentId)) _orientation[agentId] = null;
        }
        finally { _orientationLoading.Remove(agentId); }
        if (Current(scope)) Changed?.Invoke();
    }

    // A figure the activity feed loads later (an agent's day, asked for as a screen draws) draws the screens again.
    private bool _relaying;
    private void RelayActivity()
    {
        if (_relaying) return;
        _relaying = true;
        activity.Changed += () => Changed?.Invoke();
    }

    private bool Current(object? scope) => InScope && Equals(scope, _scope);
    private void EnsureEditable(AiAgent agent)
    {
        if (IsLive && (!CanEdit || !ReferenceEquals(Find(agent.Id), agent)))
            throw new MobileAgentSaveException("Reopen this agent in the current workspace before making changes.");
    }

    /// <summary>
    /// Telling an agent its job, left halfway: kept per agent, so coming back picks up at the next topic, and its
    /// page and the list say so (the web's, for the app session: the API has nowhere to keep it yet, agents-backend-requests 31).
    /// </summary>
    public JobConversationDrafts Drafts { get; } = new();

    private string? _justCreated;

    /// <summary>True once, on the page of the agent just created: it says so, and points at what's next.</summary>
    public bool TakeJustCreated(string id)
    {
        if (_justCreated != id) return false;
        _justCreated = null;
        return true;
    }

    // Where channels are listed everywhere else: WhatsApp, Instagram, TikTok, Facebook, X.
    private static readonly string[] ChannelOrder = ["whatsapp", "instagram", "tiktok", "facebook", "x"];

    /// <summary>
    /// Where a new agent can answer: the channels the business has connected, and any an agent already answers on (it
    /// couldn't without one). In the order channels are listed everywhere else. Empty: connect a channel first.
    /// </summary>
    public async Task<IReadOnlyList<string>> ChannelsAsync() => [.. (await ChannelChoicesAsync()).Select(choice => choice.Key)];

    /// <summary>
    /// The same channels with their names and, where the connection says, the account (the number, handle or Page), as
    /// the web's "Where should it answer?" lists them. An account isn't known for a channel only an agent's settings name.
    /// </summary>
    public async Task<IReadOnlyList<AgentChannelChoice>> ChannelChoicesAsync()
    {
        var accounts = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (connections.Available)
        {
            try
            {
                foreach (var channel in await connections.ListAsync())
                    if (channel.Status == Parrot.Web.Features.Dashboard.Channels.Models.ChannelStatus.Connected)
                        accounts[channel.Id.ToString().ToLowerInvariant()] = string.IsNullOrWhiteSpace(channel.AccountName) ? null : channel.AccountName.Trim();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { }
        }
        foreach (var channel in _agents.SelectMany(agent => agent.Channels).Where(channel => channel.IsEnabled)) accounts.TryAdd(channel.Key.ToLowerInvariant(), null);
        return [.. accounts.OrderBy(pair => Array.IndexOf(ChannelOrder, pair.Key) is var index and >= 0 ? index : int.MaxValue)
            .Select(pair => new AgentChannelChoice(pair.Key, Parrot.SharedComponents.DesignSystem.ChannelStack.NameOf(pair.Key), pair.Value))];
    }

    /// <summary>
    /// Creates it as a draft (as on the web): its job's sensible settings, not told its job yet, never turned on. Every
    /// channel it could answer on is listed on it, the chosen ones on. Throws if the store refuses.
    /// </summary>
    public async Task<AiAgent> CreateAsync(AgentForm form, AgentUseCase useCase, string customJob, IReadOnlyList<string> channels)
    {
        if (IsLive && (!CanCreate || !InScope)) throw new MobileAgentSaveException("You don’t have permission to create an agent in this workspace.");
        var scope = _scope;
        AgentBriefDefaults.Apply(form, useCase, customJob, null, string.Empty, new AgentBrief());
        // A big order's amount in the workspace's own currency, as the web's create flow: another currency starts with no
        // amount rather than a naira one. Unknown (real mode until the phone reads the workspace): left as it is.
        if (!IsLive && currency?.Code is { Length: > 0 } code)
        {
            form.Settings.BigOrderCurrency = code;
            if (code != "NGN") form.Settings.BigOrderNaira = 0;
        }
        var agent = form.ToAgent(live: false);
        agent.Channels = [.. channels.Select(key => new AgentChannel
        {
            Key = key,
            Name = Parrot.SharedComponents.DesignSystem.ChannelStack.NameOf(key),
            Description = "Allow this agent to respond to conversations from this channel.",
            IsEnabled = form.Channels.Contains(key),
        })];
        var saved = await store.CreateAsync(agent);
        if (!Current(scope)) throw new MobileAgentSaveException("The workspace changed.");
        _agents = [.. _agents, saved];
        _justCreated = saved.Id;
        Changed?.Invoke();
        return saved;
    }
}
