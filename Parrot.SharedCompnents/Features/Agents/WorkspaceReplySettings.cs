using System.Net;

namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>The workspace's reply settings and the version they were read at, to send back with a change.</summary>
public sealed record WorkspaceReplySettings(ReplyVoice Voice, int Version);

/// <summary>
/// The workspace's reply settings as the AI service keeps them (/api/v1/workspace/reply-settings, Omni handover,
/// 11 December 2026), for the web and the phone alike: its limits, its values, and what a change sends.
/// </summary>
public static class ReplySettingsWire
{
    public const string Route = "api/v1/workspace/reply-settings";

    // The service's limits, checked here first so the owner reads them in our words.
    public const int MaxGreetingLength = 500;
    public const int MaxAvoidPhrases = 50;
    public const int MaxAvoidPhraseLength = 100;

    /// <summary>Why these settings can't be saved, in the owner's words, or null when they can.</summary>
    public static string? FindProblem(ReplyVoice voice)
    {
        if (voice.Greeting.Trim().Length > MaxGreetingLength) return $"The first message can be up to {MaxGreetingLength} characters.";
        IReadOnlyList<string> phrases = NormalizePhrases(voice.AvoidPhrases);
        if (phrases.Count > MaxAvoidPhrases) return $"You can add up to {MaxAvoidPhrases} words or phrases to avoid.";
        if (phrases.Any(phrase => phrase.Length > MaxAvoidPhraseLength)) return $"Each word or phrase to avoid can be up to {MaxAvoidPhraseLength} characters.";
        return null;
    }

    /// <summary>The phrases as the service keeps them: trimmed, with blanks and exact repeats dropped.</summary>
    public static IReadOnlyList<string> NormalizePhrases(IEnumerable<string> phrases) =>
        phrases.Select(phrase => phrase.Trim()).Where(phrase => phrase.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Only the fields that changed: the service changes only those, so a field someone else set meanwhile is kept.</summary>
    public static Dictionary<string, object> Changes(ReplyVoice before, ReplyVoice after)
    {
        Dictionary<string, object> changes = [];
        if (after.Tone != before.Tone) changes["tone"] = Wire(after.Tone);
        if (after.Length != before.Length) changes["length"] = Wire(after.Length);
        if (after.Emoji != before.Emoji) changes["emoji"] = Wire(after.Emoji);
        if (after.Greeting.Trim() != before.Greeting.Trim()) changes["greeting"] = after.Greeting.Trim();
        IReadOnlyList<string> phrases = NormalizePhrases(after.AvoidPhrases);
        if (!phrases.SequenceEqual(NormalizePhrases(before.AvoidPhrases), StringComparer.Ordinal)) changes["avoid_phrases"] = phrases;
        return changes;
    }

    /// <summary>The service's answer, as read with snake_case names. A value the service adds later reads as the default rather than failing the page.</summary>
    public static WorkspaceReplySettings ToSettings(Body body) => new(
        new ReplyVoice(
            Parse(body.Tone, ReplyVoice.Default.Tone),
            Parse(body.Length, ReplyVoice.Default.Length),
            Parse(body.Emoji, ReplyVoice.Default.Emoji),
            body.Greeting ?? string.Empty,
            body.AvoidPhrases ?? []),
        body.Version);

    /// <summary>
    /// Why the service refused a change, in the owner's words (the web dialog's), and whether the settings must be read
    /// again before another change can be made; null for a failure that isn't a refusal (a dropped connection).
    /// </summary>
    public static (string Message, bool ReadAgain)? RefusalFor(HttpStatusCode status, string? serviceMessage) => status switch
    {
        HttpStatusCode.Conflict => ("Someone else changed these settings just now. Here they are as saved: make your change again.", true),
        HttpStatusCode.Forbidden => ("You don't have permission to change these settings. Ask the workspace owner to change them.", false),
        HttpStatusCode.UnprocessableEntity => (string.IsNullOrWhiteSpace(serviceMessage) ? "That change can't be saved. Check it and try again." : serviceMessage, false),
        HttpStatusCode.ServiceUnavailable => ("These settings can't be changed right now. Try again in a minute.", false),
        _ => null,
    };

    public sealed record Body(string? Tone, string? Length, string? Emoji, string? Greeting, List<string>? AvoidPhrases, int Version);

    // warm, concise, light: the enum names, lower-cased (as an agent's own settings are sent).
    private static string Wire<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static T Parse<T>(string? value, T fallback) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out T parsed) && Enum.IsDefined(parsed) ? parsed : fallback;
}
