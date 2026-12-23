namespace Parrot.Mobile.Components.Features.Agents;

/// <summary>
/// The voice call's microphone while the AI's review forms come and go (AI team, 23 December 2026): off while a form
/// is open, then back to the owner's own choice once the last one is approved. In the call's quiet start it is off
/// already, and muting would end that early, so nothing changes until the AI has said its first words.
/// </summary>
public static class OrientationCallMicrophone
{
    /// <summary>
    /// What to set the microphone to (true: muted), or null to leave it. <paramref name="mutedForForm"/>: it was
    /// last turned off for a form; <paramref name="ownerMuted"/>: the owner's own mute.
    /// </summary>
    public static bool? Change(bool formOpen, bool mutedForForm, bool ownerMuted, bool opening) =>
        opening || formOpen == mutedForForm ? null : formOpen || ownerMuted;
}
