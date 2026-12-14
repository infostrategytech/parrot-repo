using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

public partial class ConversationPage
{
    private InboxCustomerDetails? _customer;
    private readonly List<InboxCustomerMedia> _customerMedia = [];
    private InboxCustomerMedia? _pendingCustomerMedia;
    private bool _customerLoading, _customerMediaLoading, _customerMediaLoaded, _notesLoading;
    private string? _customerError, _customerMediaError, _customerMediaBefore, _notesError, _jumpTo;
    private bool _focusReply, _jumpLoading, _waitingReplySheetClose;
    private ThreadSheet _customerParent;

    private void ResetCustomerContext()
    {
        _panel = _panelFrom = _customerParent = ThreadSheet.None;
        _messageActionsOpen = false; ResetTasks();
        _customer = null; _customerMedia.Clear(); _notes.Clear();
        _noteToDelete = null; _deletingNote = false;
        _pendingCustomerMedia = null; _customerMediaBefore = _customerError = _customerMediaError = _notesError = _jumpTo = null;
        _customerLoading = _customerMediaLoading = _customerMediaLoaded = _notesLoading = _focusReply = _jumpLoading = _waitingReplySheetClose = false;
    }
    private async Task LoadCustomerAsync()
    {
        if (_thread is null || _customerLoading) return;
        var generation = _generation; _customerLoading = true; _customerError = null;
        try
        {
            var details = await CustomerData.ReadAsync(_workspace, _key, _read!.Token);
            if (!_disposed && generation == _generation) _customer = details;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed && generation == _generation) _customerError = "Customer details couldn't load. Try again."; }
        finally { if (!_disposed && generation == _generation) { _customerLoading = false; StateHasChanged(); } }
    }
    private async Task LoadCustomerMediaAsync(bool reset)
    {
        if (_thread is null || _customerMediaLoading) return;
        var generation = _generation; _customerMediaLoading = true; _customerMediaError = null;
        try
        {
            var page = await CustomerData.MediaAsync(_workspace, _key, reset ? null : _customerMediaBefore, _read!.Token);
            if (_disposed || generation != _generation) return;
            if (reset) _customerMedia.Clear();
            foreach (var item in page.Items)
                if (!_customerMedia.Any(existing => existing.Message.Id == item.Message.Id && existing.File.Id == item.File.Id)) _customerMedia.Add(item);
            _customerMediaBefore = page.NextBefore; _customerMediaLoaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed && generation == _generation) _customerMediaError = "Shared media couldn't load. Try again."; }
        finally { if (!_disposed && generation == _generation) { _customerMediaLoading = false; StateHasChanged(); } }
    }
    private void CustomerView(ThreadSheet view)
    {
        _customerParent = _panelFrom; _panelFrom = ThreadSheet.Customer; _panel = view;
    }
    private async Task CopyCustomerValueAsync(string value)
    {
        if (_module is null) return;
        if (!await _module.InvokeAsync<bool>("copyText", value)) Toasts.Show("Couldn't copy. Try again.", ToastStatus.Info);
        else if (!await _module.InvokeAsync<bool>("systemConfirmsCopy")) Toasts.Show("Copied", ToastStatus.Info);
    }
    private async Task OpenPlatformAsync()
    {
        if (_customer?.PlatformLink is not { IsSafe: true } link) return;
        try { if (!await PlatformNavigation.OpenAsync(link, _read!.Token)) Toasts.ShowError($"Couldn't open {link.Platform}. Try again."); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JSException)
        { Toasts.ShowError($"Couldn't open {link.Platform}. An app or browser may not be available."); }
    }
    // The channel's reply window (designer, 16 November 2026): closed, the reply box gives way to a card with a way to
    // continue in the customer's own app. Replies, quotes and voice all wait until the customer writes again.
    private bool ReplyWindowClosed => _thread?.ReplyWindowEndsAt is { } ends && ends <= DateTimeOffset.UtcNow;
    private InboxPlatformLink? WindowLink => _customer?.PlatformLink is { IsSafe: true } known ? known
        : _thread is { } thread && InboxPlatformLink.For(thread.Conversation.Channel, thread.Conversation.Key.Sender) is { IsSafe: true } link ? link : null;
    private string WindowPlatform => WindowLink?.Platform ?? _thread?.Conversation.Channel switch { "whatsapp" => "WhatsApp", "facebook" => "Messenger", "instagram" => "Instagram", "tiktok" => "TikTok", _ => "the channel" };
    private void ReplyWindowJustClosed() { _takeoverOpen = false; _returnOpen = false; _toolsOpen = false; StateHasChanged(); }
    // "Open task" in the header (as the web's): any task of this customer's that isn't done or cancelled, at any stage.
    private bool HasOpenTask => _customer?.Tasks.Any(task => task.Status is not ("Done" or "Cancelled") && task.Kind != "Question") == true;
    private async Task OpenWindowLinkAsync()
    {
        if (WindowLink is not { } link) return;
        try { if (!await PlatformNavigation.OpenAsync(link, _read!.Token)) Toasts.ShowError($"Couldn't open {link.Platform}. Try again."); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JSException)
        { Toasts.ShowError($"Couldn't open {link.Platform}. An app or browser may not be available."); }
    }
    // Correct for next time: only the agent's own sent replies, once, and only while an agent is attached.
    private InboxChatMessage? _correcting;
    private string _correction = "";
    private bool CanCorrectHeld => _held is { Outgoing: true, KnowledgeUpdated: false, Identity.Kind: InboxAuthorKind.Agent } held
        && held.Status != "failed" && _agent?.Control is { CanCorrectMessages: true } && _agent.Busy != true;
    private void OpenCorrection()
    {
        if (!CanCorrectHeld) return;
        _correcting = _held; _correction = ""; _messageActionsOpen = false;
        OpenAgentSheet("correct");
    }
    private void OpenCustomerMedia(InboxCustomerMedia item) { _pendingCustomerMedia = item; ClosePanel(); }
    private async Task PanelClosedAsync()
    {
        _waitingReplySheetClose = false;
        if (_pendingCustomerMedia is { } item) { _pendingCustomerMedia = null; await OpenAttachmentAsync(item.Message, item.File); }
        if (_focusReply) StateHasChanged();
    }
    private Task ReplyToHeldAsync() => _held is null ? Task.CompletedTask : SelectReplyAsync(_held.Id);
    [JSInvokable] public Task MessageReplyRequested(string id) => InvokeAsync(() => SelectReplyAsync(id));
    private async Task SelectReplyAsync(string id)
    {
        if (_thread is not { CanReply: true, CanQuote: true } || _draft is null || _draft.Sending || _voice is not null || _voiceStarting) return;
        var message = _messages.FirstOrDefault(item => item.Id == id); if (message is null) return;
        _draft.ReplyTo = InboxMessageQuote.From(message, _thread.Conversation.Name);
        _toolsOpen = false; _messageActionsOpen = false; _waitingReplySheetClose = _panel != ThreadSheet.None; ClosePanel(); _focusReply = true;
        if (_agent?.Control is { HumanReplyAllowed: false } || _agent?.NeedsRefresh == true)
        {
            _takeoverOpen = true; _composerGrows = true;
            Toasts.Show("Reply selected. Take over to send it.", ToastStatus.Info);
        }
        else if (_composer is not null && !_waitingReplySheetClose) await _composer.FocusAsync();
        StateHasChanged();
    }
    private void CancelReply() { if (_draft is { Sending: false }) _draft.ReplyTo = null; }
    /// <summary>The message a search result opened the chat at, jumped to once the thread is drawn.</summary>
    private string? _searchJump;
    private async Task JumpToQuoteAsync(string id)
    {
        if (_binding is null || _jumpLoading) return;
        var generation = _generation; _jumpLoading = true;
        try
        {
            // Bounded history lookup. Missing/deleted originals never create an endless pagination loop.
            for (var pageNumber = 0; !_messages.Any(message => message.Id == id) && _before is not null && pageNumber < 5; pageNumber++)
            {
                var cursor = _before;
                var page = await Data.ReadAsync(_workspace, _key, cursor, _read!.Token);
                if (_disposed || generation != _generation) return;
                var ids = _messages.Select(message => message.Id).ToHashSet();
                _messages.InsertRange(0, page.Messages.Where(message => ids.Add(message.Id)).OrderBy(message => message.ReceivedAt));
                _before = page.NextBefore;
                if (_before == cursor) break;
            }
            if (_messages.Any(message => message.Id == id)) { _latest = false; _jumpTo = id; StateHasChanged(); }
            else Toasts.Show("The original message isn't available in this history.", ToastStatus.Info);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { if (!_disposed && generation == _generation) Toasts.ShowError("Couldn't open the original message. Try again."); }
        finally { if (generation == _generation) _jumpLoading = false; }
    }
}
