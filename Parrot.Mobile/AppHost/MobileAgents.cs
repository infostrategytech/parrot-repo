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
    Parrot.SharedComponents.Features.Channels.IChannelConnections connections, IWorkspaceCurrencyCode? currency = null)
{
    /// <summary>
    /// Inbox, showing just what an agent's link is about (designer, 30 November 2026: land on the exact thing, not the
    /// whole Inbox): its questions waiting for you, its conversations, or one customer's. Uses Inbox's own filters, so
    /// they show there and clear there.
    /// </summary>
    public async Task OpenInboxAsync(string? agentName = null, bool needsYou = false, string? customer = null)
    {
        try
        {
            var workspace = (await shell.ReadAsync()).WorkspaceId;
            if (workspace.Length > 0)
            {
                var queue = inbox.Queue(workspace);
                queue.NeedsYouOnly = needsYou;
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
    private Task? _loading;

    /// <summary>Agents can be reached here (false in real mode until the phone is connected to the agents API).</summary>
    public bool Available => store.Available;
    public bool Loaded { get; private set; }
    public bool Failed { get; private set; }
    public IReadOnlyList<AiAgent> All => _agents;
    public IAiOperationsFeed Activity => activity;
    public AgentReadiness Readiness => readiness;

    /// <summary>An agent turned on or off, or saved: screens draw again.</summary>
    public event Action? Changed;

    public AiAgent? Find(string? id) => _agents.FirstOrDefault(agent => agent.Id == id);

    /// <summary>Reads the agents once (again on request). Never throws: a failed read is <see cref="Failed"/>.</summary>
    public Task LoadAsync(bool again = false)
    {
        if (!again && (Loaded || _loading is not null)) return _loading ?? Task.CompletedTask;
        return _loading = ReadAsync();
    }

    private async Task ReadAsync()
    {
        try
        {
            _agents = await store.ListAsync();
            Failed = false;
            Loaded = true;
            await activity.RefreshAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Failed = true;
        }
        finally
        {
            _loading = null;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Turns it on or off. The screen changes at once (the switch has already moved under the thumb); if the store
    /// refuses, it changes back and this throws, so the screen can say so.
    /// </summary>
    public async Task SetLiveAsync(AiAgent agent, bool on)
    {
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
        await store.DeleteAsync(agent.Id);
        _agents = _agents.Where(other => other.Id != agent.Id).ToList();
        Changed?.Invoke();
    }

    /// <summary>Saves a setting as it changes; a failed save says so in a toast (the change stays on screen to try again).</summary>
    public async Task<bool> TrySaveAsync(AiAgent agent, Parrot.SharedComponents.Services.ToastService toasts)
    {
        try { await SaveAsync(agent); return true; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            toasts.ShowError($"We couldn't save that change to {agent.Name}. Try again.");
            return false;
        }
    }

    /// <summary>Saves a change made to the agent (its settings save themselves, as on the web).</summary>
    public async Task SaveAsync(AiAgent agent)
    {
        Changed?.Invoke();
        await store.SaveAsync(agent);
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
        AgentBriefDefaults.Apply(form, useCase, customJob, null, string.Empty, new AgentBrief());
        // A big order's amount in the workspace's own currency, as the web's create flow: another currency starts with no
        // amount rather than a naira one. Unknown (real mode until the phone reads the workspace): left as it is.
        if (currency?.Code is { Length: > 0 } code)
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
        _agents = [.. _agents, saved];
        _justCreated = saved.Id;
        Changed?.Invoke();
        return saved;
    }
}
