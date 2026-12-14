using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// "Not sent · Try again" (designer, 9 December 2026): a reply the channel turned down is sent again as a fresh copy, as
/// WhatsApp does: its words, photo or voice note (from the copy the server kept) and its quote go through the usual send,
/// with the same checks. Once the copy has an answer from the server, this phone stops showing the one that failed, so
/// the message seems to move to the end and go. The server keeps both; the web still shows the failed one.
/// </summary>
public partial class ConversationPage
{
    private const int ResentKept = 300;
    private readonly HashSet<string> _retrying = [];
    private HashSet<string>? _resent;
    private string ResentKey => $"inbox.resent.{_workspace}";

    private HashSet<string> Resent
    {
        get
        {
            if (_resent is not null) return _resent;
            try { _resent = System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(Preferences.Default.Get(ResentKey, "[]")) ?? []; }
            catch (Exception) { _resent = []; }
            return _resent;
        }
    }

    private bool WasResent(InboxChatMessage message) => message.Status == "failed" && Resent.Contains(message.Id);

    private void RememberResent(string id)
    {
        Resent.Add(id);
        // Only the newest few hundred: an old failed reply that shows again is harmless.
        var kept = Resent.Count > ResentKept ? Resent.Skip(Resent.Count - ResentKept).ToHashSet() : Resent;
        _resent = kept;
        try { Preferences.Default.Set(ResentKey, System.Text.Json.JsonSerializer.Serialize(kept)); }
        catch (Exception) { /* Shown again next time the app opens; nothing is lost. */ }
    }

    private bool CanRetry(InboxChatMessage message) => message.Outgoing && message.Status == "failed" && !_retrying.Contains(message.Id);

    private async Task RetryAsync(InboxChatMessage failed)
    {
        if (_thread is null || _draft is null || _draft.Sending || !_retrying.Add(failed.Id)) return;
        try
        {
            if (!_thread.CanReply) { Toasts.ShowError(_thread.ReplyRestriction ?? "Replies aren’t available for this conversation right now."); return; }
            if (ReplyWindowClosed) { Toasts.ShowError("The reply window has closed, so this can’t be sent again."); return; }
            if (_agent?.Control is { HumanReplyAllowed: false }) { Toasts.ShowError("Take over to send this again."); return; }
            // The box is the send's own; what someone is writing isn't swapped out.
            if (_draft.Text.Trim().Length > 0 || _draft.Attachment is not null) { Toasts.ShowError("Send or clear your message first, then try again."); return; }

            var key = _key; var generation = _generation;
            InboxPendingAttachment? file = null;
            if (failed.Attachments is [var attachment, ..])
            {
                try
                {
                    var content = await MediaData.DownloadAsync(_workspace, key, attachment.Id, _read!.Token);
                    if (_disposed || generation != _generation) return;
                    file = new InboxPendingAttachment(content.Name, content.ContentType, content.Content.ToArray(),
                        attachment.IsVoice ? Math.Max(1, attachment.VoiceSeconds ?? 1) : null);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
                { Toasts.ShowError("This message couldn’t be loaded to send again."); return; }
            }
            else if (string.IsNullOrWhiteSpace(failed.Text)) return;

            _draft.Text = failed.Text;
            _draft.ReplyTo = failed.ReplyTo;
            _draft.Attachment = file;
            var before = _messages.Count;
            await SendAsync();
            if (_disposed || generation != _generation) return;
            // A copy reached the server (sent, or turned down again and showing its own Try again): the failed one goes.
            if (file is null ? _draft.Text.Length == 0 && _draft.Error is null : _draft.Attachment is null)
            {
                RememberResent(failed.Id);
                _latest = true;
            }
            else if (_messages.Count == before && _draft.Error is null)
            {
                // The send stopped before the network (a check failed): leave the box as it was.
                _draft.Text = ""; _draft.ReplyTo = null; _draft.Attachment = null;
            }
        }
        finally { _retrying.Remove(failed.Id); StateHasChanged(); }
    }
}
