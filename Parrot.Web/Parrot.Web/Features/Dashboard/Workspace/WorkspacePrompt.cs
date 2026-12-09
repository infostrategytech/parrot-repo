namespace Parrot.Web.Features.Dashboard.Workspace;

/// <summary>
/// How the switcher asks for the workspace card to open for a new workspace.
/// The card takes no parameters (see WorkspaceWelcome), so the request comes
/// through this circuit-scoped event instead.
/// </summary>
public sealed class WorkspacePrompt(Parrot.Web.Features.Profile.ProfileClient profile)
{
    public event Action? CreateRequested;

    public void RequestCreate() => CreateRequested?.Invoke();

    // The person's own name (designer, 7 December 2026). The Inbox shows who took over by name, and accounts made
    // before the welcome card asked for one have only an email. Taking over asks for it once, on the same card.
    public event Action? NameRequested;
    private bool? _hasName;
    private Task<bool>? _reading;
    private TaskCompletionSource<bool>? _asking;

    /// <summary>Whether the profile has a first name, as last read.</summary>
    public Task<bool> HasNameAsync() => _hasName is { } known ? Task.FromResult(known) : (_reading ??= ReadAsync());

    /// <summary>Reads it again in the background (a conversation opening), so a name given in Settings is seen.</summary>
    public void Refresh() => _reading ??= ReadAsync();

    private async Task<bool> ReadAsync()
    {
        try { return (_hasName = !string.IsNullOrWhiteSpace((await profile.GetAsync()).FirstName)).Value; }
        // Unknown: don't stand in the way of taking over.
        catch (Exception) { return true; }
        finally { _reading = null; }
    }

    /// <summary>True when the person has a name, already or just given; false when they closed the card.</summary>
    public async Task<bool> EnsureNameAsync()
    {
        if (await (_reading ?? HasNameAsync()) || NameRequested is null) return true;
        _asking?.TrySetResult(false);
        _asking = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = _asking.Task;
        NameRequested.Invoke();
        return await answer;
    }

    public void NameAnswered(bool saved)
    {
        if (saved) _hasName = true;
        _asking?.TrySetResult(saved);
        _asking = null;
    }
}
