using FFMpegCore;
using Parrot.Application.Conversations;

namespace Parrot.Infrastructure.Conversations;

/// <summary>
/// Converts any supported audio format to OGG/Opus using the system ffmpeg binary.
/// WhatsApp renders a green waveform voice note only when it receives OGG/Opus with the Opus codec.
/// This handles all client recordings: AAC (.m4a) from iOS, WebM/Opus from web and Android.
/// CBR at 32 kbps, mono, 48 kHz — WhatsApp's media engine rejects VBR or non-standard rates.
/// Input timestamps are discarded so the Ogg granule positions follow the RFC 7845 rules WhatsApp checks.
/// </summary>
public sealed class FfmpegVoiceTranscoder : IVoiceTranscoder
{
    public async Task<Stream> ToOggOpusAsync(Stream input, CancellationToken ct)
    {
        // No media extension: ffmpeg probes file content (magic bytes), not the extension, so this is safe
        // for both WebM/Opus (Chrome/Android) and AAC/MP4 (iOS) inputs.
        string inputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.audio");
        string outputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.ogg");
        try
        {
            await using (FileStream fs = new(inputPath, FileMode.Create, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(fs, ct);

            await FFMpegArguments
                .FromFileInput(inputPath)
                .OutputToFile(outputPath, overwrite: true, options => options
                    .WithAudioCodec("libopus")
                    // CBR 32 kbps, mono, 48 kHz: WhatsApp rejects VBR Opus and non-standard sample rates.
                    .WithCustomArgument("-b:a 32k -vbr off -ac 1 -ar 48000")
                    // Browsers stamp packets to the millisecond and jitter (Chrome writes 599 ms for 600 ms).
                    // Kept, that jitter leaves the first Ogg page with fewer granules than samples, which breaks
                    // RFC 7845 and WhatsApp rejects with 131053. Timestamps rebuilt from the sample count can't drift.
                    .WithCustomArgument("-vn -map_metadata -1 -af asetpts=N/SR/TB"))
                .CancellableThrough(ct)
                .ProcessAsynchronously();

            byte[] bytes = await File.ReadAllBytesAsync(outputPath, ct);
            return new MemoryStream(bytes);
        }
        finally
        {
            if (File.Exists(inputPath)) File.Delete(inputPath);
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }
}
