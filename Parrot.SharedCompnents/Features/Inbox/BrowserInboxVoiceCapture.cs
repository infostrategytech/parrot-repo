using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Features.Inbox;

public sealed class BrowserInboxVoiceCapture(IJSRuntime js) : IInboxVoiceCapture
{
    public async Task<IInboxVoiceRecording> StartAsync(CancellationToken token)
    {
        var module = await js.InvokeAsync<IJSObjectReference>("import", token, "./_content/Parrot.SharedComponents/js/mobile-inbox-voice.js");
        try { var recording = await module.InvokeAsync<IJSObjectReference>("start", token); return new BrowserRecording(module, recording); }
        catch { await module.DisposeAsync(); throw new InvalidOperationException("Microphone access is unavailable. Allow access or type a reply."); }
    }
    private sealed class BrowserRecording(IJSObjectReference module, IJSObjectReference recording) : IInboxVoiceRecording
    {
        private bool _disposed;
        public Task<InboxVoiceStatus> ReadAsync() => recording.InvokeAsync<InboxVoiceStatus>("status").AsTask();
        public Task PauseAsync() => recording.InvokeVoidAsync("pause").AsTask();
        public Task ResumeAsync() => recording.InvokeVoidAsync("resume").AsTask();
        public async Task<InboxPendingAttachment> StopAsync(CancellationToken token)
        {
            var status = await ReadAsync(); var type = await recording.InvokeAsync<string>("format");
            await using var reference = await recording.InvokeAsync<IJSStreamReference>("stop", token);
            await using var stream = await reference.OpenReadStreamAsync(InboxVoiceRules.MaxBytes, token);
            using var bytes = new MemoryStream(); await stream.CopyToAsync(bytes, token);
            var file = new InboxPendingAttachment(type == "audio/mp4" ? "Voice message.m4a" : "Voice message.webm", type, bytes.ToArray(), status.Seconds);
            if (InboxVoiceRules.Validate(file) is { } error) throw new InvalidOperationException(error);
            return file;
        }
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return; _disposed = true;
            try { await recording.InvokeVoidAsync("cancel"); await recording.DisposeAsync(); await module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}
