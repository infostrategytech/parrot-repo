namespace Parrot.Mobile.AppHost;

/// <summary>
/// A felt reply to a meaningful moment (designer, 29 November 2026: Agents' micro-interactions). Kept to a few
/// kinds, each for its cause, so a vibration always means something: a switch turning on or off, a choice landing,
/// and a success. Never on scrolling or routine taps.
/// </summary>
public enum MobileHaptic
{
    /// <summary>A choice landing: a look picked, a face tapped.</summary>
    Tick,
    /// <summary>Something turned on.</summary>
    On,
    /// <summary>Something turned off.</summary>
    Off,
    /// <summary>A success: an agent going live.</summary>
    Success,
}

public interface IMobileHaptics
{
    /// <summary>Plays on the same frame as the change it belongs to, so call it from the tap that caused it.</summary>
    void Play(MobileHaptic haptic);
}

/// <summary>The browser preview and phones without a vibration motor: nothing to feel.</summary>
public sealed class NoMobileHaptics : IMobileHaptics
{
    public void Play(MobileHaptic haptic) { }
}
