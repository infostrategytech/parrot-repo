using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

public partial class ConversationPage
{
    private CancellationTokenSource? _liveRead;
    private InboxAgentActivity? _activity;
    private bool _liveUnavailable;
    private bool _liveMarkRead;
    private bool ShowActivity => !_liveUnavailable && _agent is { Busy: false, NeedsRefresh: false } &&
        _activity?.VisibleFor(_agent.Control, DateTimeOffset.UtcNow) == true;

    private void StopLive()
    {
        _liveRead?.Cancel(); _liveRead?.Dispose(); _liveRead = null; _activity = null; _liveMarkRead = false;
    }
    private void StartLive()
    {
        StopLive();
        if (_disposed || _read is null) return;
        _liveUnavailable = false;
        _liveRead = CancellationTokenSource.CreateLinkedTokenSource(_read.Token);
        _ = ObserveLiveAsync(_generation, _workspace, _key, _liveRead.Token);
    }
    private async Task ObserveLiveAsync(int generation, string workspace, InboxConversationKey key, CancellationToken token)
    {
        long sequence = 0;
        try
        {
            await foreach (var update in LiveData.WatchAsync(workspace, key, token))
            {
                if (token.IsCancellationRequested || _disposed || generation != _generation) return;
                if (update.Sequence <= sequence) continue;
                sequence = update.Sequence;
                await InvokeAsync(() => {
                    if (token.IsCancellationRequested || _disposed || generation != _generation) return;
                    _activity = update.Activity;
                    if (update.Message is { } message)
                    {
                        var index = _messages.FindIndex(existing => existing.Id == message.Id);
                        if (index < 0) _messages.Add(message); else _messages[index] = message;
                        if (update.NewIncoming && !FromOverviewConcept) _liveMarkRead = true;
                        if (message.Attachments?.Count > 0) _customerMediaLoaded = false;
                        Session.ApplyLiveMessage(workspace, key, message);
                        // The existing scroll keeper follows only if already at the bottom.
                        // Never set _latest here: reading earlier messages must stay undisturbed.
                    }
                    StateHasChanged();
                });
                if (update.Activity is { } activity) _ = ExpireActivityAsync(activity, generation, token);
                if (update.RequiresControlRefresh)
                {
                    await InvokeAsync(async () =>
                    {
                        if (token.IsCancellationRequested || _disposed || generation != _generation) return;
                        if (update.FreshThread is not { } fresh)
                        {
                            await RefreshControlAsync();
                        }
                        else if (_agent is { Busy: false } agent)
                        {
                            var previous = agent.Control;
                            _thread = fresh;
                            agent.Apply(fresh.AgentControl);
                            Session.ApplyAgentControl(workspace, key, fresh.AgentControl);
                            if (fresh.AgentControl is { HumanReplyAllowed: false }) await CancelVoiceAsync();
                            if (_agentSheetOpen && (previous?.Question?.Id != fresh.AgentControl?.Question?.Id ||
                                previous?.Approval?.Id != fresh.AgentControl?.Approval?.Id)) _agentSheetOpen = false;
                        }
                        StateHasChanged();
                    });
                    if (update.FreshThread is null) return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            if (!token.IsCancellationRequested && !_disposed && generation == _generation)
                await InvokeAsync(() => { _liveUnavailable = true; _activity = null; StateHasChanged(); });
        }
        finally
        {
            if (!token.IsCancellationRequested && !_disposed && generation == _generation)
                await InvokeAsync(() => { _activity = null; StateHasChanged(); });
        }
    }
    private async Task ExpireActivityAsync(InboxAgentActivity activity, int generation, CancellationToken token)
    {
        var delay = activity.ExpiresAt - DateTimeOffset.UtcNow;
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay, token);
            if (!token.IsCancellationRequested && !_disposed && generation == _generation)
                await InvokeAsync(() => { if (_activity == activity) { _activity = null; StateHasChanged(); } });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
