using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>The workspace's reply settings and the version they were read at, to send back with a change.</summary>
public sealed record WorkspaceReplySettings(ReplyVoice Voice, int Version);

/// <summary>
/// How every reply sounds, set once for the workspace, as the AI service keeps it (/api/v1/workspace/reply-settings,
/// Omni handover, 11 December 2026): the voice of the hidden super agent, so it applies whichever agents helped. The
/// service reads the workspace from the session token, so nothing here names it; the first read of a workspace answers
/// the defaults. On when the web app's configuration says "OmniAi": { "ReplySettings": true } (or
/// OmniAi__ReplySettings=true).
/// </summary>
public sealed class OmniReplySettings(OmniAiClient omni, IConfiguration configuration)
{
    private const string Route = "api/v1/workspace/reply-settings";

    public bool Enabled => OmniKnowledgeMemory.IsOn(configuration, "OmniAi:ReplySettings");

    // The service's limits, checked here first so the owner reads them in our words.
    public const int MaxGreetingLength = 500;
    public const int MaxAvoidPhrases = 50;
    public const int MaxAvoidPhraseLength = 100;

    public async Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default) =>
        ToSettings(await omni.GetAsync<ReplySettingsBody>(Route, cancellationToken));

    /// <summary>
    /// Sends what changed since <paramref name="saved"/> was read, with its version as If-Match. Another person's
    /// change in between is a 409 (ApiException), which the caller answers by reading them again.
    /// </summary>
    public async Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken = default)
    {
        if (FindProblem(changed) is { } problem) throw new ArgumentException(problem, nameof(changed));
        Dictionary<string, object> changes = Changes(saved.Voice, changed);
        if (changes.Count == 0) return saved;
        return ToSettings(await omni.SendAsync<ReplySettingsBody>(HttpMethod.Patch, Route, changes, version: saved.Version, cancellationToken: cancellationToken));
    }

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

    // Only the fields that changed: the service changes only those, so a field someone else set meanwhile is kept.
    private static Dictionary<string, object> Changes(ReplyVoice before, ReplyVoice after)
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

    // warm, concise, light: the enum names, lower-cased (as OmniAgentMapping sends an agent's own).
    private static string Wire<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    // A value the service adds later reads as the default rather than failing the page.
    private static WorkspaceReplySettings ToSettings(ReplySettingsBody body) => new(
        new ReplyVoice(
            Parse(body.Tone, ReplyVoice.Default.Tone),
            Parse(body.Length, ReplyVoice.Default.Length),
            Parse(body.Emoji, ReplyVoice.Default.Emoji),
            body.Greeting ?? string.Empty,
            body.AvoidPhrases ?? []),
        body.Version);

    private static T Parse<T>(string? value, T fallback) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out T parsed) && Enum.IsDefined(parsed) ? parsed : fallback;

    private sealed record ReplySettingsBody(string? Tone, string? Length, string? Emoji, string? Greeting, List<string>? AvoidPhrases, int Version);
}
