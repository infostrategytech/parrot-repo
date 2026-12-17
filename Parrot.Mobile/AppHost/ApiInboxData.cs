using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The Inbox on the real app (designer, 1 December 2026): the web's api/conversations, read into the phone's own Inbox
/// shapes the way the web reads them. The list, a conversation and its earlier messages, replies (with a quote),
/// photos and files, read and marked-unread, pinning, taking over from the agent and handing back, and new messages
/// while a conversation is open (web's messaging hub, with HTTP reconciliation and fallback).
/// The token decides the workspace; the workspace passed in is the one the session is in.
/// Agent questions and approvals come from the web's waiting list; teammates' questions about tasks from api/tasks.
/// Full task handoff remains separate.
/// Each agent wears its own look, found as the web finds it (AgentLookup): the business's agents by id, then by name.
/// </summary>
public sealed partial class ApiInboxData(MobileApiSession api, ApiMobileTaskBoard? taskBoard = null, IMobileInboxRealtime? realtime = null, IAgentStore? agentStore = null) : IInboxData, IInboxConversationActions, IInboxAgentActions, IInboxLiveData, IInboxMediaData, IInboxTaskWork
{
    private const int PageSize = 50;
    private static readonly TimeSpan DisconnectedInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(45);
    // Conversation rows as last listed, so a conversation opens with its name, channel and who's replying.
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation), ConversationDto> _rows = new();
    // A file's address by the id the phone gives it, for opening or saving it.
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation, string Id), InboxMediaAttachment> _files = new();
    // What happened in a chat (a teammate took over, the agent resumed): lines across the thread, not customer messages.
    private readonly ConcurrentDictionary<(string Workspace, string Id), InboxChatEvent> _events = new();
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation), string> _revisions = new();
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation), MessagePage> _latestPages = new();
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation), string[]> _readCursors = new();
    // When each row was read: one read in the last 30 seconds is trusted for a send or an action (designer, 7 December
    // 2026: each waited on the whole list being read again, before and after). The server still checks every one.
    private static readonly TimeSpan RowTrusted = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<(string Workspace, InboxConversationKey Conversation), DateTimeOffset> _rowsAt = new();
    private void KeepRow(string workspace, ConversationDto row) { _rows[(workspace, KeyOf(row))] = row; _rowsAt[(workspace, KeyOf(row))] = DateTimeOffset.UtcNow; }
    private bool RowRecent(string workspace, InboxConversationKey key) =>
        _rows.ContainsKey((workspace, key)) && _rowsAt.TryGetValue((workspace, key), out var at) && DateTimeOffset.UtcNow - at < RowTrusted;
    // The business's agents, for each one's look: read alongside the list, and again after ten minutes.
    private static readonly TimeSpan LooksLast = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AiAgent> Agents)> _agents = new();
    public bool ResumesAutomatically => realtime is not null;
    public event Action<string>? QueueChanged
    {
        add { if (realtime is not null) realtime.QueueChanged += value; }
        remove { if (realtime is not null) realtime.QueueChanged -= value; }
    }

    // ---- The list and a conversation ----

    public async Task<InboxQueuePage> ListAsync(string workspace, int skip, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        // Side by side, not one after the other: the list waits for the slower of the two only.
        var looks = LooksAsync(workspace, cancellationToken);
        if (skip == 0) _ = WarmTasksAsync(workspace);
        var rows = await api.RequestAsync<List<ConversationDto>>(HttpMethod.Get, $"api/conversations?skip={skip}&take={PageSize}", null, cancellationToken);
        await looks;
        RequireWorkspace(workspace);
        foreach (var row in rows) KeepRow(workspace, row);
        return new InboxQueuePage([.. rows.Select(Item)], rows.Count >= PageSize ? skip + rows.Count : null);
    }

    public async Task<InboxThreadPage> ReadAsync(string workspace, InboxConversationKey key, string? before, CancellationToken cancellationToken)
    {
        var looks = LooksAsync(workspace, cancellationToken);
        // The row first (kept from the list, so usually at once): an AI reply with no author is named from its agents.
        var row = await RowAsync(workspace, key, cancellationToken);
        var page = await MessagesAsync(workspace, key, before, cancellationToken);
        await looks;
        RequireWorkspace(workspace);
        // Only cursors the person opened, not catch-up requests. A receipt can affect an older, visible bubble.
        if (before is null) _readCursors.TryRemove((workspace, key), out _);
        else _readCursors.AddOrUpdate((workspace, key), [before], (_, previous) => previous.Contains(before) ? previous : [.. previous.TakeLast(3), before]);
        return Thread(workspace, key, row, page, before is null);
    }

    private InboxThreadPage Thread(string workspace, InboxConversationKey key, ConversationDto? row, MessagePage page, bool latest)
    {
        var item = row is null ? new InboxQueueItem(key, key.Sender, null, "", DateTimeOffset.UtcNow) : Item(row);
        var windowEnds = WindowEnds(row);
        var canReply = row is not null && HasPermission("conversations.reply") && windowEnds > DateTimeOffset.UtcNow;
        var control = row is null ? null : Control(row, page.Question);
        if (latest)
        {
            _revisions[(workspace, key)] = Revision(row, control);
            _latestPages[(workspace, key)] = page;
        }
        return new InboxThreadPage(item, page.Messages, page.NextBefore, CanReply: canReply,
            ReplyRestriction: !HasPermission("conversations.reply") ? "You can read this conversation, but your role can’t send replies."
                : windowEnds is null ? "Wait for the customer to message you before replying." : null,
            AgentControl: control,
            CanAttach: canReply && SupportsFiles(row?.Channel), AttachmentRestriction: "This channel doesn’t support sending files here.",
            CanRecordVoice: canReply && SupportsFiles(row?.Channel), VoiceRestriction: "Voice messages can be sent on WhatsApp and Messenger.",
            CanQuote: canReply && SupportsQuotes(row?.Channel))
        { ReplyWindowEndsAt = windowEnds };
    }

    public async Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxTextReply reply, CancellationToken cancellationToken)
    {
        var row = await RequireReplyAsync(workspace, key, cancellationToken);
        if (reply.ReplyToMessageId is not null && !SupportsQuotes(row.Channel)) throw new InvalidOperationException("This channel can’t quote a message.");
        var result = await api.RequestAsync<MessageDto>(HttpMethod.Post, MessagesPath(key),
            new { reply.RequestId, reply.Text, reply.ReplyToMessageId }, cancellationToken);
        RequireWorkspace(workspace);
        return Message(workspace, key, result);
    }

    // The newest line the server counts as unread in each open chat: it counts every line the business didn't send,
    // event lines too ("A team member took over…"), so marking read only up to the customer's newest message left those
    // counted (designer, 7 December 2026: Topsy stayed at 3 unread after opening it).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Workspace, InboxConversationKey Key), (string Id, DateTime At)> _readThrough = new();

    public async Task<InboxReadReceipt> MarkReadAsync(string workspace, InboxConversationKey key, string upToMessageId, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        // Up to the newest counted line, when the message seen is that one or older (a newer live message is used as is).
        if (_readThrough.TryGetValue((workspace, key), out var through) && through.Id != upToMessageId
            && _latestPages.TryGetValue((workspace, key), out var latest) && latest.Messages.FirstOrDefault(m => m.Id == upToMessageId) is { } seen
            && seen.ReceivedAt <= Utc(through.At))
            upToMessageId = through.Id;
        var result = await api.RequestAsync<MarkReadDto>(HttpMethod.Post, Path(key, "read"), new { UpToMessageId = upToMessageId }, cancellationToken);
        return new InboxReadReceipt(result.ConversationUnread, result.Total);
    }

    public async Task<int?> UnreadAsync(string workspace, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        return (await api.RequestAsync<UnreadDto>(HttpMethod.Get, "api/conversations/unread", null, cancellationToken)).Total;
    }

    // ---- Pin and mark unread ----

    public Task SetPinnedAsync(string workspace, InboxConversationKey key, bool pinned, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        return api.SendOkAsync(HttpMethod.Put, Path(key, "pin"), new { Pinned = pinned }, cancellationToken);
    }

    public async Task<int?> SetMarkedUnreadAsync(string workspace, InboxConversationKey key, bool markedUnread, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        return (await api.RequestAsync<UnreadDto>(HttpMethod.Put, Path(key, "marked-unread"), new { MarkedUnread = markedUnread }, cancellationToken)).Total;
    }

    // ---- Who's replying: take over and hand back ----

    public async Task<InboxAgentControl?> ReadAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken) =>
        (await ReadControlAsync(workspace, key, cancellationToken)).Control;

    private async Task<ControlSnapshot> ReadControlAsync(string workspace, InboxConversationKey key, CancellationToken cancellationToken, MessagePage? page = null, bool recentWillDo = false)
    {
        RequireWorkspace(workspace);
        if (!recentWillDo || !RowRecent(workspace, key)) _rows.TryRemove((workspace, key), out _);
        // The question as last read, when the row is recent: no second read of the messages.
        if (recentWillDo && page is null && RowRecent(workspace, key) && _latestPages.TryGetValue((workspace, key), out var known)) page = known;
        if (await RowAsync(workspace, key, cancellationToken) is not { } row) return new(null, "none");
        var question = row.NeedsAnswer && HasPermission("conversations.take-over")
            ? (page ?? await MessagesAsync(workspace, key, null, cancellationToken)).Question : null;
        RequireWorkspace(workspace);
        var control = Control(row, question);
        return new(control, Revision(row, control));
    }

    public async Task<InboxAgentResult> ExecuteAsync(string workspace, InboxConversationKey key, InboxAgentCommand command, CancellationToken cancellationToken)
    {
        var current = (await ReadControlAsync(workspace, key, cancellationToken, recentWillDo: true)).Control ?? throw new InboxAgentConflictException();
        if (command.Validate(current) is not null) throw new InboxAgentConflictException();
        RequireWorkspace(workspace);
        bool? agentWillReply = null;
        try
        {
            switch (command.Action)
            {
                case InboxAgentAction.TakeOver:
                    await api.SendOkAsync(HttpMethod.Post, Path(key, "human-takeover"), new { command.Minutes }, cancellationToken);
                    break;
                case InboxAgentAction.ReturnToAgent:
                    await api.SendOkAsync(HttpMethod.Delete, Path(key, "human-takeover"), null, cancellationToken);
                    break;
                case InboxAgentAction.Answer:
                    var answered = await api.RequestAsync<AnswerDto>(HttpMethod.Post, Path(key, $"questions/{Uri.EscapeDataString(command.ItemId!)}/answer"),
                        new { command.Answer, command.SaveForNextTime }, cancellationToken);
                    agentWillReply = answered.AgentReplies;
                    break;
                case InboxAgentAction.MarkDone:
                    await api.SendOkAsync(HttpMethod.Post, Path(key, $"questions/{Uri.EscapeDataString(command.ItemId!)}/done"), null, cancellationToken);
                    break;
                case InboxAgentAction.Approve or InboxAgentAction.Deny:
                    var decision = await api.RequestAsync<ApprovalDecisionDto>(HttpMethod.Post, $"api/ai-operations/approvals/{Uri.EscapeDataString(command.ItemId!)}",
                        new { Decision = command.Action == InboxAgentAction.Approve ? "approved" : "denied" }, cancellationToken);
                    if (decision.Status == "already_decided") throw new InboxAgentConflictException();
                    break;
                default:
                    throw new NotSupportedException("This isn’t connected on the phone yet.");
            }
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.Forbidden)
        { throw new InboxAgentConflictException(); }

        // An answer, Done or a decision only clears what was waiting: the screen updates at once, and the row is read again
        // in the background. Who replies (take over, hand back) is read again before saying so.
        if (command.Action is not (InboxAgentAction.TakeOver or InboxAgentAction.ReturnToAgent))
        {
            _rowsAt.TryRemove((workspace, key), out _);
            _ = TryAsync(() => ReadAsync(workspace, key, CancellationToken.None), CancellationToken.None);
            var cleared = command.Action is InboxAgentAction.Answer or InboxAgentAction.MarkDone
                ? current with { Question = null, CanAnswer = false } : current with { Approval = null, CanDecide = false };
            return new InboxAgentResult(cleared) { AgentWillReply = agentWillReply };
        }
        // A successful decision is definitive. Don't make the user retry it just because the follow-up read was offline.
        var latest = await TryAsync(() => ReadAsync(workspace, key, cancellationToken), cancellationToken);
        if ((command.Action is InboxAgentAction.TakeOver or InboxAgentAction.ReturnToAgent) && latest is null)
            throw new InboxAgentConflictException();
        var resolved = latest ?? current with { Owner = InboxReplyOwner.Unknown, CanTakeOver = false, CanReturn = false };
        resolved = command.Action switch
        {
            InboxAgentAction.Answer or InboxAgentAction.MarkDone when resolved.Question?.Id == command.ItemId => resolved with { Question = null, CanAnswer = false },
            InboxAgentAction.Approve or InboxAgentAction.Deny when resolved.Approval?.Id == command.ItemId => resolved with { Approval = null, CanDecide = false },
            _ => resolved,
        };
        return new InboxAgentResult(resolved) { AgentWillReply = agentWillReply };
    }

    // ---- New messages while a conversation is open ----

    public async IAsyncEnumerable<InboxLiveUpdate> WatchAsync(string workspace, InboxConversationKey key, [EnumeratorCancellation] CancellationToken token)
    {
        RequireWorkspace(workspace);
        var session = api.Current;
        var seen = new Dictionary<string, string>();
        if (_latestPages.TryGetValue((workspace, key), out var initial))
            foreach (var message in initial.Messages) seen[message.Id] = MessageRevision(message);
        var latestKnown = initial?.Messages.Select(message => message.ReceivedAt).DefaultIfEmpty(DateTimeOffset.MinValue).Max() ?? DateTimeOffset.MinValue;
        _revisions.TryGetValue((workspace, key), out var revision);
        var wake = System.Threading.Channels.Channel.CreateBounded<MobileInboxSignalKind>(new BoundedChannelOptions(1)
        { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        void Received(MobileInboxSignal signal)
        {
            if (ReferenceEquals(api.Current, session) && signal.Concerns(workspace, key)) wake.Writer.TryWrite(signal.Kind);
        }
        if (realtime is not null) realtime.Signal += Received;
        try
        {
            long sequence = 0;
            // Covers the gap between the first read and subscribing, then waits for pushes or periodic reconciliation.
            wake.Writer.TryWrite(MobileInboxSignalKind.Refresh);
            for (var pass = 0; ; pass++)
            {
                MobileInboxSignalKind? kind = null;
                using (var next = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    next.CancelAfter(realtime?.Connected(workspace) == true ? ReconcileInterval : DisconnectedInterval);
                    try { kind = await wake.Reader.ReadAsync(next.Token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                }
                if (!ReferenceEquals(api.Current, session)) yield break;
                if (realtime?.Foreground == false) continue;
                if (kind is not null)
                {
                    await Task.Delay(120, token);
                    while (wake.Reader.TryRead(out var queued))
                        if (queued is MobileInboxSignalKind.Refresh or MobileInboxSignalKind.Agent or MobileInboxSignalKind.Message) kind = queued;
                }
                var page = await TryAsync(() => MessagesAsync(workspace, key, null, token), token);
                if (page is null || realtime?.Foreground == false || !ReferenceEquals(api.Current, session)) continue;
                var rows = page.Messages.ToList();
                // If a reconnect (or missed burst) left a gap, fill toward the last known message. Keep paginating bounded.
                var cursor = page.NextBefore;
                for (var i = 0; i < 4 && cursor is not null && seen.Count > 0 && !rows.Any(message => seen.ContainsKey(message.Id)); i++)
                {
                    var older = await TryAsync(() => MessagesAsync(workspace, key, cursor, token), token);
                    if (older is null || older.NextBefore == cursor) break;
                    rows.AddRange(older.Messages); cursor = older.NextBefore;
                }
                if (kind is MobileInboxSignalKind.Receipts or MobileInboxSignalKind.Media or MobileInboxSignalKind.Refresh &&
                    _readCursors.TryGetValue((workspace, key), out var viewed))
                {
                    foreach (var before in viewed)
                    {
                        var older = await TryAsync(() => MessagesAsync(workspace, key, before, token), token);
                        if (older is not null) rows.AddRange(older.Messages);
                    }
                }
                if (!ReferenceEquals(api.Current, session)) yield break;
                foreach (var message in rows.DistinctBy(item => item.Id).OrderBy(message => message.ReceivedAt))
                {
                    var look = MessageRevision(message);
                    var existed = seen.TryGetValue(message.Id, out var was);
                    if (existed && was == look) continue;
                    seen[message.Id] = look;
                    yield return new InboxLiveUpdate(++sequence, message) { NewIncoming = !existed && !message.Outgoing && message.ReceivedAt >= latestKnown };
                }
                if (rows.Count > 0 && rows.Max(item => item.ReceivedAt) is { } newest && newest > latestKnown) latestKnown = newest;
                _latestPages[(workspace, key)] = page;
                if (kind is MobileInboxSignalKind.Media or MobileInboxSignalKind.Receipts && pass % 6 != 0) continue;
                if (kind is null && pass % 6 != 0 && realtime?.Connected(workspace) != true && page.Question is null &&
                    !(page.Messages.Any(message => !message.Outgoing &&
                      _rows.TryGetValue((workspace, key), out var current) &&
                      (current.LastCustomerMessageAt is not { } last || message.ReceivedAt > Utc(last))))) continue;
                var live = await TryAsync(() => ReadControlAsync(workspace, key, token, page), token);
                if (live is null || !ReferenceEquals(api.Current, session)) continue;
                if (revision != live.Revision)
                {
                    _rows.TryGetValue((workspace, key), out var row);
                    yield return new InboxLiveUpdate(++sequence, RequiresControlRefresh: true) { FreshThread = Thread(workspace, key, row, page, latest: true) };
                }
                revision = live.Revision;
            }
        }
        finally { if (realtime is not null) realtime.Signal -= Received; }
    }

    private static string MessageRevision(InboxChatMessage message) =>
        $"{message.Status}|{message.Text}|{message.KnowledgeUpdated}|" +
        string.Join(',', message.Attachments?.Select(file => $"{file.Id}:{file.State}:{file.Url is not null}") ?? []) + "|" +
        string.Join(',', message.AgentsInvolved.Select(person => person.Id));

    // ---- Photos and files ----

    public async Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxFileReply reply, CancellationToken token)
    {
        var channel = (await RequireReplyAsync(workspace, key, token)).Channel;
        if (!SupportsFiles(channel)) throw new InvalidOperationException("This file can’t be sent on this channel.");
        if (reply.File.IsVoice) return await SendVoiceAsync(workspace, key, reply, token);
        if (reply.ReplyToMessageId is not null && !SupportsQuotes(channel)) throw new InvalidOperationException("This channel can’t quote a message.");
        using var form = new MultipartFormDataContent { { new StringContent(reply.RequestId.ToString()), "RequestId" } };
        if (!string.IsNullOrWhiteSpace(reply.Caption)) form.Add(new StringContent(reply.Caption), "Caption");
        if (reply.ReplyToMessageId is not null) form.Add(new StringContent(reply.ReplyToMessageId), "ReplyToMessageId");
        var file = new ByteArrayContent(reply.File.Content.ToArray());
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(reply.File.ContentType);
        form.Add(file, "File", reply.File.Name);
        using var response = await api.SendCheckedAsync(HttpMethod.Post, Path(key, "attachments"), form, token);
        var sent = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<MessageDto>(response.Content, token)
            ?? throw new HttpRequestException("The server returned an empty response.");
        RequireWorkspace(workspace);
        return Message(workspace, key, sent);
    }

    // A recorded voice note (designer, 7 December 2026: the API's voice route, WhatsApp and Messenger only). It goes
    // as the channel's audio and comes back as a voice note to play. The same request id makes a retry safe.
    private async Task<InboxChatMessage> SendVoiceAsync(string workspace, InboxConversationKey key, InboxFileReply reply, CancellationToken token)
    {
        using var form = new MultipartFormDataContent { { new StringContent(reply.RequestId.ToString()), "RequestId" } };
        var file = new ByteArrayContent(reply.File.Content.ToArray());
        file.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(reply.File.ContentType);
        form.Add(file, "File", reply.File.Name);
        using var response = await api.SendCheckedAsync(HttpMethod.Post, Path(key, "voice"), form, token);
        var sent = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<MessageDto>(response.Content, token)
            ?? throw new HttpRequestException("The server returned an empty response.");
        RequireWorkspace(workspace);
        return Message(workspace, key, sent);
    }

    public async Task<InboxFileContent> DownloadAsync(string workspace, InboxConversationKey key, string attachmentId, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (!_files.TryGetValue((workspace, key, attachmentId), out var file) || file.Url is null) throw new InvalidOperationException("This file isn’t available any more.");
        // File addresses are short-lived signed links: no session needed, and none is sent to them.
        var bytes = await api.Http.SafeGetBytesAsync(file.Url, token);
        return new InboxFileContent(file.Name, file.ContentType, bytes);
    }

    // ---- The chat's task work: teammates' questions and event lines ----

    // Questions are for whoever works conversations, as the API's are. The snapshot carries no tasks: a chat's tasks
    // come with the customer's details, and ordinary tasks stay out of Needs you; a question waiting on you is in it.
    public bool Available => taskBoard is { CanCreate: true };
    private Action<string>? _changed;
    // Pushed by a teammate (asked, answered, closed) or caught up on reconnect: every screen reading the work reads again.
    public event Action<string>? Changed
    {
        add { _changed += value; if (realtime is not null) realtime.TasksChanged += value; }
        remove { _changed -= value; if (realtime is not null) realtime.TasksChanged -= value; }
    }

    // The chat's event lines (what the API writes: took over, resumed, answered; and what was done to its tasks) and
    // the open questions you asked or were asked.
    public async Task<InboxWorkSnapshot> ReadWorkAsync(string workspace, CancellationToken token)
    {
        RequireWorkspace(workspace);
        List<InboxTaskQuestion> questions = Available ? await QuestionsAsync(token) : [];
        RequireWorkspace(workspace);
        return new InboxWorkSnapshot([], questions, [.. _events.Where(item => item.Key.Workspace == workspace).Select(item => item.Value),
            .. taskBoard?.ChatLines(workspace) ?? []]);
    }

    private async Task<List<InboxTaskQuestion>> QuestionsAsync(CancellationToken token)
    {
        try
        {
            List<TaskQuestionDto> questions = await api.RequestAsync<List<TaskQuestionDto>>(HttpMethod.Get, "api/tasks/questions", null, token);
            return [.. questions.Select(Question)];
        }
        // A role changed since sign-in: there are no questions to work.
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return []; }
    }

    public async Task<IReadOnlyList<InboxTaskColleague>> PeopleAsync(string workspace, string taskId, CancellationToken token)
    {
        RequireWorkspace(workspace);
        List<TaskTeammateDto> people = await QuestionRequestAsync<List<TaskTeammateDto>>(HttpMethod.Get, $"{TaskPath(taskId)}/teammates", null, token);
        RequireWorkspace(workspace);
        return [.. people.Select(person => new InboxTaskColleague(new InboxTaskPerson(person.Id, person.Name), person.Role, person.CanReply))];
    }

    public async Task<InboxTaskQuestion> QuestionAsync(string workspace, InboxQuestionCommand command, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (command.Validate() is { } invalid) throw new InvalidOperationException(invalid);
        string task = TaskPath(command.TaskId);
        (string path, object body) = command.Action switch
        {
            InboxQuestionAction.Ask => ($"{task}/questions", (object)new { command.RequestId, command.PersonId, Text = command.Text?.Trim() }),
            InboxQuestionAction.Answer => ($"{task}/questions/{QuestionId(command)}/answer", new { command.RequestId, command.Revision, Text = command.Text?.Trim() }),
            InboxQuestionAction.Close => ($"{task}/questions/{QuestionId(command)}/close", new { command.RequestId, command.Revision }),
            _ => throw new InvalidOperationException("This action isn't available."),
        };
        TaskQuestionDto saved = await QuestionRequestAsync<TaskQuestionDto>(HttpMethod.Post, path, body, token);
        RequireWorkspace(workspace);
        _changed?.Invoke(workspace);
        return Question(saved);
    }

    // What the API refuses (a second question to the same person, a stale screen, a teammate who can't open the chat)
    // comes back in its own words, which the screens show as they are; anything else is "try again".
    private async Task<T> QuestionRequestAsync<T>(HttpMethod method, string path, object? body, CancellationToken token)
    {
        try { return await api.RequestAsync<T>(method, path, body, token); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        { throw new InvalidOperationException(error.Message, error); }
    }

    // A task with no conversation has no chat for the answer to go to: its questions carry no conversation.
    private static InboxTaskQuestion Question(TaskQuestionDto question) => new(
        question.Id.ToString(), $"T-{question.TaskNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
        question.ConnectionId is { } connection && connection != Guid.Empty && !string.IsNullOrWhiteSpace(question.Sender)
            ? new InboxConversationKey(connection, question.Sender) : default,
        question.Text, question.AskedBy, question.AskedOf, question.Revision, Utc(question.UpdatedAt), question.Answer, question.Closed);
    private static string QuestionId(InboxQuestionCommand command) =>
        Guid.TryParse(command.QuestionId, out Guid id) ? id.ToString() : throw new InvalidOperationException("Refresh before trying again.");
    private static string TaskPath(string taskId) =>
        taskId.StartsWith("T-", StringComparison.Ordinal) && int.TryParse(taskId.AsSpan(2), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int number) && number > 0
            ? $"api/tasks/{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : throw new InvalidOperationException("Open the task again.");

    // The tasks, read alongside the list (once a minute at most), so a chat opens with its task lines already there.
    private async Task WarmTasksAsync(string workspace)
    {
        if (taskBoard is not { Available: true } board) return;
        var before = board.ChatLines(workspace).Count;
        try { await board.RecentAsync(workspace, CancellationToken.None); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException) { return; }
        if (board.ChatLines(workspace).Count != before) _changed?.Invoke(workspace);
    }
    // Passing on goes through the task board (note, then assignee); a single handoff call is a later piece of work.
    public Task<InboxLinkedTask> PassAsync(string workspace, InboxPassTask command, CancellationToken token) => throw new NotSupportedException("Passing tasks on isn't connected yet.");

    // ---- Reading the API's shapes ----

    private async Task<MessagePage> MessagesAsync(string workspace, InboxConversationKey key, string? before, CancellationToken token)
    {
        RequireWorkspace(workspace);
        var path = MessagesPath(key) + (before is null ? "" : $"&before={Uri.EscapeDataString(before)}");
        var page = await api.RequestAsync<MessagePageDto>(HttpMethod.Get, path, null, token);
        RequireWorkspace(workspace);
        var added = false;
        if (before is null && page.Messages.Where(m => !m.Outgoing && !string.IsNullOrWhiteSpace(m.Id)).MaxBy(m => m.ReceivedAt) is { } newest)
            _readThrough[(workspace, key)] = (newest.Id, newest.ReceivedAt);
        foreach (var line in page.Messages.Where(m => m.Kind == "system"))
            added |= _events.TryAdd((workspace, line.Id), new InboxChatEvent(line.Id, key, line.Text, Utc(line.ReceivedAt)));
        if (added) _changed?.Invoke(workspace);
        // Private notes, the agent's questions to the team and event lines aren't messages to the customer: they have their own places.
        var asked = HasPermission("conversations.take-over") ? page.Messages
            .Where(m => m.Kind == "ai_question" && m.Status == "open" && !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Text))
            .MaxBy(m => m.ReceivedAt) : null;
        return new MessagePage([.. page.Messages.Where(m => m.Kind is not ("note" or "ai_question" or "system")).Select(message => Message(workspace, key, message))],
            page.NextBefore, asked is null ? null : new(asked.Id, asked.Text));
    }

    private async Task<ConversationDto?> RowAsync(string workspace, InboxConversationKey key, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (_rows.TryGetValue((workspace, key), out var known)) return known;
        // Opened without the list (a notification): look for it in the first pages.
        for (var skip = 0; skip < PageSize * 4; skip += PageSize)
        {
            var rows = await api.RequestAsync<List<ConversationDto>>(HttpMethod.Get, $"api/conversations?skip={skip}&take={PageSize}", null, token);
            RequireWorkspace(workspace);
            foreach (var row in rows) KeepRow(workspace, row);
            if (_rows.TryGetValue((workspace, key), out var found)) return found;
            if (rows.Count < PageSize) break;
        }
        return null;
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> read, CancellationToken token) where T : class?
    {
        try { return await read(); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InboxAgentConflictException) { return null; }
    }

    private InboxQueueItem Item(ConversationDto row)
    {
        var control = Control(row);
        var hint = InboxAgentQueueHint.From(control) is { } known ? known with { Agent = control!.Agent } : null;
        if (HasPermission("conversations.take-over") && (row.NeedsAnswer || row.PendingApproval is not null))
            hint = new InboxAgentQueueHint(control?.AgentName ?? "Your agent", row.PendingApproval is not null ? InboxAgentQueueState.NeedsApproval : InboxAgentQueueState.NeedsAnswer, Agent: control?.Agent);
        return new InboxQueueItem(KeyOf(row), Parrot.SharedComponents.DesignSystem.CustomerName.Shown(row.Name, row.Sender, row.Channel), row.Channel, row.Preview, Utc(row.UpdatedAt), row.UnreadCount, hint)
        { Pinned = row.Pinned, MarkedUnread = row.MarkedUnread, HandoverTaskId = row.Attention?.HandoverTaskId, ResponsiblePersonId = row.Attention?.ResponsiblePersonId, CanTakeOver = HasPermission("conversations.take-over") };
    }

    // Who replies, as the web reads it: the agent while it's active; you (anyone on the team) once it's handed over or
    // paused. A state the phone doesn't know blocks a reply rather than guessing. No agent on the channel: no control.
    private InboxAgentControl? Control(ConversationDto row, InboxAgentQuestion? question = null)
    {
        var agents = (row.Agents ?? row.ChannelAgents ?? []).Select(Agent).ToList();
        var agent = row.AiAgent ?? row.ChannelAgent ?? (row.Agents ?? row.ChannelAgents)?.FirstOrDefault();
        var canAct = HasPermission("conversations.take-over");
        var canReply = HasPermission("conversations.reply");
        if (!canAct) question = null;
        var approval = canAct && row.PendingApproval is { ApprovalId.Length: > 0 } pending
            ? new InboxAgentApproval(pending.ApprovalId, pending.Reason ?? "The agent is waiting for you to review this action.", pending.Tool) : null;
        if (row.AiState is null && question is null && approval is null) return null;
        var owner = row.AiState switch { "active" => InboxReplyOwner.Agent, "handoff" or "paused" => InboxReplyOwner.You, _ => InboxReplyOwner.Unknown };
        DateTimeOffset? until = row.ControlUntil is { } end ? Utc(end) : null;
        return new InboxAgentControl(agent?.Name ?? "Your agent", owner, $"{row.AiState}|{until:O}|{agent?.Id}|{question?.Id}|{approval?.Id}",
            CanTakeOver: canReply && owner == InboxReplyOwner.Agent, CanReturn: canReply && owner == InboxReplyOwner.You, ControlUntil: until,
            TeammateName: row.Assignee is { IsMe: false } person ? person.Name : null,
            CanAnswer: question is not null, CanDecide: approval is not null, Question: question, Approval: approval)
        {
            Agent = agent is null ? null : Agent(agent), Agents = agents,
            MaxAnswerLength = 1000, CanCorrectMessages = false,
            CanSaveAnswer = HasPermission("agents.create") || HasPermission("agents.edit") || HasPermission("workspace.manage"),
        };
    }

    private void RequireWorkspace(string workspace)
    {
        if (!string.Equals(api.Current?.CurrentWorkspaceId, workspace, StringComparison.Ordinal))
            throw new InvalidOperationException("Refresh to load the current workspace.");
    }
    private bool HasPermission(string permission) => api.Current is { } session &&
        (session.Role == "Owner" || (session.Permissions?.Contains(permission, StringComparer.Ordinal) ?? false));
    private async Task<ConversationDto> RequireReplyAsync(string workspace, InboxConversationKey key, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (!HasPermission("conversations.reply")) throw new InvalidOperationException("Your role can’t send replies.");
        if (!RowRecent(workspace, key)) _rows.TryRemove((workspace, key), out _);
        var row = await RowAsync(workspace, key, token);
        RequireWorkspace(workspace);
        if (row is null || WindowEnds(row) is not { } end || end <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The reply window is closed.");
        if (Control(row) is { HumanReplyAllowed: false }) throw new InvalidOperationException("Check who’s replying before continuing.");
        return row;
    }
    private static DateTimeOffset? WindowEnds(ConversationDto? row) =>
        row is { LastCustomerMessageAt: { } last, ReplyWindowHours: > 0 and { } hours } ? Utc(last).AddHours(hours) : null;
    private static bool SupportsFiles(string? channel) => channel is "whatsapp" or "facebook";
    private static bool SupportsQuotes(string? channel) => channel is "whatsapp" or "facebook" or "instagram";

    private InboxChatMessage Message(string workspace, InboxConversationKey key, MessageDto m)
    {
        var files = (m.Attachments ?? []).Select((media, index) => File(workspace, key, m.Id, index, media)).ToList();
        if (m.Attachment is { } single && files.Count == 0) files.Add(File(workspace, key, m.Id, 0, new MediaDto(single.Type == "image" ? "image" : "document", null, single.Name, null, single.Url)));
        // The agents whose answers made the reply, in the AI service's order; one that was asked but didn't answer isn't shown.
        var used = (m.Agents ?? []).Where(person => person.Status == "answered")
            .Select(person => new InboxReplyAgent(Agent(person.Id, person.Name, person.Avatar), person.Question?.Trim() ?? "", person.Answer?.Trim() ?? "")).ToList();
        // The API marks an AI reply (kind "ai") without naming who wrote it. As the web: the agent whose answer made it,
        // else its author, else the conversation's agent, or "AI reply" when several agents share the number.
        var identity = m.Kind switch
        {
            "ai" => used.FirstOrDefault()?.Agent ?? (m.Author is { } writer ? Agent(writer.Id, writer.Name) : ReplyAgent(workspace, key)),
            "human" when m.Author is { } person => new InboxAuthorIdentity(person.Id, person.Name, InboxAuthorKind.Human),
            _ => null,
        };
        return new InboxChatMessage(m.Id, m.Text, m.Outgoing, m.Status, Utc(m.ReceivedAt), m.Author?.Name, files.Count > 0 ? files : null, identity,
            m.ReplyTo is { } quote ? new InboxMessageQuote(quote.Id, quote.Outgoing, quote.Text, quote.Type) : null)
        {
            KnowledgeUpdated = m.LearningStatus == "knowledge_updated",
            AgentsInvolved = m.Agents is not null ? [.. used.Select(each => each.Agent)] : [.. (m.AgentsInvolved ?? []).Select(Agent)],
            ReplyAgents = used,
        };
    }

    private static readonly TimeSpan SignedReuse = TimeSpan.FromHours(6);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Workspace, InboxConversationKey Key, string Id), (string Url, DateTimeOffset At)> _signed = new();

    private InboxMediaAttachment File(string workspace, InboxConversationKey key, string messageId, int index, MediaDto media)
    {
        var type = media.ContentType ?? media.Kind switch
        {
            "image" or "sticker" => "image/jpeg", "gif" => "image/gif", "video" => "video/mp4", "audio" or "voice" => "audio/mp4", _ => "application/octet-stream",
        };
        var name = media.FileName ?? media.Kind switch { "image" or "sticker" or "gif" => "Photo", "video" => "Video", "audio" or "voice" => "Voice message", _ => "File" };
        var url = media.Kind == "link" ? media.Url : api.Absolute(media.Url);
        // The API signs a new address on every read (each lasts 12 hours). The one already shown is kept for a few
        // hours, so a photo or voice note isn't fetched again each time the chat refreshes (designer, 7 December 2026).
        var id = $"{messageId}:{index}";
        if (url is not null && media.Kind != "link")
        {
            if (_signed.TryGetValue((workspace, key, id), out var shown) && DateTimeOffset.UtcNow - shown.At < SignedReuse) url = shown.Url;
            else _signed[(workspace, key, id)] = (url, DateTimeOffset.UtcNow);
        }
        var file = new InboxMediaAttachment(id, name, type, media.SizeBytes ?? 0, url,
            media.Url is null && media.Status == "ready" ? "failed" : media.Status);
        _files[(workspace, key, file.Id)] = file;
        return file;
    }

    private InboxAuthorIdentity Agent(PersonDto person) => Agent(person.Id, person.Name);

    // An AI reply from before its agents were kept: the conversation's only agent. When several share the number, the
    // phone can't tell which, so it says "AI reply" as the web does, with the number's first agent's face, until the API
    // names the agent on every reply (designer, 7 December 2026, asked of the backend).
    private InboxAuthorIdentity ReplyAgent(string workspace, InboxConversationKey key)
    {
        _rows.TryGetValue((workspace, key), out var row);
        var agents = row?.Agents is { Count: > 0 } many ? many : row?.ChannelAgents ?? [];
        if (agents.Count <= 1 && (row?.ChannelAgent ?? agents.FirstOrDefault() ?? row?.AiAgent) is { } one) return Agent(one.Id, one.Name);
        return agents.Count > 0 ? Agent(agents[0].Id, agents[0].Name) with { Id = "ai-reply", Name = "Your agents" }
            : new InboxAuthorIdentity("ai-reply", "Your agents", InboxAuthorKind.Agent);
    }

    // As the web's AgentLookup: the business's agent by id, then by name; else the look the AI service named; else one
    // picked from its name, so the same agent always has the same face.
    private InboxAuthorIdentity Agent(string id, string name, string? avatar = null)
    {
        var known = _agents.TryGetValue(api.Current?.CurrentWorkspaceId ?? "", out var list) ? list.Agents : [];
        var agent = known.FirstOrDefault(each => each.Id == id) ?? known.FirstOrDefault(each => string.Equals(each.Name, name, StringComparison.OrdinalIgnoreCase));
        var key = agent?.Mascot
            ?? (AgentLooks.IsLook(avatar) ? avatar : AgentBuilderCopy.Mascots.FirstOrDefault(mascot => string.Equals(mascot, avatar, StringComparison.OrdinalIgnoreCase)))
            ?? AgentBuilderCopy.Mascots[name.Sum(c => c) % AgentBuilderCopy.Mascots.Count];
        var look = AgentLooks.Of(key);
        return new(id, name, InboxAuthorKind.Agent, look.StyleId, look.Tone.ToString());
    }

    // Never in the way: without the agents, faces are picked from names.
    private async Task LooksAsync(string workspace, CancellationToken token)
    {
        if (agentStore is not { Available: true }) return;
        if (_agents.TryGetValue(workspace, out var known) && DateTimeOffset.UtcNow - known.At < LooksLast) return;
        try
        {
            var agents = await agentStore.ListAsync(token);
            if (string.Equals(api.Current?.CurrentWorkspaceId, workspace, StringComparison.Ordinal)) _agents[workspace] = (DateTimeOffset.UtcNow, agents);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException) { }
    }
    private static InboxConversationKey KeyOf(ConversationDto row) => new(row.ConnectionId, row.Sender);
    private static DateTimeOffset Utc(DateTime time) => new(time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime());
    private static string Path(InboxConversationKey key, string what) => $"api/conversations/{key.ConnectionId}/{what}?sender={Uri.EscapeDataString(key.Sender)}";
    private static string MessagesPath(InboxConversationKey key) => Path(key, "messages");

    private sealed record MessagePage(IReadOnlyList<InboxChatMessage> Messages, string? NextBefore, InboxAgentQuestion? Question);
    private sealed record ControlSnapshot(InboxAgentControl? Control, string Revision);
    private static string Revision(ConversationDto? row, InboxAgentControl? control) => row is null ? "none"
        : $"{control?.Revision}|{WindowEnds(row):O}";

    // The web's InboxContracts, the fields the phone reads.
    private sealed record ConversationDto(Guid ConnectionId, string Sender, string Name, string Preview, DateTime UpdatedAt)
    {
        public string? Channel { get; init; }
        public int? UnreadCount { get; init; }
        public DateTime? LastCustomerMessageAt { get; init; }
        public int? ReplyWindowHours { get; init; }
        public bool Pinned { get; init; }
        public bool MarkedUnread { get; init; }
        public string? AiState { get; init; }
        public PersonDto? AiAgent { get; init; }
        public PersonDto? Assignee { get; init; }
        public DateTime? ControlUntil { get; init; }
        public PersonDto? ChannelAgent { get; init; }
        public List<PersonDto>? ChannelAgents { get; init; }
        public List<PersonDto>? Agents { get; init; }
        public bool NeedsAnswer { get; init; }
        public ApprovalDto? PendingApproval { get; init; }
        public AttentionDto? Attention { get; init; }
    }
    private sealed record AttentionDto(string? ResponsiblePersonId, bool ReplyNeeded = false, string? HandoverTaskId = null);
    private sealed record PersonDto(string Id, string Name) { public bool IsMe { get; init; } }
    private sealed record ApprovalDto(string ApprovalId, string? Tool, string? Reason);
    private sealed record AnswerDto(bool AgentReplies);
    private sealed record ApprovalDecisionDto(string? Status);
    private sealed record ReplyAgentDto(string Id, string Name, string Status) { public string? Avatar { get; init; } public string? Question { get; init; } public string? Answer { get; init; } }
    private sealed record UnreadDto(int Total);
    private sealed record MarkReadDto(int ConversationUnread, int Total);
    private sealed record MessagePageDto(List<MessageDto> Messages, string? NextBefore);
    private sealed record MessageDto(string Id, string Text, bool Outgoing, string Status, DateTime ReceivedAt)
    {
        public string? Kind { get; init; }
        public PersonDto? Author { get; init; }
        public List<PersonDto>? AgentsInvolved { get; init; }
        public List<ReplyAgentDto>? Agents { get; init; }
        public AttachmentDto? Attachment { get; init; }
        public List<MediaDto>? Attachments { get; init; }
        public string? LearningStatus { get; init; }
        public QuoteDto? ReplyTo { get; init; }
    }
    private sealed record QuoteDto(string? Id, bool Outgoing, string? Text, string? Type);
    private sealed record MediaDto(string Kind, string? ContentType, string? FileName, long? SizeBytes, string? Url) { public string Status { get; init; } = "ready"; }
    private sealed record AttachmentDto(string Name, string? Type, string? Url);
    // The API's TaskQuestionResponse and TaskTeammateResponse, the fields the phone reads.
    private sealed record TaskQuestionDto(Guid Id, int TaskNumber, Guid? ConnectionId, string? Sender, string Text,
        InboxTaskPerson AskedBy, InboxTaskPerson AskedOf, int Revision, DateTime UpdatedAt, string? Answer, bool Closed);
    private sealed record TaskTeammateDto(string Id, string Name, string Role, bool CanReply);
}
