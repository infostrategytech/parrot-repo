using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// How every reply sounds, set once for the workspace (the web's Agents → Settings): read and changed from the
/// Agents page's Settings view. With sample data it is the demo's own copy; the real app keeps it on the AI service.
/// </summary>
public interface IMobileReplySettings
{
    bool Available { get; }

    Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves what changed since <paramref name="saved"/> was read. A refusal is a <see cref="ReplySettingsRefusedException"/>
    /// in the owner's words; a dropped connection is an HttpRequestException.
    /// </summary>
    Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken = default);
}

/// <summary>The service refused a change: why, in the owner's words, and whether the settings must be read again first.</summary>
public sealed class ReplySettingsRefusedException(string message, bool readAgain) : Exception(message)
{
    public bool ReadAgain { get; } = readAgain;
}

/// <summary>The demo's copy (<see cref="ReplyVoiceDemo"/>), kept while the app is open, so it never conflicts.</summary>
internal sealed class DemoMobileReplySettings : IMobileReplySettings
{
    public bool Available => true;

    public Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new WorkspaceReplySettings(ReplyVoiceDemo.Voice, 0));

    public Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken = default)
    {
        if (ReplySettingsWire.FindProblem(changed) is { } problem) throw new ReplySettingsRefusedException(problem, readAgain: false);
        ReplyVoiceDemo.Save(changed);
        return Task.FromResult(new WorkspaceReplySettings(changed, 0));
    }
}
