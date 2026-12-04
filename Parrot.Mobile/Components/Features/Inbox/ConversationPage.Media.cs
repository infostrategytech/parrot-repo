using Microsoft.JSInterop;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.DesignSystem.Mobile;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Shared;

namespace Parrot.Mobile.Components.Features.Inbox;

public partial class ConversationPage
{
    private MobileMessageComposer? _composer;
    private bool _toolsOpen, _exporting;
    private int _toolsGeneration;
    private MediaViewerItem? _viewer;
    private InboxMediaAttachment? _viewingFile;

    private async Task OpenComposerToolsAsync()
    {
        if (_draft is null || _draft.Sending) return;
        _toolsGeneration = _generation;
        if (_toolsOpen) { _toolsOpen = false; return; }
        await Device.HideKeyboardAsync();
        if (!_disposed && _toolsGeneration == _generation) { _takeoverOpen = false; _toolsOpen = true; }
    }
    private void AttachmentSelected(InboxPendingAttachment file)
    {
        if (_disposed || _toolsGeneration != _generation || _thread?.CanAttach != true) return;
        Session.SetAttachment(_workspace, _key, file); _toolsOpen = false;
    }
    private void RemoveAttachment() => Session.SetAttachment(_workspace, _key, null);
    private void RemoveFile(Guid id) => Session.RemoveAttachment(_workspace, _key, id);
    private void AttachmentsSelected(IReadOnlyList<InboxPendingAttachment> files)
    {
        if (_disposed || _toolsGeneration != _generation || _thread?.CanAttach != true) return;
        try { Session.SetAttachments(_workspace, _key, files); _toolsOpen = false; }
        catch (InvalidOperationException error) { Toasts.ShowError(error.Message); }
    }
    private async Task OpenAttachmentAsync(InboxChatMessage message, InboxMediaAttachment file)
    {
        if (_thread is null || _exporting) return;
        if (!file.IsImage) { await ExportAsync(file); return; }
        if (!file.CanPreview) return;
        var generation = _generation;
        await Device.HideKeyboardAsync();
        if (_disposed || generation != _generation) return;
        _viewingFile = file;
        var sender = message.Outgoing ? message.Author ?? "You" : _thread.Conversation.Name;
        _viewer = new(file.Url!, file.Name, sender, message.Outgoing ? "own-message" : $"{_key.ConnectionId}:{_key.Sender}", Initials.From(sender), message.ReceivedAt.ToLocalTime().ToString("d MMM, h:mm tt"));
    }
    private void CloseViewer() { _viewer = null; _viewingFile = null; }
    private Task SaveViewedAttachmentAsync() => _viewingFile is { } file ? ExportAsync(file) : Task.CompletedTask;
    private async Task ExportAsync(InboxMediaAttachment file)
    {
        if (_exporting) return;
        _exporting = true; var generation = _generation;
        try
        {
            var content = await MediaData.DownloadAsync(_workspace, _key, file.Id, _read!.Token);
            if (!_disposed && generation == _generation) await Device.ExportAsync(content, _read.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or JSException)
        { if (!_disposed && generation == _generation) Toasts.ShowError("This file couldn’t be opened. Refresh the conversation and try again."); }
        finally { _exporting = false; }
    }
}
