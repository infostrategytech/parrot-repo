using System.Diagnostics;
using Microsoft.Maui.ApplicationModel;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.PlatformServices;

/// <summary>Explicit foreground recording only; no speech service or network calls.</summary>
public sealed class NativeInboxVoiceCapture : IInboxVoiceCapture
{
    public async Task<IInboxVoiceRecording> StartAsync(CancellationToken token)
    {
        var permission = await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.Microphone>());
        token.ThrowIfCancellationRequested();
        if (permission != PermissionStatus.Granted) throw new InvalidOperationException("Microphone access wasn’t allowed. You can enable it in your phone settings or type a reply.");
        return await MainThread.InvokeOnMainThreadAsync<IInboxVoiceRecording>(() => new NativeRecording());
    }
    private sealed class NativeRecording : IInboxVoiceRecording
    {
        private readonly string _path = Path.Combine(FileSystem.CacheDirectory, "inbox-voice-" + Guid.NewGuid().ToString("N") + ".m4a");
        private readonly Stopwatch _clock = new();
        private bool _paused, _finished, _failed;
#if ANDROID
        private Android.Media.MediaRecorder? _recorder;
#elif IOS
        private AVFoundation.AVAudioRecorder? _recorder;
#endif
        public NativeRecording()
        {
            try
            {
#if ANDROID
#pragma warning disable CS0618 // API 24–30 require the parameterless constructor.
                _recorder = OperatingSystem.IsAndroidVersionAtLeast(31) ? new Android.Media.MediaRecorder(Platform.AppContext) : new Android.Media.MediaRecorder();
#pragma warning restore CS0618
                _recorder.SetAudioSource(Android.Media.AudioSource.Mic);
                _recorder.SetOutputFormat(Android.Media.OutputFormat.Mpeg4);
                _recorder.SetAudioEncoder(Android.Media.AudioEncoder.Aac);
                _recorder.SetAudioChannels(1); _recorder.SetAudioSamplingRate(44100); _recorder.SetAudioEncodingBitRate(64000);
                _recorder.SetMaxDuration((InboxVoiceRules.MaxSeconds + 5) * 1000);
                _recorder.SetMaxFileSize(InboxVoiceRules.MaxBytes);
                _recorder.SetOutputFile(_path);
                _recorder.Error += (_, _) => _failed = true;
                _recorder.Info += (_, _) => _failed = true; // OS duration/size limit: never pretend recording continues.
                _recorder.Prepare(); _recorder.Start();
#elif IOS
                var session = AVFoundation.AVAudioSession.SharedInstance();
                session.SetCategory(AVFoundation.AVAudioSession.CategoryRecord, out var categoryError);
                if (categoryError is not null || !session.SetActive(true, out var activeError)) throw new InvalidOperationException("The microphone is unavailable.");
                var settings = new AVFoundation.AudioSettings { Format = AudioToolbox.AudioFormatType.MPEG4AAC, SampleRate = 44100, NumberChannels = 1, EncoderAudioQuality = AVFoundation.AVAudioQuality.High };
                _recorder = AVFoundation.AVAudioRecorder.Create(Foundation.NSUrl.FromFilename(_path), settings, out var error);
                if (error is not null || _recorder is null) throw new InvalidOperationException("The microphone is unavailable.");
                _recorder.MeteringEnabled = true;
                if (!_recorder.PrepareToRecord() || !_recorder.Record()) throw new InvalidOperationException("Recording couldn’t start.");
#else
                throw new NotSupportedException("Voice recording is prepared for Android and iPhone.");
#endif
                _clock.Start();
            }
            catch { Release(); DeleteOwnedFile(); throw new InvalidOperationException("Recording couldn’t start. Check microphone access and try again."); }
        }
        public Task<InboxVoiceStatus> ReadAsync() => MainThread.InvokeOnMainThreadAsync(() => {
            double level = 0;
            if (!_finished && !_paused)
            {
#if ANDROID
                // The loudest moment since the last reading, on a decibel scale (-48 dB to -6 dB), so speech fills the wave as it
                // sounds rather than sitting low; silence stays near 0.
                try { var peak = _recorder?.MaxAmplitude ?? 0; level = peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak / 32767d) + 48) / 42, 0, 1); } catch { _failed = true; }
#elif IOS
                if (_recorder?.Recording != true) _failed = true;
                _recorder?.UpdateMeters(); level = Math.Clamp(Math.Pow(10, (_recorder?.AveragePower(0) ?? -80) / 30), 0, 1);
#endif
            }
            return new InboxVoiceStatus((int)_clock.Elapsed.TotalSeconds, level, _paused, _failed);
        });
        public Task PauseAsync() => MainThread.InvokeOnMainThreadAsync(() => {
            if (_finished || _paused) return;
#if ANDROID || IOS
            _recorder?.Pause();
#endif
            _clock.Stop(); _paused = true;
        });
        public Task ResumeAsync() => MainThread.InvokeOnMainThreadAsync(() => {
            if (_finished || !_paused) return;
#if ANDROID
            _recorder?.Resume();
#elif IOS
            if (_recorder?.Record() != true) throw new InvalidOperationException("Recording couldn’t resume.");
#endif
            _clock.Start(); _paused = false;
        });
        public async Task<InboxPendingAttachment> StopAsync(CancellationToken token)
        {
            var seconds = Math.Min(InboxVoiceRules.MaxSeconds, (int)_clock.Elapsed.TotalSeconds);
            await MainThread.InvokeOnMainThreadAsync(() => {
                if (_finished || _failed) throw new InvalidOperationException("Recording was interrupted.");
                _finished = true; _clock.Stop();
                try {
#if ANDROID || IOS
                    _recorder?.Stop();
#endif
                } finally { Release(); }
            });
            try
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(_path);
                if (!info.Exists || info.Length > InboxVoiceRules.MaxBytes) throw new InvalidOperationException("The recording is unavailable.");
                var bytes = await File.ReadAllBytesAsync(_path, token);
                var file = new InboxPendingAttachment("Voice message.m4a", "audio/mp4", bytes, seconds);
                if (InboxVoiceRules.Validate(file) is { } error) throw new InvalidOperationException(error);
                return file;
            }
            finally { DeleteOwnedFile(); }
        }
        private void Release()
        {
#if ANDROID
            try { _recorder?.Reset(); } catch { }
            _recorder?.Release(); _recorder?.Dispose(); _recorder = null;
#elif IOS
            _recorder?.Stop(); _recorder?.Dispose(); _recorder = null;
            AVFoundation.AVAudioSession.SharedInstance().SetActive(false, AVFoundation.AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
#endif
        }
        private void DeleteOwnedFile() { try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { } }
        public async ValueTask DisposeAsync()
        {
            await MainThread.InvokeOnMainThreadAsync(() => { if (!_finished) { _finished = true; _clock.Stop(); Release(); } });
            DeleteOwnedFile();
        }
    }
}
