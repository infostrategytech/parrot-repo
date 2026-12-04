namespace Parrot.Mobile.AppHost;

/// <summary>Host appearance only, never a product session or demo data store.</summary>
public sealed class MobileHostState
{
    internal bool ShowOverviewConcept { get; set; }
    public event Action<bool>? ThemeChanged;
    public event Func<bool>? BackRequested;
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
    public bool TryScreenAction() => ScreenActionRequested?.GetInvocationList().Cast<Func<bool>>().Reverse().Any(handler => handler()) == true;
}
