using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Browser host only. File selection is the shared InputFile control, not a fake native picker.</summary>
public sealed class BrowserInboxAttachmentDevice(IJSRuntime js) : IInboxAttachmentDevice
{
    public bool UsesNativePicker => false;
    public Task<InboxPendingAttachment?> PickAsync(InboxFileSource source, CancellationToken token) => throw new NotSupportedException();
    public async Task HideKeyboardAsync()
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/Parrot.SharedComponents/js/mobile-inbox-media.js");
        await module.InvokeVoidAsync("blurField");
    }
    public async Task ExportAsync(InboxFileContent file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/Parrot.SharedComponents/js/mobile-inbox-media.js");
        await module.InvokeVoidAsync("download", file.Content.ToArray(), file.ContentType, file.Name);
    }
}
