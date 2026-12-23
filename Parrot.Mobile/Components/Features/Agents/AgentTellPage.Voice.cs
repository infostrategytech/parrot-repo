using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.Components.Features.Agents;

/// <summary>
/// Talking to the agent on the real app (designer, 6 December 2026: "one of the most important parts"): the AI service's
/// live voice call, as the web's Talk to me. The real AI hears them and answers in its own voice (ElevenLabs, in the
/// app's page); what each side says lands in the chat as it's said. The voice bar is the demo's: its face shows whose
/// turn it is, mute stops it hearing, the keyboard and × end the call and leave the box ready. It starts quiet so the
/// agent speaks first. A form the AI sends comes up above the voice bar, as on the web: the call goes on, the microphone
/// off until it's approved (AI team, 23 December 2026).
/// </summary>
public partial class AgentTellPage
{
    [Inject] private AiVoiceInterop AiVoice { get; set; } = default!;

    // The agent speaks first after a silent moment; the microphone stays off until it has, or this long at most.
    private static readonly TimeSpan QuietStart = TimeSpan.FromSeconds(12);

    private AiConversation? _call;
    private DotNetObjectReference<AgentTellPage>? _self;
    // Bumped whenever a call ends or is abandoned, so one that finishes connecting late is ended at once.
    private int _callGeneration;
    private bool _callConnecting, _callSpeaking, _callOpening, _callAwaitingReply;
    // The microphone is off because a review form is open; the owner's own mute is _muted.
    private bool _callMutedForForm;

    private bool InCall => _call is not null || _callConnecting;

    // Whose turn, for the face and the words under it.
    private PresenceAvatarState CallFace => _callConnecting || _callOpening || (_callAwaitingReply && !_callSpeaking) ? PresenceAvatarState.Thinking
        : _callSpeaking ? PresenceAvatarState.Speaking
        : _muted || _callMutedForForm ? PresenceAvatarState.Idle
        : PresenceAvatarState.Listening;

    private string CallTitle => _callSpeaking ? "I'm talking"
        : _callConnecting || _callOpening ? "One moment…"
        : _callMutedForForm ? "Mic off · approve the form to carry on"
        : _muted ? "Muted · tap the mic to talk"
        : _callAwaitingReply ? "Thinking…"
        : "I'm listening";

    private async Task CallAsync()
    {
        if (_agent is not { } agent || InCall) return;
        Haptics.Play(MobileHaptic.Tick);
        _started = true;
        _voice = true;
        _typingOnce = false;
        _muted = false;
        _callConnecting = true;
        int generation = ++_callGeneration;
        StateHasChanged();
        try
        {
            AiVoiceSession session = await Orientation.StartVoiceAsync(agent.Id, _life.Token);
            if (generation != _callGeneration) return;
            _self ??= DotNetObjectReference.Create(this);
            _callOpening = true;
            _callAwaitingReply = true;
            // The voice's loudness goes onto the face in the voice bar and the light along the edges.
            List<ElementReference> lit = [];
            if (!string.IsNullOrEmpty(_voiceFace.Id)) lit.Add(_voiceFace);
            if (!string.IsNullOrEmpty(_aura.Id)) lit.Add(_aura);
            AiConversation call = await AiVoice.ConverseAsync(session, lit, _self,
                nameof(CallSaid), nameof(CallModeChanged), nameof(CallEnded), nameof(CallFailed), nameof(CallAlive), nameof(CallOpened), QuietStart);
            if (generation != _callGeneration) { await call.EndAsync(); return; }
            _call = call;
            await MuteWhileAskingAsync();
        }
        catch (MobileAgentSaveException ex) { CallOver(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            CallOver("We couldn't start the voice chat. Check your connection and try again, or type instead.");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            // The microphone refused or busy, or the voice player didn't load.
            CallOver("The voice chat couldn't start. Check yára can use the microphone in your phone's settings, or type instead.");
        }
        finally
        {
            _callConnecting = false;
            if (!_life.IsCancellationRequested) StateHasChanged();
        }
    }

    [JSInvokable]
    public Task CallSaid(string who, string text) => InvokeAsync(() =>
    {
        // "..." is the provider's report of a silence, not something they said.
        if (!InCall || string.IsNullOrWhiteSpace(text) || (who == "user" && text.Trim() == "...")) return;
        if (who == "user") _messages.Add(new Message(Who.Owner, text.Trim(), ++_key));
        else Say(text.Trim());
        // Said aloud already, by the call: the phone's own voice never says it again.
        _spokenUpTo = _key;
        _callAwaitingReply = who == "user";
        _scroll = true;
        StateHasChanged();
    });

    [JSInvokable]
    public Task CallModeChanged(string mode) => InvokeAsync(() =>
    {
        if (!InCall) return;
        _callSpeaking = mode == "speaking";
        if (_callSpeaking) _callAwaitingReply = false;
        StateHasChanged();
    });

    // The microphone is on: the agent has said its first words, or took too long to.
    [JSInvokable]
    public Task CallOpened() => InvokeAsync(async () =>
    {
        if (!InCall) return;
        _callOpening = false;
        _callAwaitingReply = false;
        await MuteWhileAskingAsync();
        StateHasChanged();
    });

    // Ended from the other side: the AI finished, the link expired, the connection dropped.
    [JSInvokable]
    public Task CallEnded(string reason) => InvokeAsync(() =>
    {
        if (!InCall) return;
        CallOver("The voice chat ended. Tap Talk to carry on, or type.");
        StateHasChanged();
    });

    [JSInvokable]
    public Task CallFailed(string message) => InvokeAsync(() =>
    {
        if (!InCall) return;
        Toasts.ShowError("Something went wrong with the voice chat. Tap Talk to try again.");
        StateHasChanged();
    });

    // Asked by the page every few seconds: false once the call was ended here, so it always closes.
    [JSInvokable]
    public bool CallAlive() => InCall && !_life.IsCancellationRequested;

    // The mic button is off while a form holds the microphone off.
    private async Task MuteCallAsync()
    {
        if (_call is not { } call || _callMutedForForm) return;
        _muted = !_muted;
        Haptics.Play(_muted ? MobileHaptic.Off : MobileHaptic.On);
        await call.SetMutedAsync(_muted);
        StateHasChanged();
    }

    private async Task MuteWhileAskingAsync()
    {
        if (_call is not { } call) return;
        bool formOpen = OrientationAsking is not null;
        if (OrientationCallMicrophone.Change(formOpen, _callMutedForForm, _muted, _callOpening) is not { } muted) return;
        _callMutedForForm = formOpen;
        await call.SetMutedAsync(muted);
    }

    // Over: back to the box, what was said kept; a form still open takes the box's place.
    private void CallOver(string? notice)
    {
        _callGeneration++;
        _call = null;
        _callConnecting = _callSpeaking = _callOpening = _callAwaitingReply = false;
        _voice = false;
        _muted = _callMutedForForm = false;
        _phase = OrientationAsking is not null ? Phase.Asking : Phase.Idle;
        if (notice is not null) Toasts.Show(notice);
    }

    private async Task EndCallAsync()
    {
        AiConversation? call = _call;
        bool wasOn = InCall;
        CallOver(null);
        if (call is not null) await call.EndAsync();
        if (wasOn) _self?.Dispose();
        if (wasOn) _self = null;
    }
}
