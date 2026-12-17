using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features;
using Parrot.SharedComponents.Features.Channels;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;
using Parrot.SharedComponents.Services;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.Channels.Models;

namespace Parrot.Mobile.Components.Features.Overview;

/// <summary>
/// The Overview, "to-do first" (designer, 2 December 2026: direction A, with C's money at a glance and C's first-day
/// preview). An owner opening the app asks, in order: does anything need me; am I making money today; what do I have
/// to do today; is my AI doing well, and is anything broken. What needs you leads, each with how long it has waited and
/// the one thing to do; today follows (money first, louder; the next task; the AI's day). Until the AI answers, the
/// setup steps lead instead. Read from the same Inbox, Tasks, agents and channels as their own tabs; money only where
/// the API reports it.
/// </summary>
public partial class OverviewHome
{
    [Inject] protected IMobileShellData Shell { get; set; } = default!;
    [Inject] protected IInboxData Inbox { get; set; } = default!;
    [Inject] protected IInboxTaskWork TaskWork { get; set; } = default!;
    [Inject] protected ITaskBoard Board { get; set; } = default!;
    [Inject] protected IChannelConnections Connections { get; set; } = default!;
    [Inject] protected IOverviewMoneySource MoneySource { get; set; } = default!;
    [Inject] protected MobileAgents Agents { get; set; } = default!;
    [Inject] protected InboxSession Session { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected IMobileHaptics Haptics { get; set; } = default!;
    [Inject] protected IYaraWebsite Website { get; set; } = default!;
    [Inject] protected ToastService Toasts { get; set; } = default!;
    [Inject] protected MobileHostState Host { get; set; } = default!;

    /// <summary>Enough of the conversation list to find what's waiting, without reading a large inbox whole.</summary>
    protected const int Pages = 5;

    protected readonly CancellationTokenSource _life = new();
    protected string _workspace = "", _viewer = "", _business = "", _person = "";
    protected bool _loaded, _loading, _disposed, _moneyOpen;
    protected string? _error;
    protected List<InboxQueueItem> _chats = [];
    protected InboxWorkSnapshot _work = InboxWorkSnapshot.Empty;
    protected IReadOnlyList<TaskBoardItem> _tasks = [];
    protected IReadOnlyList<BusinessChannel> _channels = [];
    protected OverviewMoney? _money;

    // ── Where the workspace is ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Customers can write: a connected channel, or conversations already here.</summary>
    /// <summary>A connection whose status can't be read still counts: never ask a business with a channel to connect one.</summary>
    protected bool HasChannel => _channels.Any(channel => channel.Status is ChannelStatus.Connected or ChannelStatus.StatusUnavailable) || _chats.Count > 0;
    protected IReadOnlyList<AiAgent> AllAgents => Agents.Available && Agents.Loaded ? Agents.All : [];
    protected IReadOnlyList<AiAgent> LiveAgents => AllAgents.Where(agent => AgentStates.Of(agent) == AgentState.Live).ToList();

    /// <summary>Demo builds only: shows a stage the demo data isn't in (the first day), to check it.</summary>
    [Parameter] public OverviewStage? StageOverride { get; set; }

    protected OverviewStage Stage => StageOverride ?? (
        !HasChannel ? OverviewStage.New
        // Where agents can't be read here yet (the real app today), a business with customers is treated as answering.
        : !Agents.Available ? OverviewStage.Live
        // While the agents are still being read (or couldn't be), a business with customers is treated as answering:
        // the usual case, and what needs you shows without waiting for them.
        : !Agents.Loaded ? OverviewStage.Live
        : AllAgents.Count == 0 ? OverviewStage.Connected
        : LiveAgents.Count == 0 ? OverviewStage.AgentReady
        : OverviewStage.Live);

    protected bool SettingUp => Stage is OverviewStage.New or OverviewStage.Connected or OverviewStage.AgentReady;

    protected IReadOnlyList<OverviewStep> Steps
    {
        get
        {
            var stage = Stage;
            var channel = stage != OverviewStage.New;
            var agent = stage is not (OverviewStage.New or OverviewStage.Connected);
            var name = AllAgents.FirstOrDefault()?.Name ?? "it";
            return
            [
                new("Connect where customers message you", "WhatsApp, Instagram or Facebook. Their messages come into yára.", "Connect a channel", channel, !channel),
                new("Create your first agent", "It answers customers for you, from what your business tells it.", "Create agent", agent, channel && !agent),
                new("Test it, then turn it on", $"See how {name} replies before any customer does.", $"Get {name} ready", false, agent),
            ];
        }
    }

    // ── What needs you ─────────────────────────────────────────────────────────────────────────────────────

    protected sealed record Need(NeedKind Kind, string Title, string Detail, DateTimeOffset Since, string Action, string? Channel, Func<Task> Open)
    {
        /// <summary>The conversation it's about, the customer's name and the agent asking, where there is one.</summary>
        public InboxConversationKey? Chat { get; init; }
        public string? Customer { get; init; }
        public string? AgentName { get; init; }
        /// <summary>The asking agent's face as the conversation carries it: there at once, before the agents are read.</summary>
        public InboxAuthorIdentity? AgentIdentity { get; init; }
    }

    /// <summary>
    /// Most urgent first: a customer waiting for a person, then what the AI needs from you (a customer is held up by
    /// both), then late tasks; within each, the longest wait first. Before the AI answers, every unread customer is
    /// yours to answer.
    /// </summary>
    protected IReadOnlyList<Need> Needs
    {
        get
        {
            var needs = new List<Need>();
            var aiOn = Stage == OverviewStage.Live;
            foreach (var chat in _chats)
            {
                var current = chat;
                if (current.AgentHint?.State is InboxAgentQueueState.NeedsAnswer or InboxAgentQueueState.NeedsApproval)
                {
                    var answer = current.AgentHint.State == InboxAgentQueueState.NeedsAnswer;
                    needs.Add(new(answer ? NeedKind.Question : NeedKind.Approval,
                        $"{current.AgentHint.AgentName} {(answer ? "needs your answer" : "needs your approval")}",
                        $"About {current.Name}: {Quote(current.Preview)}", current.UpdatedAt, answer ? "Answer" : "Review", current.Channel,
                        () => OpenChat(current, needsYou: true)) { Chat = current.Key, Customer = current.Name, AgentName = current.AgentHint.AgentName, AgentIdentity = current.AgentHint.Agent });
                }
                else if (_work.Needs(_viewer, current.Key))
                {
                    needs.Add(new(NeedKind.Handover, $"{current.Name} is waiting for you", Quote(current.Preview), current.UpdatedAt, "Reply", current.Channel,
                        () => OpenChat(current, needsYou: true)) { Chat = current.Key, Customer = current.Name });
                }
                else if (!aiOn && current.IsUnread)
                {
                    needs.Add(new(NeedKind.Unanswered, $"{current.Name} is waiting for a reply", Quote(current.Preview), current.UpdatedAt, "Reply", current.Channel,
                        () => OpenChat(current, needsYou: false)) { Chat = current.Key, Customer = current.Name });
                }
            }
            var now = DateTimeOffset.Now;
            foreach (var item in _tasks.Where(item => InboxWorkRules.NeedsAction(item.Task) && Due(item.Task) is { } due && due < now))
            {
                var task = item.Task;
                needs.Add(new(NeedKind.LateTask, $"Late: {task.Title}", item.Customer is { } customer ? $"For {customer.Name} · was due {DueWords(task)}" : $"Was due {DueWords(task)}",
                    Due(task)!.Value, "Open", null, () => { Nav.NavigateTo(MobileRoutes.TaskPage(task.Id)); return Task.CompletedTask; }));
            }
            return [.. needs.OrderBy(need => Rank(need.Kind)).ThenBy(need => need.Since)];
        }
    }

    protected static int Rank(NeedKind kind) => kind switch
    {
        NeedKind.Handover or NeedKind.Unanswered => 0,
        NeedKind.Question or NeedKind.Approval => 1,
        _ => 2,
    };

    // ── Today ──────────────────────────────────────────────────────────────────────────────────────────────

    protected IReadOnlyList<TaskBoardItem> DueToday => _tasks
        .Where(item => item.Task.DueDate == DateOnly.FromDateTime(DateTime.Today) && item.Task.Status != "Cancelled")
        .OrderBy(item => item.Task.DueTime ?? TimeOnly.MaxValue).ToList();
    protected TaskBoardItem? NextToday => DueToday.FirstOrDefault(item => InboxWorkRules.NeedsAction(item.Task) && (Due(item.Task) is not { } due || due >= DateTimeOffset.Now));
    protected int LeftToday => DueToday.Count(item => InboxWorkRules.NeedsAction(item.Task));
    protected int OpenTasks => _tasks.Count(item => InboxWorkRules.NeedsAction(item.Task));

    protected string PlanLabel => NextToday is { } next ? (next.Task.DueTime is { } time ? $"{Clock(time)} · {next.Task.Title}" : next.Task.Title)
        : DueToday.Count > 0 ? "Today's tasks are done" : "Nothing due today";
    protected string PlanDetail => DueToday.Count > 0 ? (LeftToday == 0 ? "Well done" : LeftToday == 1 ? "1 left today" : $"{LeftToday} left today")
        : OpenTasks == 0 ? "Deliveries and bookings show here" : OpenTasks == 1 ? "1 open task" : $"{OpenTasks} open tasks";

    /// <summary>The AI's day, across the agents that are on: "Kora" when one, "Your agents" when several.</summary>
    // The workspace's day, each reply counted once (agents sharing a number answer in the same reply).
    protected AgentToday AiToday => Agents.Activity.WorkspaceToday();
    protected string AiName => LiveAgents.Count == 1 ? LiveAgents[0].Name : "Your agents";

    protected BusinessChannel? Broken => _channels.FirstOrDefault(channel => channel.Status == ChannelStatus.NeedsAttention);

    // ── Words ──────────────────────────────────────────────────────────────────────────────────────────────

    // The person, not the business (designer, 8 December 2026): their first name, or their email until they've given one.
    protected string Greeting => $"{(DateTime.Now.Hour < 12 ? "Good morning" : DateTime.Now.Hour < 17 ? "Good afternoon" : "Good evening")}{(Addressed.Length > 0 ? $", {Addressed}" : "")}";
    protected string Addressed => _person.Contains('@') ? _person.Trim() : _person.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    protected string StatusLine
    {
        get
        {
            var needs = Needs.Count;
            return Stage switch
            {
                OverviewStage.New => "Three steps and your agents answer customers for you.",
                OverviewStage.Connected => "Customers can message you. Two steps until your agents answer them.",
                OverviewStage.AgentReady => AllAgents.FirstOrDefault()?.Name is { } almost ? $"{almost} is almost ready to answer your customers." : "Your agents are almost ready to answer your customers.",
                _ when Broken is not null => "Something needs fixing before your agents can reply everywhere.",
                _ when needs > 0 => $"{Things(needs)} {(needs == 1 ? "needs" : "need")} you.{(LiveAgents.Count > 0 ? $" {AiName} {(LiveAgents.Count == 1 ? "is" : "are")} handling the rest." : "")}",
                _ => LiveAgents.Count > 0 ? $"All caught up. {AiName} {(LiveAgents.Count == 1 ? "is" : "are")} handling replies." : "All caught up.",
            };
        }
    }

    protected static string Quote(string text) => string.IsNullOrWhiteSpace(text) ? "New message" : $"“{text.Trim()}”";
    protected static string Things(int count) => count == 1 ? "1 thing" : $"{count} things";
    protected static string Orders(int count) => count == 1 ? "1 order" : $"{count} orders";
    protected static string Links(int count) => count == 1 ? "1 link" : $"{count} links";
    protected static string Naira(decimal amount) => CurrencyAmount.Format(amount, "NGN");
    protected static string Clock(TimeOnly time) => time.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    protected static string Waited(DateTimeOffset since)
    {
        var minutes = (int)Math.Max(0, (DateTimeOffset.Now - since).TotalMinutes);
        return minutes switch { < 1 => "just now", < 60 => $"{minutes} min", < 1440 => $"{minutes / 60} hr", _ => $"{minutes / 1440} d" };
    }

    protected static DateTimeOffset? Due(InboxCustomerTask task) =>
        task.DueDate is { } date ? new DateTimeOffset(date.ToDateTime(task.DueTime ?? new TimeOnly(23, 59)), DateTimeOffset.Now.Offset) : null;

    protected static string DueWords(InboxCustomerTask task) =>
        task.DueDate == DateOnly.FromDateTime(DateTime.Today) ? (task.DueTime is { } time ? $"at {Clock(time)}" : "today")
        : task.DueDate == DateOnly.FromDateTime(DateTime.Today.AddDays(-1)) ? "yesterday"
        : task.DueDate?.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    protected static IconName NeedIcon(NeedKind kind) => kind switch
    {
        NeedKind.Handover => IconName.RiUserSharedFill,
        NeedKind.Question or NeedKind.Approval => IconName.RiQuestionAnswerFill,
        NeedKind.LateTask => IconName.RiTimerFlashFill,
        _ => IconName.RiChat3Fill,
    };

    // Violet for a person passed to you (the web's handover colour), amber for what the AI asks and what's late, brand
    // for a customer you're answering yourself.
    protected static string NeedTone(NeedKind kind) => kind switch
    {
        NeedKind.Handover => "is-violet",
        NeedKind.Question or NeedKind.Approval or NeedKind.LateTask => "is-amber",
        _ => "is-brand",
    };

    // ── Going where it's done ──────────────────────────────────────────────────────────────────────────────

    protected Task OpenChat(InboxQueueItem chat, bool needsYou)
    {
        Haptics.Play(MobileHaptic.Tick);
        Nav.NavigateTo(MobileRoutes.Thread(chat.Key.ConnectionId, chat.Key.Sender));
        return Task.CompletedTask;
    }

    protected void OpenNeedsYou()
    {
        if (_workspace.Length > 0)
        {
            var queue = Session.Queue(_workspace);
            queue.NeedsYouOnly = Stage == OverviewStage.Live; queue.UnreadOnly = false; queue.Agent = null; queue.Channel = null; queue.Search = "";
        }
        Nav.NavigateTo(MobileRoutes.Inbox);
    }

    protected void OpenAi()
    {
        if (LiveAgents.Count == 1) Nav.NavigateTo(MobileRoutes.AgentPage(LiveAgents[0].Id));
        else Nav.NavigateTo(MobileRoutes.Agents);
    }

    protected void DoStep()
    {
        Haptics.Play(MobileHaptic.Tick);
        Nav.NavigateTo(Stage switch
        {
            OverviewStage.New => MobileRoutes.Channels,
            OverviewStage.Connected => MobileRoutes.AgentCreate,
            _ => AllAgents.FirstOrDefault(agent => AgentStates.Of(agent) == AgentState.Draft) is { } draft ? MobileRoutes.AgentPage(draft.Id) : MobileRoutes.Agents,
        });
    }

    // The money tile opens the Wallet (designer, 9 December 2026): today's payments and the links waiting are there,
    // with the rest of the money, so they're said in one place.
    protected void OpenMoney()
    {
        Haptics.Play(MobileHaptic.Tick);
        Nav.NavigateTo(MobileRoutes.Wallet);
    }

    protected async Task OpenPaymentChatAsync(OverviewPayment payment)
    {
        _moneyOpen = false;
        await Agents.OpenInboxAsync(customer: payment.Customer);
    }

    protected async Task SetUpPaymentsAsync()
    {
        try { if (!await Website.OpenAsync(YaraWebsite.Tools, _life.Token)) Toasts.ShowError("Couldn’t open yarahq.com. Try again."); }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or Microsoft.JSInterop.JSException)
        { Toasts.ShowError("Couldn’t open yarahq.com. Try again."); }
    }

    // ── Reading ────────────────────────────────────────────────────────────────────────────────────────────

    protected override async Task OnInitializedAsync()
    {
        Host.BackRequested += BackRequested;
        TaskWork.Changed += Changed;
        Board.Changed += Changed;
        Agents.Changed += Redraw;
        await ReadAsync();
    }

    protected void Changed(string workspace)
    {
        if (!_disposed && workspace == _workspace) _ = InvokeAsync(async () => { await ReadAsync(); StateHasChanged(); });
    }

    protected void Redraw() => _ = InvokeAsync(StateHasChanged);

    // The last read, per workspace and person, for this run of the app: coming back to the Overview shows it at once
    // while a fresh read runs (designer, 8 December 2026: "fix the load time").
    protected sealed record OverviewSnapshot(List<InboxQueueItem> Chats, InboxWorkSnapshot Work, IReadOnlyList<TaskBoardItem> Tasks,
        IReadOnlyList<BusinessChannel> Channels, OverviewMoney? Money);
    private static (string Key, OverviewSnapshot Snapshot)? _remembered;

    // A page that can't be read says so, with Try again; one that can't be refreshed keeps what's showing. Every part
    // reads side by side, so the page waits for the slowest one, not the sum. Money and channels failing never hide
    // what needs you.
    protected async Task ReadAsync()
    {
        if (_loading || _disposed) return;
        _loading = true;
        var token = _life.Token;
        try
        {
            // Only the workspace and the person's id are needed to read: the phone has them at once. The name for the
            // greeting comes on its own (the full read also fetches the workspaces and the Inbox badge).
            if (_workspace.Length == 0)
            {
                var identity = await Shell.ReadWorkspaceIdentityAsync(token);
                _workspace = identity.WorkspaceId; _viewer = identity.UserId;
                if (_lastPerson is { } known && known.Viewer == _viewer) _person = known.Name;
                if (_workspace.Length == 0) await ReadPersonAsync(token);
                else _ = ReadPersonAsync(token);
            }
            var key = $"{_workspace}:{_viewer}";
            if (!_loaded && _remembered is { } remembered && remembered.Key == key)
            {
                Show(remembered.Snapshot);
                StateHasChanged();
            }
            var chatsRead = ReadChatsAsync(token);
            var workRead = TaskWork.Available ? TaskWork.ReadWorkAsync(_workspace, token) : Task.FromResult(InboxWorkSnapshot.Empty);
            var tasksRead = Optional(() => Board.Available ? Board.ListAsync(_workspace, token) : Task.FromResult<IReadOnlyList<TaskBoardItem>>([]), (IReadOnlyList<TaskBoardItem>)[]);
            // Every channel's status, in the real app too (designer, 13 December 2026: B for every stage): a broken one shows
            // the red notice, and a business with none sees the first step. Connecting itself is still on the web.
            var channelsRead = Optional(() => Connections.Available ? Connections.ListAsync(token) : Task.FromResult<IReadOnlyList<BusinessChannel>>([]), (IReadOnlyList<BusinessChannel>)[]);
            var moneyRead = Optional(() => MoneySource.Available ? MoneySource.TodayAsync(_workspace, token) : Task.FromResult<OverviewMoney?>(null), null);
            // The agents (with each one's day) are the slowest read: the page doesn't wait for them; they redraw it when
            // they come (Agents.Changed).
            _ = LoadAgentsAsync();
            await Task.WhenAll(chatsRead, workRead, tasksRead, channelsRead, moneyRead);
            if (_disposed) return;
            var snapshot = new OverviewSnapshot(await chatsRead, await workRead, await tasksRead, await channelsRead, await moneyRead);
            _remembered = (key, snapshot);
            Show(snapshot);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (!_disposed && !_loaded) _error = "Your overview couldn’t be loaded. Check your connection and try again.";
        }
        finally { _loading = false; }
    }

    // The name for the greeting, kept for the session per person so coming back has it at once.
    private static (string Viewer, string Name)? _lastPerson;
    private async Task ReadPersonAsync(CancellationToken token)
    {
        try
        {
            var context = await Shell.ReadAsync(token);
            if (_workspace.Length == 0) { _workspace = context.WorkspaceId; _viewer = context.UserId; }
            _business = context.WorkspaceName;
            _lastPerson = (context.UserId, context.UserName);
            if (_person == context.UserName || _disposed) return;
            _person = context.UserName;
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or HttpRequestException or NotSupportedException) { }
    }

    /// <summary>The agents are still being read (the first visit of a run of the app): their tile keeps its place.</summary>
    protected bool AgentsReading { get; private set; }
    private async Task LoadAgentsAsync()
    {
        if (!Agents.Available || Agents.Loaded) return;
        AgentsReading = true;
        try { await Agents.LoadAsync(); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or OperationCanceledException) { }
        finally
        {
            AgentsReading = false;
            if (!_disposed) await InvokeAsync(StateHasChanged);
        }
    }

    private void Show(OverviewSnapshot snapshot)
    {
        _chats = snapshot.Chats; _work = snapshot.Work; _tasks = snapshot.Tasks; _channels = snapshot.Channels; _money = snapshot.Money;
        _error = null; _loaded = true;
    }

    // The first page, then the rest side by side: the page size is what the first page held. Only the first page is
    // needed to show the Overview: a later one that can't be read ends the list there, so the most recent conversations
    // still show.
    private async Task<List<InboxQueueItem>> ReadChatsAsync(CancellationToken token)
    {
        var first = await Inbox.ListAsync(_workspace, 0, token);
        var chats = new List<InboxQueueItem>(first.Items);
        if (first.NextSkip is not { } size || size <= 0) return chats;
        var rest = await Task.WhenAll(Enumerable.Range(1, Pages - 1).Select(page => LaterPageAsync(size * page, token)));
        foreach (var page in rest)
        {
            if (page is null) break;
            chats.AddRange(page.Items);
            if (page.NextSkip is null) break;
        }
        return [.. chats.DistinctBy(chat => chat.Key)];
    }

    private async Task<InboxQueuePage?> LaterPageAsync(int skip, CancellationToken token)
    {
        try { return await Inbox.ListAsync(_workspace, skip, token); }
        catch (HttpRequestException) { return null; }
    }

    protected static async Task<T> Optional<T>(Func<Task<T>> read, T fallback)
    {
        try { return await read(); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { return fallback; }
    }

    protected bool BackRequested()
    {
        if (!_moneyOpen) return false;
        _ = InvokeAsync(() => { _moneyOpen = false; StateHasChanged(); });
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Host.BackRequested -= BackRequested;
        TaskWork.Changed -= Changed;
        Board.Changed -= Changed;
        Agents.Changed -= Redraw;
        _life.Cancel(); _life.Dispose();
    }
}
