namespace Parrot.Mobile.AppHost;

/// <summary>Host appearance and UI navigation, never a product session or demo data store.</summary>
public sealed class MobileHostState
{
    // Concept B is the Overview (designer, 13 December 2026). Demo builds can still open A with ?concept=a.
    internal bool ShowOverviewConcept { get; set; } = true;
    // A shortcut belongs to one visit. Keep its origin through child pages, not through a tab change.
    internal (string Entry, string ReturnTo)? OverviewShortcut { get; set; }
    internal string? OverviewBackFor(string path) => OverviewShortcut is { } link && link.Entry == path ? link.ReturnTo : null;
    private string? _overviewScenario;
    internal event Action? OverviewScenarioChanged;
    internal string? OverviewScenario
    {
        get => _overviewScenario;
        set
        {
            if (_overviewScenario == value) return;
            _overviewScenario = value;
            OverviewScenarioChanged?.Invoke();
        }
    }
    /// <summary>A new account has just signed up and still names its business: Welcome to yára opens over Overview
    /// (the demo's accounts aren't marked as needing setup, so the sign-up says so here).</summary>
    public bool WelcomePending { get; set; }
    /// <summary>Whether the signed-in person has a first name, once known; kept for the session so a take-over never waits
    /// on it twice. Set again whenever the profile is saved.</summary>
    public bool? HasName { get; set; }
    /// <summary>The backdrop the frame shows behind a page's own top (the Overview's mist, designer 8 December 2026), or none.</summary>
    public string? TopTint { get; private set; }
    public event Action? TopTintChanged;
    public void SetTopTint(string? tint) { if (TopTint == tint) return; TopTint = tint; TopTintChanged?.Invoke(); }
    /// <summary>Welcome to yára is done: the business's name, for the top bar straight away.</summary>
    public event Action<string>? WelcomeDone;
    public void WelcomeFinished(string businessName) => WelcomeDone?.Invoke(businessName);
    public event Action<bool>? ThemeChanged;
    public event Func<bool>? BackRequested;
    /// <summary>The first screen is showing (Overview; Welcome or Log in when signed out): Back closes the app, as every
    /// phone app's home does, instead of stepping back through pages under it (designer, 13 December 2026).</summary>
    public bool ExitsOnBack { get; set; }
    public event Action? AppSuspended;
    public void Suspend() => AppSuspended?.Invoke();

    /// <summary>Whether yára is on screen. Something new while it is shows as a banner; while it isn't, it goes to the
    /// phone's notifications instead (designer, 25 November 2026).</summary>
    public bool Foreground { get; private set; } = true;
    public event Action<bool>? ForegroundChanged;
    public void SetForeground(bool on) { if (Foreground == on) return; Foreground = on; ForegroundChanged?.Invoke(on); }

    /// <summary>The page a tapped notification opens. Kept until the shell can go there: the app may be starting, or
    /// the person may need to log in first.</summary>
    public string? PendingRoute { get; private set; }
    public event Action? RouteRequested;
    public void RequestRoute(string route) { PendingRoute = route; RouteRequested?.Invoke(); }
    public string? TakeRoute() { var route = PendingRoute; PendingRoute = null; return route; }
    // A page's open sheet gets first refusal, before the shell navigates away.
    public bool TryHandleBack() => BackRequested?.GetInvocationList().Cast<Func<bool>>().Reverse().Any(handler => handler()) == true;
    public void SetDarkMode(bool dark) => ThemeChanged?.Invoke(dark);
    /// <summary>The round + above the tab bar. The screen showing handles it (Tasks: add a task); false when none does.</summary>
    public event Func<bool>? ScreenActionRequested;
    /// <summary>
    /// A list page that has taken the bottom for its own actions (choosing several products, designer, 23 November 2026):
    /// its bar shows where the tab bar was, as a phone does while choosing, until it lets go.
    /// </summary>
    public bool PageFooter { get; private set; }
    public event Action? PageFooterChanged;
    public void SetPageFooter(bool taken) { if (PageFooter == taken) return; PageFooter = taken; PageFooterChanged?.Invoke(); }
    /// <summary>
    /// The screen whose empty card holds its main action (designer, 16 December 2026: one way to add, not two), so the
    /// round + hides there until the list has something in it. Null when no card does.
    /// </summary>
    public string? ActionInCardOn { get; private set; }
    public void SetActionInCard(string route, bool shown)
    {
        var next = shown ? route : ActionInCardOn == route ? null : ActionInCardOn;
        if (next == ActionInCardOn) return;
        ActionInCardOn = next;
        PageFooterChanged?.Invoke();
    }
    public bool TryScreenAction() => ScreenActionRequested?.GetInvocationList().Cast<Func<bool>>().Reverse().Any(handler => handler()) == true;
}
