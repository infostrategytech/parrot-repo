namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>In-memory UI state only. No fixtures, device persistence, credentials or automatic background sends.</summary>
public sealed class InboxSession
{
    public event Action<string, int>? UnreadChanged;
    private readonly Dictionary<string, InboxQueueState> _queues = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Workspace, InboxConversationKey Key), InboxDraft> _drafts = [];
    private readonly Dictionary<(string Workspace, string Question), string> _questionAnswers = [];
    private readonly Dictionary<(string Workspace, InboxQuestionCommand Command), Guid> _questionRequests = [];
    public string QuestionAnswer(string workspace, string id) => _questionAnswers.GetValueOrDefault((workspace, id), "");
    public void SetQuestionAnswer(string workspace, string id, string text) => _questionAnswers[(workspace, id)] = text;
    public InboxQuestionCommand QuestionRequest(string workspace, InboxQuestionCommand command)
    {
        var key = (workspace, command with { RequestId = Guid.Empty });
        if (!_questionRequests.TryGetValue(key, out var id)) _questionRequests[key] = id = command.RequestId;
        return command with { RequestId = id };
    }
    public void ConfirmQuestionRequest(string workspace, InboxQuestionCommand command)
    { _questionRequests.Remove((workspace, command with { RequestId = Guid.Empty })); if (command.QuestionId is { } id) _questionAnswers.Remove((workspace, id)); }
    public InboxQueueState Queue(string workspace)
    {
        if (!_queues.TryGetValue(workspace, out var queue)) _queues[workspace] = queue = new();
        return queue;
    }
    public InboxDraft Draft(string workspace, InboxConversationKey key)
    {
        if (!_drafts.TryGetValue((workspace, key), out var draft)) _drafts[(workspace, key)] = draft = new();
        return draft;
    }
    public void SetAttachment(string workspace, InboxConversationKey key, InboxPendingAttachment? file)
    {
        var draft = Draft(workspace, key);
        if (draft.Sending) return;
        // Bound retained local selections on budget phones. Replacing one draft
        // does not count that draft twice; rejection preserves its existing file.
        const long maxDraftBytes = 32 * 1024 * 1024;
        var others = _drafts.Where(item => item.Key != (workspace, key)).Sum(item => item.Value.Bytes);
        if (file is not null && others + file.Content.Length > maxDraftBytes)
            throw new InvalidOperationException("You have several attachment drafts. Send or remove one before adding another file.");
        draft.Attachment = file; draft.More.Clear(); draft.PendingFile = null; draft.Pending = null; draft.Error = null;
    }
    /// <summary>
    /// Several photos picked together (designer, 14 November 2026): kept in the order picked and sent one after
    /// another, the caption going with the last. The first is the draft's Attachment; the rest wait in More.
    /// </summary>
    public void SetAttachments(string workspace, InboxConversationKey key, IReadOnlyList<InboxPendingAttachment> files)
    {
        if (files.Count == 0) return;
        var draft = Draft(workspace, key);
        if (draft.Sending) return;
        const long maxDraftBytes = 32 * 1024 * 1024;
        var others = _drafts.Where(item => item.Key != (workspace, key)).Sum(item => item.Value.Bytes);
        var mine = draft.Attachment?.IsVoice == true ? 0 : draft.Bytes;
        if (others + mine + files.Sum(file => (long)file.Content.Length) > maxDraftBytes)
            throw new InvalidOperationException("That’s a lot to send at once. Send these first, or pick fewer photos.");
        var keep = draft.Attachment is { IsVoice: false } current ? [current, .. draft.More] : new List<InboxPendingAttachment>();
        var all = keep.Concat(files).ToList();
        draft.Attachment = all[0]; draft.More.Clear(); draft.More.AddRange(all.Skip(1));
        draft.PendingFile = null; draft.Pending = null; draft.Error = null;
    }
    public void RemoveAttachment(string workspace, InboxConversationKey key, Guid selectionId)
    {
        var draft = Draft(workspace, key);
        if (draft.Sending) return;
        if (draft.Attachment?.SelectionId == selectionId)
        { draft.Attachment = draft.More.Count > 0 ? draft.More[0] : null; if (draft.More.Count > 0) draft.More.RemoveAt(0); }
        else draft.More.RemoveAll(file => file.SelectionId == selectionId);
        draft.PendingFile = null; draft.Error = null;
    }
    public void ApplyPage(string workspace, InboxQueuePage page, bool replace)
    {
        var queue = Queue(workspace);
        if (replace) queue.Items.Clear();
        foreach (var item in page.Items)
        {
            var existing = queue.Items.FindIndex(row => row.Key == item.Key);
            if (existing < 0) queue.Items.Add(item); else queue.Items[existing] = item;
        }
        queue.NextSkip = page.NextSkip;
        queue.Loaded = true;
    }
    public void ApplyRead(string workspace, InboxConversationKey key, InboxReadReceipt receipt)
    {
        var queue = Queue(workspace);
        var index = queue.Items.FindIndex(item => item.Key == key);
        if (index >= 0) queue.Items[index] = queue.Items[index] with { UnreadCount = receipt.ConversationUnread, MarkedUnread = false };
        UnreadChanged?.Invoke(workspace, receipt.TotalUnread);
    }
    /// <summary>Refresh the head without throwing away conversations the person already loaded by scrolling.</summary>
    public void ApplyLiveHead(string workspace, InboxQueuePage page, int firstPageSize)
    {
        var queue = Queue(workspace);
        if (!queue.Loaded || page.NextSkip is null || queue.Items.Count <= firstPageSize)
        { ApplyPage(workspace, page, replace: true); return; }
        var incoming = page.Items.Select(item => item.Key).ToHashSet();
        var tail = queue.Items.Where(item => !incoming.Contains(item.Key)).ToArray();
        queue.Items.Clear();
        queue.Items.AddRange(page.Items);
        queue.Items.AddRange(tail);
        queue.NextSkip = Math.Max(page.NextSkip.Value, queue.Items.Count);
    }
    /// <summary>Pin or unread mark changed (optimistically, or rolled back); the badge follows when the total is known.</summary>
    public void ApplyListMark(string workspace, InboxConversationKey key, bool? pinned = null, bool? markedUnread = null, int? totalUnread = null)
    {
        var queue = Queue(workspace);
        var index = queue.Items.FindIndex(item => item.Key == key);
        if (index >= 0) queue.Items[index] = queue.Items[index] with { Pinned = pinned ?? queue.Items[index].Pinned, MarkedUnread = markedUnread ?? queue.Items[index].MarkedUnread };
        if (totalUnread is { } total) UnreadChanged?.Invoke(workspace, total);
    }
    public void ApplyAgentControl(string workspace, InboxConversationKey key, InboxAgentControl? control, bool confirmed = true)
    {
        var queue = Queue(workspace);
        var index = queue.Items.FindIndex(item => item.Key == key);
        if (index >= 0) queue.Items[index] = queue.Items[index] with { AgentHint = InboxAgentQueueHint.From(control, confirmed) is { } hint ? hint with { Agent = queue.Items[index].AgentHint?.Agent } : null };
    }
    public void ApplyLiveMessage(string workspace, InboxConversationKey key, InboxChatMessage message)
    {
        var queue = Queue(workspace);
        var index = queue.Items.FindIndex(row => row.Key == key);
        if (index >= 0 && message.ReceivedAt >= queue.Items[index].UpdatedAt)
            queue.Items[index] = queue.Items[index] with { Preview = message.Text, UpdatedAt = message.ReceivedAt };
    }
    public async Task<InboxChatMessage?> SendAsync(IInboxData data, string workspace, InboxConversationKey key,
        CancellationToken cancellationToken)
    {
        var draft = Draft(workspace, key);
        if (draft.Sending) return null;
        var text = draft.Text.Trim();
        if (text.Length == 0 || text.Length > InboxTextReply.MaxLength) return null;
        var quote = draft.ReplyTo;
        var request = draft.Pending is { } previous && previous.Text == text && previous.ReplyToMessageId == quote?.Id
            ? previous : new InboxTextReply(Guid.NewGuid(), text) { ReplyToMessageId = quote?.Id };
        draft.Pending = request; draft.Sending = true; draft.Error = null;
        try
        {
            var message = await data.SendAsync(workspace, key, request, cancellationToken);
            // A late result may not clear text typed for another request.
            if (draft.Text.Trim() == request.Text) draft.Text = "";
            if (draft.ReplyTo == quote) draft.ReplyTo = null;
            draft.Pending = null;
            var queue = Queue(workspace);
            var index = queue.Items.FindIndex(row => row.Key == key);
            // Don't shuffle the queue under someone returning to a scrolled list.
            if (index >= 0) queue.Items[index] = queue.Items[index] with { Preview = message.Text, UpdatedAt = message.ReceivedAt };
            return message;
        }
        catch (OperationCanceledException)
        {
            draft.Error = "Sending wasn’t confirmed. Your message is still here. Retry to avoid sending it twice.";
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            draft.Error = "We couldn’t confirm sending. Your message is still here. Check your connection and retry.";
            return null;
        }
        finally { draft.Sending = false; }
    }
    public async Task<InboxChatMessage?> SendFileAsync(IInboxMediaData data, string workspace, InboxConversationKey key, CancellationToken token)
    {
        var draft = Draft(workspace, key);
        if (draft.Sending || draft.Attachment is not { } file) return null;
        draft.Error = InboxAttachmentRules.Validate(file);
        if (draft.Error is not null) return null;
        if (draft.Text.Length > InboxAttachmentRules.MaxCaptionLength) { draft.Error = "Captions can be up to 1,024 characters. Shorten your message or remove the attachment."; return null; }
        // With several photos, only the last one carries the caption.
        var caption = draft.More.Count > 0 || string.IsNullOrWhiteSpace(draft.Text) ? null : draft.Text.Trim();
        var quote = draft.ReplyTo;
        var request = draft.PendingFile is { } pending && pending.File.SelectionId == file.SelectionId && pending.Caption == caption && pending.ReplyToMessageId == quote?.Id
            ? pending : new InboxFileReply(Guid.NewGuid(), caption, file) { ReplyToMessageId = quote?.Id };
        draft.PendingFile = request; draft.Sending = true;
        try
        {
            var message = await data.SendAsync(workspace, key, request, token);
            if (draft.Attachment?.SelectionId == file.SelectionId)
            { draft.Attachment = draft.More.Count > 0 ? draft.More[0] : null; if (draft.More.Count > 0) draft.More.RemoveAt(0); }
            if (caption is not null && draft.Text.Trim() == caption) draft.Text = "";
            // Every photo in a batch quotes the selected message; retain it if a later file needs a retry.
            if (draft.Attachment is null && draft.ReplyTo == quote) draft.ReplyTo = null;
            draft.PendingFile = null; draft.Pending = null; draft.Error = null;
            var queue = Queue(workspace); var index = queue.Items.FindIndex(row => row.Key == key);
            if (index >= 0) queue.Items[index] = queue.Items[index] with { Preview = message.Text.Length > 0 ? message.Text : file.IsVoice ? "Voice message" : file.IsImage ? "Photo" : file.Name, UpdatedAt = message.ReceivedAt };
            return message;
        }
        catch (OperationCanceledException) { draft.Error = "Sending wasn’t confirmed. Your attachment and caption are still here. Retry safely."; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { draft.Error = "We couldn’t confirm sending. Your attachment and caption are safe. Try again."; }
        finally { draft.Sending = false; }
        return null;
    }
    /// <summary>Call on sign-out/access revocation once the real session is integrated.</summary>
    public void Clear() { _queues.Clear(); _drafts.Clear(); _questionAnswers.Clear(); _questionRequests.Clear(); }
}

public sealed class InboxQueueState
{
    public List<InboxQueueItem> Items { get; } = [];
    public int? NextSkip { get; internal set; }
    public bool Loaded { get; internal set; }
    public string Search { get; set; } = "";
    public bool UnreadOnly { get; set; }
    public bool NeedsYouOnly { get; set; }
    /// <summary>Filters (designer, 16 November 2026): one channel and one AI agent at most; null shows all.</summary>
    public string? Channel { get; set; }
    public string? Agent { get; set; }
    public int FilterCount => (Channel is null ? 0 : 1) + (Agent is null ? 0 : 1);
}

public sealed class InboxDraft
{
    public InboxMessageQuote? ReplyTo { get; set; }
    public string Text { get; set; } = "";
    public InboxTextReply? Pending { get; internal set; }
    public bool Sending { get; internal set; }
    public string? Error { get; internal set; }
    public InboxPendingAttachment? Attachment { get; set; }
    /// <summary>Photos picked together with <see cref="Attachment"/>, waiting their turn, in order.</summary>
    public List<InboxPendingAttachment> More { get; } = [];
    public InboxFileReply? PendingFile { get; internal set; }
    internal long Bytes => (Attachment?.Content.Length ?? 0) + More.Sum(file => (long)file.Content.Length);
    public IEnumerable<InboxPendingAttachment> All => Attachment is null ? [] : [Attachment, .. More];
}
