using System.Buffers.Binary;
using Parrot.Infrastructure.Conversations;

namespace Test.Parrot.Api.Tests.Services.Messaging;

/// <summary>
/// Runs the real ffmpeg binary, as production does. The fixture is a synthetic tone laid out the way Chrome records
/// voice notes: 60 ms CELT packets, pre-skip 0 and one block stamped 1 ms early (599 ms instead of 600 ms).
/// </summary>
public class FfmpegVoiceTranscoderTests
{
    public sealed class FfmpegFactAttribute : FactAttribute
    {
        public FfmpegFactAttribute()
        {
            if (!IsOnPath("ffmpeg") || !IsOnPath("ffprobe"))
                Skip = "Install ffmpeg (brew install ffmpeg, or apt-get install ffmpeg) to run the voice transcoder tests.";
        }

        private static bool IsOnPath(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Any(folder => File.Exists(Path.Combine(folder, tool)) || File.Exists(Path.Combine(folder, tool + ".exe")));
    }

    private const int HeaderPackets = 2; // OpusHead and OpusTags come before any audio.
    private const byte EndOfStream = 0x04;

    [FfmpegFact]
    public async Task ToOggOpusAsync_ChromeRecordingWithJitteredTimestamps_FirstAudioPageIsValidOggOpus()
    {
        await using FileStream input = File.OpenRead(Path.Combine(AppContext.BaseDirectory,
            "Tests", "Services", "Messaging", "Fixtures", "chrome-voice-jitter.webm"));

        await using Stream output = await new FfmpegVoiceTranscoder().ToOggOpusAsync(input, CancellationToken.None);

        // RFC 7845 section 4: the first audio page's granule position may not be smaller than the samples that end
        // on it. WhatsApp rejects such files with 131053 "Media file scrutiny failed".
        (long granule, long samples) = FirstAudioPage(((MemoryStream)output).ToArray());
        Assert.True(granule >= samples, $"First audio page has granule {granule} but holds {samples} samples.");
    }

    private static (long Granule, long Samples) FirstAudioPage(byte[] ogg)
    {
        int position = 0;
        int packetIndex = 0;
        List<byte> packet = [];
        while (position < ogg.Length)
        {
            Assert.Equal("OggS"u8.ToArray(), ogg[position..(position + 4)]);
            byte flags = ogg[position + 5];
            long granule = BinaryPrimitives.ReadInt64LittleEndian(ogg.AsSpan(position + 6, 8));
            int segments = ogg[position + 26];
            int body = position + 27 + segments;
            long samples = 0;
            bool hasAudio = false;
            for (int segment = 0; segment < segments; segment++)
            {
                int length = ogg[position + 27 + segment];
                packet.AddRange(ogg.AsSpan(body, length).ToArray());
                body += length;
                if (length == 255) continue; // the packet continues in the next segment
                if (packetIndex++ >= HeaderPackets)
                {
                    samples += OpusSamples(packet);
                    hasAudio = true;
                }
                packet.Clear();
            }
            if (hasAudio)
            {
                // The end-of-stream page is exempt from the rule, so a fixture this short would prove nothing.
                Assert.False((flags & EndOfStream) != 0, "Fixture is too short: its first audio page is also the last.");
                return (granule, samples);
            }
            position = body;
        }
        throw new InvalidOperationException("No audio page found.");
    }

    // Samples at 48 kHz in one Opus packet, from its TOC byte (RFC 6716 section 3.1).
    private static int OpusSamples(List<byte> packet)
    {
        int config = packet[0] >> 3;
        int frameSamples = config < 12 ? new[] { 480, 960, 1920, 2880 }[config % 4]
            : config < 16 ? new[] { 480, 960 }[config % 2]
            : new[] { 120, 240, 480, 960 }[config % 4];
        int frames = (packet[0] & 0x03) switch { 0 => 1, 1 or 2 => 2, _ => packet[1] & 0x3F };
        return frameSamples * frames;
    }
}
