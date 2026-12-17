namespace Parrot.SharedComponents.DesignSystem;

/// <summary>
/// Shared motion for loading, inline feedback and brand illustrations.
/// </summary>
public enum CadenceLoaderKind
{
    /// <summary>Original brand study. The mark writes itself bar by bar, then clears. 2.4s loop.</summary>
    Thread,

    /// <summary>An agent is composing a reply: three dots lift in sequence.</summary>
    Typing,

    /// <summary>Background sync, refreshing data: the three bars nudge forward in sequence. 1.6s loop.</summary>
    Wave,

    /// <summary>Inline and small sizes (16–24px): three slate dots, terracotta passes along them. 1.5s loop.</summary>
    RelayDots,

    /// <summary>Replaces the generic spinner: the reply bar turns in quarter steps around its square corner. 2.4s loop.</summary>
    Turn,

    /// <summary>Determinate: a slate track with a terracotta fill that keeps the square corner at its start.</summary>
    Progress,

    /// <summary>App launch and splash: the mark builds in conversation order and ends on the static logo. 3s, plays once.</summary>
    Assemble,

    /// <summary>Pages and panels: the mark folds into three orbiting dots.</summary>
    Orbit,

    /// <summary>Button feedback: three dots brighten without moving.</summary>
    Pulse
}
