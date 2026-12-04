using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.Components.Features.Overview;

public partial class OverviewPage
{
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private IInboxData Inbox { get; set; } = default!;
    [Inject] private IInboxTaskWork TaskWork { get; set; } = default!;
    [Inject] private InboxSession Session { get; set; } = default!;
    [Inject] private IYaraWebsite Website { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    /// <summary>Enough of the conversation list to know what's waiting and who answers where, without reading a large
    /// inbox whole.</summary>
    private const int Pages = 5;

    private readonly CancellationTokenSource _life = new();
    private string _workspace = "", _viewer = "", _workspaceName = "";
    private bool _loaded, _loading, _disposed;
    private string? _error;
    private List<InboxQueueItem> _items = [];
    private InboxWorkSnapshot _work = InboxWorkSnapshot.Empty;

    // ── The one thing next (the web's LiveLead) ─────────────────────────────────────────────────────────────

    private enum LeadKind { Questions, Waiting, Inbox }

    /// <summary>The agents' questions and approvals first (they hold a customer up), then chats passed to you, else the
    /// Inbox the agents are looking after.</summary>
    private LeadKind Lead => _items.Any(AgentWaits) ? LeadKind.Questions
        : _items.Any(item => _work.Needs(_viewer, item.Key)) ? LeadKind.Waiting
        : LeadKind.Inbox;

    private static bool AgentWaits(InboxQueueItem item) =>
        item.AgentHint?.State is InboxAgentQueueState.NeedsAnswer or InboxAgentQueueState.NeedsApproval;

    /// <summary>The face on the card: the agent waiting on you, as it looks in the chat.</summary>
    private InboxAuthorIdentity? WaitingAgent => _items.Where(AgentWaits).Select(item => item.AgentHint!.Agent).FirstOrDefault(agent => agent is not null);

    private string LeadTitle => Lead switch
    {
        LeadKind.Questions => "Your AI has questions for you",
        LeadKind.Waiting => "Customers are waiting for you",
        _ => "Your Inbox",
    };
    private string LeadText => Lead switch
    {
        LeadKind.Questions => "Some things your agents couldn’t answer, or need you to check.",
        LeadKind.Waiting => "Your AI passed some conversations to you. Reply in the Inbox.",
        _ => $"See the conversations {Replier} replied to, and step in whenever you like.",
    };
    private string LeadButton => Lead == LeadKind.Questions ? "See what’s waiting" : "Open Inbox";
    private void LeadAction() { if (Lead == LeadKind.Inbox) OpenInbox(); else OpenNeedsYou(); }

    /// <summary>"Kora" when one agent answers everywhere, else "your AI", as the web's card says it.</summary>
    private string Replier => _items.Select(item => item.AgentHint).OfType<InboxAgentQueueHint>()
        .SelectMany(hint => hint.Shared ? hint.Agents.Select(agent => agent.Name) : [hint.AgentName]).Distinct().ToList() is [var only] ? only : "your AI";

    // ── Your channels: who answers where ────────────────────────────────────────────────────────────────────

    private sealed record ChannelSummary(string Id, string Name, IReadOnlyList<InboxAuthorIdentity> Faces, string Line, bool Paused);

    /// <summary>The channels customers write on, in the web's order, each with who answers there: one agent, agents who
    /// share it ("Nia and 2 others"), or no agent yet (the web's words). From the conversations themselves, so a channel
    /// shows once a customer has written on it.</summary>
    private List<ChannelSummary> Channels => _items.Where(item => item.Channel is not null).GroupBy(item => item.Channel!)
        .OrderBy(group => Array.IndexOf(ChannelOrder, group.Key) is var at && at < 0 ? int.MaxValue : at)
        .Select(group => Summarise(group.Key, group.ToList())).ToList();

    private static ChannelSummary Summarise(string channel, List<InboxQueueItem> chats)
    {
        var hints = chats.Select(item => item.AgentHint).OfType<InboxAgentQueueHint>().Where(hint => hint.State != InboxAgentQueueState.Unknown).ToList();
        if (hints.Count == 0) return new(channel, ChannelName(channel), [], "No agent answers here yet", false);
        // The channel's agents: those sharing it, or its one agent.
        var lead = hints.FirstOrDefault(hint => hint.Shared) ?? hints[0];
        var faces = lead.Shared ? lead.Agents : lead.Agent is { } face ? [face] : [];
        var paused = hints.All(hint => hint.State == InboxAgentQueueState.Paused);
        var several = lead.Shared;
        var line = paused ? $"{lead.Who} {(several ? "are" : "is")} paused here"
            : $"{lead.Who} {(several ? "answer" : "answers")} here";
        return new(channel, ChannelName(channel), faces, line, paused);
    }

    private static readonly string[] ChannelOrder = ["whatsapp", "instagram", "facebook", "tiktok"];
    private static string ChannelName(string channel) => channel switch
    {
        "whatsapp" => "WhatsApp", "instagram" => "Instagram", "facebook" => "Messenger", "tiktok" => "TikTok", _ => channel
    };

    // ── Going where it's done ───────────────────────────────────────────────────────────────────────────────

    private void OpenInbox() => Go(queue => { queue.NeedsYouOnly = false; queue.UnreadOnly = false; });
    private void OpenNeedsYou() => Go(queue => { queue.NeedsYouOnly = true; queue.UnreadOnly = false; queue.Agent = null; queue.Channel = null; queue.Search = ""; });
    private void OpenChannel(string channel) => Go(queue =>
    {
        queue.NeedsYouOnly = false; queue.UnreadOnly = false; queue.Search = ""; queue.Agent = null; queue.Channel = channel;
    });

    private void Go(Action<InboxQueueState> view)
    {
        if (_workspace.Length > 0) view(Session.Queue(_workspace));
        Nav.NavigateTo(MobileRoutes.Inbox);
    }

    private async Task SetUpAccelerateAsync()
    {
        try { if (!await Website.OpenAsync(YaraWebsite.Tools, _life.Token)) Toasts.ShowError("Couldn’t open yarahq.com. Try again."); }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or Microsoft.JSInterop.JSException)
        { Toasts.ShowError("Couldn’t open yarahq.com. Try again."); }
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────────────────────

    protected override void OnInitialized() => TaskWork.Changed += Changed;

    protected override async Task OnParametersSetAsync()
    {
        if (_loaded || _loading) return;
        var context = await ShellData.ReadAsync(_life.Token);
        _workspace = context.WorkspaceId; _viewer = context.UserId; _workspaceName = context.WorkspaceName;
        await ReadAsync();
    }

    private void Changed(string workspace)
    {
        if (!_disposed && workspace == _workspace) _ = InvokeAsync(async () => { await ReadAsync(); StateHasChanged(); });
    }

    // A page that can't be read says so, with Try again; one that can't be refreshed keeps what's showing.
    private async Task ReadAsync()
    {
        if (_loading || _disposed) return;
        _loading = true;
        try
        {
            var items = new List<InboxQueueItem>();
            int? skip = 0;
            for (var page = 0; page < Pages && skip is { } from; page++)
            {
                var read = await Inbox.ListAsync(_workspace, from, _life.Token);
                items.AddRange(read.Items);
                skip = read.NextSkip;
            }
            var work = TaskWork.Available ? await TaskWork.ReadWorkAsync(_workspace, _life.Token) : InboxWorkSnapshot.Empty;
            if (_disposed) return;
            _items = items; _work = work; _error = null; _loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (!_disposed && !_loaded) _error = "Your overview couldn’t be loaded. Check your connection and try again.";
        }
        finally { _loading = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        TaskWork.Changed -= Changed;
        _life.Cancel(); _life.Dispose();
    }
}
