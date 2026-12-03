namespace Parrot.SharedComponents.Features.Inbox;

// Frontend recording policy, NOT an existing production upload capability.
public static class InboxVoiceRules
{
    public const int MaxSeconds = 120;
    public const int MaxBytes = 5 * 1024 * 1024;
    public static string? Validate(InboxPendingAttachment file)
    {
        if (!file.IsVoice || file.VoiceSeconds is not (> 0 and <= MaxSeconds)) return "Record a voice message between 1 second and 2 minutes.";
        if (file.Content.Length is <= 0 or > MaxBytes) return "This voice message couldn’t be prepared. Try a shorter recording.";
        var bytes = file.Content.Span;
        var valid = file.ContentType == "audio/mp4" && file.Name.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
            ? bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8)
            : file.ContentType == "audio/webm" && file.Name.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) && bytes.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 });
        return valid ? null : "This recording couldn’t be recognised. Please try again.";
    }
}

public sealed record InboxVoiceStatus(int Seconds, double Level, bool Paused, bool Interrupted = false);
public interface IInboxVoiceCapture
{
    Task<IInboxVoiceRecording> StartAsync(CancellationToken token);
}
public interface IInboxVoiceRecording : IAsyncDisposable
{
    Task<InboxVoiceStatus> ReadAsync();
    Task PauseAsync();
    Task ResumeAsync();
    Task<InboxPendingAttachment> StopAsync(CancellationToken token);
}
