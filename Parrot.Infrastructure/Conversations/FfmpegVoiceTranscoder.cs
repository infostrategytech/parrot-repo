using FFMpegCore;
using Parrot.Application.Conversations;

namespace Parrot.Infrastructure.Conversations;

/// <summary>
/// Converts any supported audio format to OGG/Opus using the system ffmpeg binary.
/// WhatsApp renders a green waveform voice note only when it receives OGG/Opus with voice:true;
/// any other container arrives as a file attachment. This handles all client recordings:
/// AAC (.m4a) from iOS, WebM/Opus from web and Android.
/// </summary>
public sealed class FfmpegVoiceTranscoder : IVoiceTranscoder
{
    public async Task<Stream> ToOggOpusAsync(Stream input, CancellationToken ct)
    {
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
                    .WithCustomArgument("-vbr on"))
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
