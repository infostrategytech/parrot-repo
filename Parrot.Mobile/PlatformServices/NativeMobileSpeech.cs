using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// The phone's own text-to-speech (MAUI Essentials), in English: Nigeria's voice when the phone has it, then British,
/// then any English, then the phone's default. Cancelling stops it mid-line.
/// </summary>
public sealed class NativeMobileSpeech : IMobileSpeech
{
    private static readonly string[] Preferred = ["NG", "GB"];
    private Locale? _locale;
    private bool _picked;

    public bool Available => true;

    public async Task SpeakAsync(string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            if (!_picked)
            {
                _picked = true;
                var english = (await TextToSpeech.Default.GetLocalesAsync()).Where(locale => locale.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase)).ToList();
                _locale = Preferred.Select(country => english.FirstOrDefault(locale => string.Equals(locale.Country, country, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(found => found is not null)
                    ?? english.FirstOrDefault();
            }
            await TextToSpeech.Default.SpeakAsync(text, new SpeechOptions { Locale = _locale, Pitch = 1.0f, Volume = 1.0f }, token);
        }
        catch (OperationCanceledException) { throw; }
        // A phone without a working voice: the line is still on screen, so carry on quietly.
        catch (Exception) { }
    }
}
