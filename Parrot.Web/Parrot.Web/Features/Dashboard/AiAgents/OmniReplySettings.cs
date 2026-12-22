using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>
/// How every reply sounds, set once for the workspace, as the AI service keeps it (<see cref="ReplySettingsWire"/>):
/// the voice of the hidden super agent, so it applies whichever agents helped. The service reads the workspace from
/// the session token, so nothing here names it; the first read of a workspace answers the defaults. On when the web
/// app's configuration says "OmniAi": { "ReplySettings": true } (or OmniAi__ReplySettings=true).
/// </summary>
public sealed class OmniReplySettings(OmniAiClient omni, IConfiguration configuration)
{
    public bool Enabled => OmniKnowledgeMemory.IsOn(configuration, "OmniAi:ReplySettings");

    public async Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default) =>
        ReplySettingsWire.ToSettings(await omni.GetAsync<ReplySettingsWire.Body>(ReplySettingsWire.Route, cancellationToken));

    /// <summary>
    /// Sends what changed since <paramref name="saved"/> was read, with its version as If-Match. Another person's
    /// change in between is a 409 (ApiException), which the caller answers by reading them again.
    /// </summary>
    public async Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken = default)
    {
        if (ReplySettingsWire.FindProblem(changed) is { } problem) throw new ArgumentException(problem, nameof(changed));
        Dictionary<string, object> changes = ReplySettingsWire.Changes(saved.Voice, changed);
        if (changes.Count == 0) return saved;
        return ReplySettingsWire.ToSettings(await omni.SendAsync<ReplySettingsWire.Body>(
            HttpMethod.Patch, ReplySettingsWire.Route, changes, version: saved.Version, cancellationToken: cancellationToken));
    }
}
