namespace Parrot.Application.Conversations;

/// <summary>
/// Converts an audio recording to the OGG/Opus format that WhatsApp requires to render a voice note
/// (green waveform) rather than a generic audio file attachment.
/// </summary>
public interface IVoiceTranscoder
{
    Task<Stream> ToOggOpusAsync(Stream input, CancellationToken ct);
}
