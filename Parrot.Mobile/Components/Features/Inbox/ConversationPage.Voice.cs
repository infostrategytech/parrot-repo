using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

public partial class ConversationPage
{

    private bool _voiceStarting;
    private IInboxVoiceRecording? _voice;
    private CancellationTokenSource? _voiceStart;
    private int _voiceGeneration, _voiceAttempt;
    private async Task StartVoiceAsync()
    {
        if (_disposed || _voiceStarting || _voice is not null || _draft is null || _draft.Sending || !string.IsNullOrWhiteSpace(_draft.Text) || _draft.Attachment is not null || _thread?.CanRecordVoice != true || _agent?.NeedsRefresh == true || _agent?.Control is { HumanReplyAllowed: false }) return;
        _toolsOpen = false; _voiceStarting = true;
        _voiceGeneration = _generation; var generation = _generation; var attempt = ++_voiceAttempt;
        _voiceStart?.Dispose(); _voiceStart = CancellationTokenSource.CreateLinkedTokenSource(_read!.Token);
        var token = _voiceStart.Token;
        try
        {
            await Device.HideKeyboardAsync();
            var recording = await VoiceCapture.StartAsync(token);
            if (_disposed || token.IsCancellationRequested || generation != _generation || attempt != _voiceAttempt) await recording.DisposeAsync();
            else _voice = recording;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or IOException or NotSupportedException)
        { if (!_disposed && generation == _generation && !token.IsCancellationRequested) Toasts.ShowError(error is InvalidOperationException ? error.Message : "Recording couldn’t start. Please try again."); }
        finally { if (generation == _generation && attempt == _voiceAttempt) _voiceStarting = false; }
    }
    private async Task VoiceFinishedAsync(InboxPendingAttachment file)
    {
        if (!_disposed && _voiceGeneration == _generation && _thread?.CanRecordVoice == true && _draft is { Sending: false, Attachment: null } && string.IsNullOrWhiteSpace(_draft.Text))
            Session.SetAttachment(_workspace, _key, file);
        await CancelVoiceAsync();
    }
    private async Task CancelVoiceAsync()
    {
        _voiceAttempt++; _voiceStart?.Cancel(); _voiceStarting = false;
        var recording = _voice; _voice = null;
        if (recording is not null) await recording.DisposeAsync();
    }
    private async Task VoiceErrorAsync(string error) { await CancelVoiceAsync(); if (!_disposed) Toasts.ShowError(error); }
    private void OnAppSuspended() => _ = InvokeAsync(async () =>
    {
        // Real live data pauses with the app and reconciles on return. Keep the subscription so the open chat
        // receives that signal without reopening, resetting the draft or jumping to the end.
        if (!LiveData.ResumesAutomatically) { StopLive(); _liveUnavailable = true; }
        await CancelVoiceAsync();
        if (!_disposed) StateHasChanged();
    });
}
