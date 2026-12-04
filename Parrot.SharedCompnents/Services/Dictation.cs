namespace Parrot.SharedComponents.Services;

/// <summary>
/// Speaking instead of typing (designer, 24 November 2026: Knowledge's mic): the phone's own speech recogniser turns
/// what's said into words, live, and the words go into the box to check before they're sent. Nothing is recorded or
/// uploaded by the frontend; the recogniser is the phone's (as the web's voice note uses the browser's).
/// </summary>
public interface IDictation
{
    /// <summary>Whether this phone can turn speech into words; the mic shows only then.</summary>
    bool Available { get; }

    /// <summary>Asks for the microphone if needed, then starts listening. Throws InvalidOperationException, said plainly, if it can't.</summary>
    Task<IDictationSession> StartAsync(CancellationToken token);
}

/// <summary>Listening in progress: read what's been heard so far; stop to keep it, dispose to throw it away.</summary>
public interface IDictationSession : IAsyncDisposable
{
    Task<DictationStatus> ReadAsync();

    /// <summary>Stops listening and gives every word heard.</summary>
    Task<string> StopAsync(CancellationToken token);
}

/// <summary>What's been heard so far, the voice's level (0 to 1), how long, and a plain reason if listening stopped by itself.</summary>
public sealed record DictationStatus(string Text, double Level, int Seconds, string? Error = null);

public static class DictationRules
{
    /// <summary>Long enough for a paragraph; then it stops by itself, keeping what was heard.</summary>
    public const int MaxSeconds = 120;
}

/// <summary>No speech recogniser here: the mic doesn't show.</summary>
public sealed class UnavailableDictation : IDictation
{
    public bool Available => false;
    public Task<IDictationSession> StartAsync(CancellationToken token) => throw new NotSupportedException("Speaking isn't available on this device.");
}

/// <summary>
/// The browser preview's stand-in: a sentence "heard" a word at a time, so the listening state can be designed and
/// checked without a microphone. The phone uses its own recogniser.
/// </summary>
public sealed class PreviewDictation : IDictation
{
    public bool Available => true;
    public Task<IDictationSession> StartAsync(CancellationToken token) => Task.FromResult<IDictationSession>(new Session());

    private sealed class Session : IDictationSession
    {
        private static readonly string[] Words = "We're open Monday to Saturday, 9am to 6pm, and closed on Sundays.".Split(' ');
        private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;

        private TimeSpan Elapsed => DateTimeOffset.UtcNow - _started;
        // A short pause before the first word, as a person takes a breath.
        private int Heard => Math.Clamp((int)((Elapsed.TotalMilliseconds - 900) / 320), 0, Words.Length);

        public Task<DictationStatus> ReadAsync()
        {
            var heard = Heard;
            var talking = heard is > 0 && heard < Words.Length;
            var level = talking ? 0.35 + 0.45 * Math.Abs(Math.Sin(Elapsed.TotalMilliseconds / 130)) : 0.05;
            return Task.FromResult(new DictationStatus(string.Join(' ', Words.Take(heard)), level, (int)Elapsed.TotalSeconds));
        }

        public Task<string> StopAsync(CancellationToken token) => Task.FromResult(string.Join(' ', Words.Take(Heard)));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
