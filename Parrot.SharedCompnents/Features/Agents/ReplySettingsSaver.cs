namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>
/// Saves the workspace's reply settings as the phone makes changes (a tap saves at once): one save at a time, each
/// against the version the last one returned, so quick taps never trip over each other. Taps made while one saves are
/// sent together next. What was wanted shows until it's saved, or until <see cref="Reset"/>.
/// </summary>
public sealed class ReplySettingsSaver(WorkspaceReplySettings saved,
    Func<WorkspaceReplySettings, ReplyVoice, CancellationToken, Task<WorkspaceReplySettings>> update)
{
    private ReplyVoice? _wanted;

    public WorkspaceReplySettings Saved { get; private set; } = saved;
    public ReplyVoice Voice => _wanted ?? Saved.Voice;
    public bool Saving { get; private set; }

    /// <summary>
    /// Saves <paramref name="voice"/>. While a save is under way it returns at once and that save sends it next. Throws
    /// what the update throws, keeping what was wanted.
    /// </summary>
    public async Task SaveAsync(ReplyVoice voice, CancellationToken cancellationToken = default)
    {
        _wanted = voice;
        if (Saving) return;
        Saving = true;
        try
        {
            while (_wanted is { } wanted && ReplySettingsWire.Changes(Saved.Voice, wanted).Count > 0)
            {
                Saved = await update(Saved, wanted, cancellationToken);
                if (ReferenceEquals(_wanted, wanted)) _wanted = null;
            }
            _wanted = null;
        }
        finally
        {
            Saving = false;
        }
    }

    /// <summary>Drops what was wanted and shows these settings instead (a refusal, or settings read again).</summary>
    public void Reset(WorkspaceReplySettings saved)
    {
        Saved = saved;
        _wanted = null;
    }
}
