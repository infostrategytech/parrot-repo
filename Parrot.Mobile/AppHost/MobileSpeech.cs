namespace Parrot.Mobile.AppHost;

/// <summary>
/// The agent's voice (designer, 30 November 2026: "speak to the agent", as on the web): its lines said aloud while the
/// owner is talking to it, in the phone's own voice. Finishes when the line has been said, or at once when cancelled
/// (the owner switched to typing, or left).
/// </summary>
public interface IMobileSpeech
{
    /// <summary>Whether lines can be said aloud here; without it, talking still works, the agent's lines are read.</summary>
    bool Available { get; }

    Task SpeakAsync(string text, CancellationToken token);
}

/// <summary>No voice: the lines are only read.</summary>
public sealed class SilentMobileSpeech : IMobileSpeech
{
    public bool Available => false;
    public Task SpeakAsync(string text, CancellationToken token) => Task.CompletedTask;
}

/// <summary>
/// The browser preview's stand-in: as long as saying the line would take (about a third of a second a word), so the
/// turn-taking can be seen and checked without a speaker. The phone uses its own text-to-speech.
/// </summary>
public sealed class PacedMobileSpeech : IMobileSpeech
{
    public bool Available => true;

    public Task SpeakAsync(string text, CancellationToken token)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return Task.Delay(Math.Clamp(words * 330, 900, 7000), token);
    }
}
