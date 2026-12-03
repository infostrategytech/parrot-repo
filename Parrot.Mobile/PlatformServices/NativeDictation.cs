using System.Diagnostics;
using Microsoft.Maui.ApplicationModel;
using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// Speech to words with the phone's own recogniser (Android's SpeechRecognizer): live words while speaking, and it keeps
/// listening through pauses until Done. Nothing is recorded or kept by the app. iPhone: not yet (its recogniser needs a
/// Mac to build and test), so the mic doesn't show there.
/// </summary>
public sealed class NativeDictation : IDictation
{
#if ANDROID
    public bool Available => Android.Speech.SpeechRecognizer.IsRecognitionAvailable(Platform.AppContext);
#else
    public bool Available => false;
#endif

    public async Task<IDictationSession> StartAsync(CancellationToken token)
    {
#if ANDROID
        var permission = await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.Microphone>());
        token.ThrowIfCancellationRequested();
        if (permission != PermissionStatus.Granted) throw new InvalidOperationException("Microphone access wasn't allowed. You can turn it on in your phone's settings, or type it.");
        return await MainThread.InvokeOnMainThreadAsync<IDictationSession>(() => new AndroidSession());
#else
        await Task.CompletedTask;
        throw new NotSupportedException("Speaking isn't available on this device yet.");
#endif
    }

#if ANDROID
    private sealed class AndroidSession : IDictationSession
    {
        private readonly object _gate = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Android.Speech.SpeechRecognizer _recognizer;
        private readonly Android.Content.Intent _intent;
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string _kept = "", _partial = "";
        private double _level;
        private string? _error;
        private bool _stopping, _closed;

        public AndroidSession()
        {
            _recognizer = Android.Speech.SpeechRecognizer.CreateSpeechRecognizer(Platform.AppContext)
                ?? throw new InvalidOperationException("Speaking isn't available on this phone. Type it instead.");
            _recognizer.SetRecognitionListener(new Listener(this));
            _intent = new Android.Content.Intent(Android.Speech.RecognizerIntent.ActionRecognizeSpeech);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraLanguageModel, Android.Speech.RecognizerIntent.LanguageModelFreeForm);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraPartialResults, true);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraMaxResults, 1);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraCallingPackage, Platform.AppContext.PackageName);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraLanguage, Java.Util.Locale.Default.ToLanguageTag());
            // Room to think between sentences before it decides you've finished.
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraSpeechInputCompleteSilenceLengthMillis, 3000L);
            _intent.PutExtra(Android.Speech.RecognizerIntent.ExtraSpeechInputPossiblyCompleteSilenceLengthMillis, 3000L);
            _recognizer.StartListening(_intent);
        }

        public Task<DictationStatus> ReadAsync()
        {
            lock (_gate) return Task.FromResult(new DictationStatus(Join(_kept, _partial), _level, (int)_clock.Elapsed.TotalSeconds, _error));
        }

        public async Task<string> StopAsync(CancellationToken token)
        {
            lock (_gate) { if (_closed) return Join(_kept, _partial); _stopping = true; }
            await MainThread.InvokeOnMainThreadAsync(() => _recognizer.StopListening());
            // The last words arrive just after stopping; wait a moment for them, never long.
            await Task.WhenAny(_finished.Task, Task.Delay(1500, token));
            string words;
            lock (_gate) words = Join(_kept, _partial);
            await DisposeAsync();
            return words;
        }

        public async ValueTask DisposeAsync()
        {
            lock (_gate) { if (_closed) return; _closed = true; _stopping = true; }
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                try { _recognizer.Cancel(); } catch (Java.Lang.Exception) { }
                _recognizer.Destroy();
                _recognizer.Dispose();
                _intent.Dispose();
            });
        }

        private static string Join(string kept, string partial) => string.Join(' ', new[] { kept, partial }.Where(part => part.Length > 0)).Trim();

        private static string First(Android.OS.Bundle? bundle) =>
            bundle?.GetStringArrayList(Android.Speech.SpeechRecognizer.ResultsRecognition) is { Count: > 0 } heard ? heard[0]?.Trim() ?? "" : "";

        private void Partial(Android.OS.Bundle? bundle)
        {
            var words = First(bundle);
            if (words.Length > 0) lock (_gate) _partial = words;
        }

        // A sentence finished: keep it, and listen for the next unless Done was tapped.
        private void Results(Android.OS.Bundle? bundle)
        {
            var words = First(bundle);
            bool again;
            lock (_gate)
            {
                _kept = Join(_kept, words.Length > 0 ? words : _partial);
                _partial = "";
                again = !_stopping;
            }
            if (again) Restart(); else _finished.TrySetResult();
        }

        private void Failed(Android.Speech.SpeechRecognizerError error)
        {
            bool again;
            lock (_gate)
            {
                // Done was tapped, or nothing more was said: keep what was heard.
                if (_stopping) { _finished.TrySetResult(); return; }
                again = error is Android.Speech.SpeechRecognizerError.NoMatch or Android.Speech.SpeechRecognizerError.SpeechTimeout;
                if (!again)
                {
                    _kept = Join(_kept, _partial); _partial = "";
                    _error = error switch
                    {
                        Android.Speech.SpeechRecognizerError.InsufficientPermissions => "Microphone access wasn't allowed. You can turn it on in your phone's settings, or type it.",
                        Android.Speech.SpeechRecognizerError.Network or Android.Speech.SpeechRecognizerError.NetworkTimeout or Android.Speech.SpeechRecognizerError.Server => "Speaking needs a connection. Check it and try again, or type it.",
                        Android.Speech.SpeechRecognizerError.RecognizerBusy => "The microphone is busy. Try again in a moment, or type it.",
                        _ => "Listening stopped. Try again, or type it.",
                    };
                }
            }
            if (again) Restart();
        }

        private void Restart()
        {
            lock (_gate) if (_closed || _stopping) return;
            try { _recognizer.StartListening(_intent); }
            catch (Java.Lang.Exception) { lock (_gate) _error = "Listening stopped. Try again, or type it."; }
        }

        private void Level(float rms) { lock (_gate) _level = Math.Clamp((rms + 2) / 12d, 0, 1); }

        private sealed class Listener(AndroidSession owner) : Java.Lang.Object, Android.Speech.IRecognitionListener
        {
            public void OnBeginningOfSpeech() { }
            public void OnBufferReceived(byte[]? buffer) { }
            public void OnEndOfSpeech() => owner.Level(-2);
            public void OnError(Android.Speech.SpeechRecognizerError error) => owner.Failed(error);
            public void OnEvent(int eventType, Android.OS.Bundle? @params) { }
            public void OnPartialResults(Android.OS.Bundle? partialResults) => owner.Partial(partialResults);
            public void OnReadyForSpeech(Android.OS.Bundle? @params) { }
            public void OnResults(Android.OS.Bundle? results) => owner.Results(results);
            public void OnRmsChanged(float rmsdB) => owner.Level(rmsdB);
        }
    }
#endif
}
