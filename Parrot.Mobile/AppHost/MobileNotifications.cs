using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Mobile.AppHost;

/// <summary>One sample notification the preview can send, to try the banner, the lock screen and tap-to-open.</summary>
public sealed record MobileNotificationSample(NotificationType Type, string Label);

/// <summary>Sample data only: adds a notification as the API would, after a short wait so the phone can be locked.</summary>
public interface IMobileNotificationSamples
{
    IReadOnlyList<MobileNotificationSample> Samples { get; }
    Task SendAsync(NotificationType type, CancellationToken token = default);
}

/// <summary>Something new shown as a banner while yára is open: the row's words, and where it opens.</summary>
public sealed record MobileNotificationBannerItem(string Id, string Title, string? Detail, IconName Glyph, NotificationListTone Tone, string Route);

/// <summary>
/// What happens when something new arrives (designer, 25 November 2026). While yára is on screen, something that needs
/// you slides down as a banner (Settings' pop-ups choice; nothing in quiet hours; it's always in the bell). While it
/// isn't, the phone's own notifications take over: in the real app the API sends those; with sample data this posts
/// them on the phone, by the same rules, so they can be tried before the API is ready.
/// </summary>
public sealed class MobileNotificationDelivery(INotificationFeed feed, INotificationSettingsStore settings, IMobilePush push, MobileHostState host, bool postsOnPhone,
    IInboxAgentActions? agents = null, IInboxData? inbox = null) : IDisposable
{
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _answered = new(StringComparer.Ordinal);
    // A customer's messages not yet replied to or read, per chat you've taken over: shown together, as WhatsApp does.
    private readonly Dictionary<InboxConversationKey, List<string>> _unanswered = [];
    private bool _started, _disposed;
    private IReadOnlyList<AppNotification> _items = [];

    public event Action<MobileNotificationBannerItem>? Banner;
    /// <summary>The bell's counts changed: unread, and unread that needs you.</summary>
    public event Action? CountsChanged;
    /// <summary>The API (or sample data) has notifications; until then the bell keeps the shell's own count.</summary>
    public bool Live => feed.Available;
    public int Unread { get; private set; }
    public int UnreadNeedingYou { get; private set; }

    /// <summary>Starts listening; what's already there when the app opens is in the bell, not announced again.</summary>
    public async Task StartAsync()
    {
        if (_started || !feed.Available) return;
        _started = true;
        feed.Changed += OnChanged;
        if (postsOnPhone && agents is not null) MobilePushAnswers.Listen(OnAnswer);
        if (postsOnPhone && agents is not null && inbox is not null) MobileChatArrivals.Queue.Listen(OnChat);
        await ReadAsync(announce: false);
    }

    private void OnChanged() => _ = ReadAsync(announce: true);

    private void OnAnswer(MobilePushReply reply) => _ = reply.Target switch
    {
        MobilePushChatTarget chat when reply.MarkRead => MarkChatReadAsync(reply, chat),
        MobilePushChatTarget chat when reply.ReturnToAgent => ReturnAsync(reply, chat),
        MobilePushChatTarget chat => ReplyAsync(reply, chat),
        _ => AnswerAsync(reply),
    };

    private void OnChat(MobileChatArrival arrival) => _ = ChatAsync(arrival);

    /// <summary>The phone's notification for one chat: the customer's unanswered messages, Reply and Mark as read.</summary>
    public static MobilePushMessage ChatMessageFor(MobilePushChatTarget chat) =>
        new(PushChannel.NeedsYou, ChatGroup(chat.ConnectionId, chat.Sender), chat.CustomerName, MobileRoutes.Thread(chat.ConnectionId, chat.Sender),
            chat.Messages.Count, chat.Messages.LastOrDefault()) { Chat = chat };

    // One notification per chat, as messaging apps do, so two customers never merge into "2 new messages".
    private static string ChatGroup(Guid connection, string sender) => $"chat.{connection:N}.{sender}";

    // A customer's message reaches the phone only when the chat is yours: taken over, for a while or until you hand it
    // back (designer, 21 December 2026). While your agent is replying it never does; Inbox still counts it. In the real
    // app the API sends this push; with sample data the phone decides by the same rule.
    private async Task ChatAsync(MobileChatArrival arrival)
    {
        try
        {
            if (host.Foreground || agents is null) return;
            var choices = await settings.ReadAsync();
            if (!NotificationPush.Sends(NotificationType.ChatMessage, choices, DateTimeOffset.UtcNow, TimeZoneInfo.Local)) return;
            var key = new InboxConversationKey(arrival.ConnectionId, arrival.Sender);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (await agents.ReadAsync(arrival.Workspace, key, timeout.Token) is not { Owner: InboxReplyOwner.You, HumanReplyAllowed: true } control) return;
            List<string> messages;
            lock (_unanswered)
            {
                if (!_unanswered.TryGetValue(key, out var list)) _unanswered[key] = list = [];
                list.Add(arrival.Text);
                // The newest few, as Android shows them.
                if (list.Count > 5) list.RemoveRange(0, list.Count - 5);
                messages = [.. list];
            }
            await push.ShowAsync(ChatMessageFor(new(arrival.Workspace, arrival.ConnectionId, arrival.Sender, arrival.CustomerName, messages)
                { Channel = arrival.Channel, AgentName = control.Shared ? null : control.AgentName }));
        }
        catch (Exception) { }
    }

    // A reply typed into the notification is sent as one typed in the chat. If the chat went back to your agent
    // meanwhile (the take-over ended, or a teammate returned it), it isn't sent: the notification says so.
    private async Task ReplyAsync(MobilePushReply reply, MobilePushChatTarget chat)
    {
        var sent = false;
        var key = new InboxConversationKey(chat.ConnectionId, chat.Sender);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (agents is not null && inbox is not null &&
                await agents.ReadAsync(chat.Workspace, key, timeout.Token) is null or { HumanReplyAllowed: true })
            {
                await inbox.SendAsync(chat.Workspace, key, new InboxTextReply(Guid.NewGuid(), reply.Text), timeout.Token);
                sent = true;
            }
        }
        catch (Exception) { }
        if (sent) lock (_unanswered) _unanswered.Remove(key);
        await push.ShowAnswerResultAsync(reply, sent);
    }

    // Return to Kora from the notification (designer, 21 December 2026): the chat's own Return, so the agent replies
    // again and the chat says so. If it can't (already returned, or a teammate has it), the notification says so.
    private async Task ReturnAsync(MobilePushReply reply, MobilePushChatTarget chat)
    {
        var done = false;
        var key = new InboxConversationKey(chat.ConnectionId, chat.Sender);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (agents is not null && await agents.ReadAsync(chat.Workspace, key, timeout.Token) is { CanReturn: true, Owner: InboxReplyOwner.You } control)
            {
                await agents.ExecuteAsync(chat.Workspace, key, new InboxAgentCommand(Guid.NewGuid(), control.Revision, InboxAgentAction.ReturnToAgent), timeout.Token);
                done = true;
            }
        }
        catch (Exception) { }
        if (done) lock (_unanswered) _unanswered.Remove(key);
        await push.ShowAnswerResultAsync(reply, done);
    }

    // Mark as read: read up to the newest message, as opening the chat would; the notification is already gone.
    private async Task MarkChatReadAsync(MobilePushReply reply, MobilePushChatTarget chat)
    {
        var key = new InboxConversationKey(chat.ConnectionId, chat.Sender);
        lock (_unanswered) _unanswered.Remove(key);
        try
        {
            if (inbox is null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var thread = await inbox.ReadAsync(chat.Workspace, key, null, timeout.Token);
            if (thread.Messages.LastOrDefault() is { } newest) await inbox.MarkReadAsync(chat.Workspace, key, newest.Id, timeout.Token);
        }
        catch (Exception) { }
    }

    // An answer typed into the notification goes through the chat's own Answer, so the agent and the chat get it
    // exactly as if it were typed there. If the question was answered or changed meanwhile (on the web, or by a
    // teammate), it isn't sent: the notification says so and opens the chat.
    private async Task AnswerAsync(MobilePushReply reply)
    {
        var sent = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var key = new InboxConversationKey(reply.Target.ConnectionId, reply.Target.Sender);
            if (agents is not null && await agents.ReadAsync(reply.Target.Workspace, key, timeout.Token) is { CanAnswer: true, Question: not null } control)
            {
                await agents.ExecuteAsync(reply.Target.Workspace, key,
                    new InboxAgentCommand(Guid.NewGuid(), control.Revision, InboxAgentAction.Answer, ItemId: control.Question.Id, Answer: reply.Text), timeout.Token);
                sent = true;
            }
        }
        // Whatever went wrong (taken by a teammate, changed, offline), the person is told and can answer in the chat.
        catch (Exception) { }
        if (sent) _answered[reply.GroupKey] = DateTimeOffset.UtcNow.AddSeconds(6);
        await push.ShowAnswerResultAsync(reply, sent);
        if (sent) await SeenAsync(NotificationType.AgentQuestion, reply.Target);
    }

    // Dealt with from the notification: not waiting in the bell either.
    private async Task SeenAsync(NotificationType type, MobilePushTarget target)
    {
        foreach (var item in _items.Where(item => item.Type == type && item.Unread && ChatOf(item) is { } chat
            && chat.Connection == target.ConnectionId && chat.Sender == target.Sender).ToArray())
        {
            try { await feed.MarkReadAsync(item.Id); }
            catch (Exception error) when (error is InvalidOperationException or HttpRequestException) { }
        }
    }

    // A question that names its chat (/dashboard/inbox/{connection}:{customer}) can be answered from the
    // notification; one without a chat opens the Inbox as before.
    private static MobilePushAnswerTarget? AnswerTarget(AppNotification item) =>
        item.Type == NotificationType.AgentQuestion && !string.IsNullOrWhiteSpace(item.Detail) && ChatOf(item) is { } chat
            ? new(chat.Workspace, chat.Connection, chat.Sender, item.AgentName ?? "Your agent", item.Detail) : null;

    // The same for an action waiting for approval: shown with the agent's face, and Review opens it in the chat.
    private static MobilePushApprovalTarget? ApprovalTarget(AppNotification item) =>
        item.Type == NotificationType.AgentApproval && !string.IsNullOrWhiteSpace(item.Detail) && ChatOf(item) is { } chat
            ? new(chat.Workspace, chat.Connection, chat.Sender, item.AgentName ?? "Your agent", item.Detail) { ApprovalId = item.SubjectId } : null;

    private static (string Workspace, Guid Connection, string Sender)? ChatOf(AppNotification item)
    {
        const string Prefix = "/dashboard/inbox/";
        if (item.WorkspaceId is not { Length: > 0 } workspace) return null;
        var path = item.Href?.Split('#')[0].Split('?')[0];
        if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var id = Uri.UnescapeDataString(path[Prefix.Length..]);
        if (id.IndexOf(':') is not (> 0 and var colon) || colon == id.Length - 1 || !Guid.TryParse(id[..colon], out var connection)) return null;
        return (workspace, connection, id[(colon + 1)..]);
    }

    // The newest, when every one waiting is in the same chat; from several chats they open the list, as before.
    private static T? OneChat<T>(AppNotification[] waiting, Func<AppNotification, T?> read) where T : MobilePushTarget
    {
        var targets = waiting.Select(read).ToArray();
        return targets.Length > 0 && targets.All(target => target is not null && target.ConnectionId == targets[0]!.ConnectionId && target.Sender == targets[0]!.Sender)
            ? targets.Zip(waiting).MaxBy(pair => pair.Second.At).First : null;
    }

    /// <summary>A banner tapped: seen, as opening it from the bell is.</summary>
    public Task MarkReadAsync(string id) => feed.MarkReadAsync(id);

    private async Task ReadAsync(bool announce)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            var items = await feed.ReadAsync();
            var before = _items;
            _items = items;
            var cards = NotificationProjection.Build(items);
            Unread = cards.Count(card => card.Unread);
            UnreadNeedingYou = NotificationViews.UnreadNeedingYou(cards);
            CountsChanged?.Invoke();
            var arrived = NotificationDelivery.Arrived(items, _known);
            if (!announce) return;
            var choices = await settings.ReadAsync();
            var now = DateTimeOffset.UtcNow;
            foreach (var item in arrived)
            {
                if (host.Foreground)
                {
                    if (NotificationDelivery.PopsUp(choices, item) && !NotificationDelivery.Quiet(choices, now, TimeZoneInfo.Local)) Banner?.Invoke(BannerFor(item));
                }
                else if (postsOnPhone && NotificationPush.Sends(item.Type, choices, now, TimeZoneInfo.Local))
                    await push.ShowAsync(await WithAgentLookAsync(MessageFor(item.Type, items)));
            }
            if (postsOnPhone) await ClearHandledAsync(before, items);
        }
        catch (HttpRequestException) { }
        // Delivery must never take the app down: a failure here leaves the item in the bell.
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
        finally { _gate.Release(); }
    }

    /// <summary>The phone's notification for a type: one per type, with how many are waiting, opening their page.</summary>
    public static MobilePushMessage MessageFor(NotificationType type, IReadOnlyList<AppNotification> items)
    {
        var waiting = items.Where(item => item.Type == type && item.Unread && item.ResolvedAt is null).ToArray();
        var card = NotificationProjection.Build(waiting).FirstOrDefault();
        var count = Math.Max(1, waiting.Length);
        var href = count > 1 && card is not null ? NotificationCatalogue.Destination(card with { Items = waiting }) : waiting.FirstOrDefault()?.Href;
        var rule = NotificationPush.Rule(type);
        // A question from one chat can be answered right there (the newest). A request from one chat opens there, ready
        // to decide (never decided on the notification: designer, 21 December 2026).
        var answer = OneChat(waiting, AnswerTarget);
        var approval = OneChat(waiting, ApprovalTarget);
        var route = approval is not null ? MobileRoutes.ThreadToDecide(approval.ConnectionId, approval.Sender, approval.ApprovalId)
            : MobileNotificationLinks.Route(answer is not null ? waiting[0].Href : href);
        return new(rule?.Channel ?? PushChannel.NeedsYou, NotificationPush.GroupKey(type), NotificationPush.Headline(type, count),
            route, count, NotificationPush.Detail(waiting))
        { Answer = answer, Approval = approval };
    }

    // The agent's own face on its question or request, from the chat it's in; a letter if the chat can't be read.
    private async Task<MobilePushMessage> WithAgentLookAsync(MobilePushMessage message)
    {
        if (((MobilePushAgentTarget?)message.Answer ?? message.Approval) is not { } target || agents is null) return message;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var control = await agents.ReadAsync(target.Workspace, new InboxConversationKey(target.ConnectionId, target.Sender), timeout.Token);
            var look = control?.Agents.FirstOrDefault(agent => agent.Name == target.AgentName) ?? control?.Agent;
            return look switch
            {
                null => message,
                _ when message.Answer is { } asked => message with { Answer = asked with { AvatarStyle = look.AvatarStyle, AvatarTone = look.AvatarTone } },
                _ => message with { Approval = message.Approval! with { AvatarStyle = look.AvatarStyle, AvatarTone = look.AvatarTone } },
            };
        }
        catch (Exception) { return message; }
    }

    // Handled or read somewhere else: off the phone too, once none of that type is waiting.
    private async Task ClearHandledAsync(IReadOnlyList<AppNotification> before, IReadOnlyList<AppNotification> now)
    {
        var waitingBefore = before.Where(item => item.Unread && item.ResolvedAt is null).Select(item => item.Type).ToHashSet();
        var waitingNow = now.Where(item => item.Unread && item.ResolvedAt is null).Select(item => item.Type).ToHashSet();
        foreach (var type in waitingBefore.Except(waitingNow))
        {
            var group = NotificationPush.GroupKey(type);
            // Just answered from the notification: its "Sent to Kora" stays its few seconds and goes by itself.
            if (_answered.TryGetValue(group, out var until) && until > DateTimeOffset.UtcNow) continue;
            await push.ClearAsync(group);
        }
    }

    private static MobileNotificationBannerItem BannerFor(AppNotification item)
    {
        var row = NotificationDisplay.Rows([new NotificationCard(item.Id, [item])], false, DateTimeOffset.UtcNow)[0];
        return new(item.Id, row.Title, row.Detail, row.Glyph, row.Tone, MobileNotificationLinks.Route(item.Href));
    }

    public void Dispose()
    {
        _disposed = true;
        if (_started) feed.Changed -= OnChanged;
        MobilePushAnswers.Stop(OnAnswer);
        MobileChatArrivals.Queue.Stop(OnChat);
    }
}
