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

    public async Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default) =>
        ToSettings(await omni.GetAsync<ReplySettingsBody>(Route, cancellationToken));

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
