using System.Net.Http.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The real app's top bar: the open workspace and the others to switch to (the web's GET /api/workspaces and
/// POST /api/workspaces/{id}/switch), the person's name (GET /api/user/profile) and the Inbox's unread count. The Tasks
/// badge stays hidden until Tasks is connected. When the network fails, the bar still shows what the session knows.
/// </summary>
public sealed class ApiMobileShellData(MobileApiSession api, MobileAuthSession auth) : IMobileShellData
{
    private sealed record Workspace(string Id, string? Name, string? LogoUrl, bool IsCurrent, string Role = "Owner", string? TeamName = null);
    private sealed record Profile(string UserId, string Email, string? FirstName, string? LastName);
    private sealed record Unread(int Total);

    public Task<string> ReadWorkspaceIdAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(api.Current?.CurrentWorkspaceId ?? string.Empty);
    }

    public Task<MobileWorkspaceIdentity> ReadWorkspaceIdentityAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(api.Current is { } session
            ? new MobileWorkspaceIdentity(session.CurrentWorkspaceId, session.UserId) : new("", ""));
    }

    // The last read, for the same person and workspace: pages that only need a name or the workspace list don't wait on
    // three network calls each time (designer, 7 December 2026). A minute old at most; switching reads again.
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private (string Account, DateTimeOffset At, MobileShellSnapshot Snapshot)? _last;

    public async Task<MobileShellSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (api.Current is not { } session) return MobileShellSnapshot.Unavailable;
        if (_last is { } last && last.Account == session.Account && DateTimeOffset.UtcNow - last.At < Fresh) return last.Snapshot;
        var snapshot = await ReadFreshAsync(session, cancellationToken);
        if (api.Current?.Account == session.Account) _last = (session.Account, DateTimeOffset.UtcNow, snapshot);
        return snapshot;
    }

    private async Task<MobileShellSnapshot> ReadFreshAsync(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        var current = session.CurrentWorkspaceId;
        var fallbackName = string.IsNullOrWhiteSpace(session.BusinessName) ? "Your workspace" : session.BusinessName;

        async Task<T?> TryGetAsync<T>(string path) where T : class
        {
            try { return await GetAsync<T>(path, cancellationToken); }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { return null; }
        }
        // The workspaces, the person's name and the Inbox badge, side by side rather than one after another.
        var listedRead = TryGetAsync<List<Workspace>>("api/workspaces");
        var profileRead = TryGetAsync<Profile>("api/user/profile");
        var unreadRead = TryGetAsync<Unread>("api/conversations/unread");
        await Task.WhenAll(listedRead, profileRead, unreadRead);

        IReadOnlyList<MobileWorkspace> workspaces = [new(current, fallbackName)];
        if (await listedRead is { Count: > 0 } listed) workspaces = listed.Select(item => new MobileWorkspace(item.Id, NameOf(item))).ToList();

        var userName = session.Email;
        if (await profileRead is { } person)
        {
            var full = $"{person.FirstName} {person.LastName}".Trim();
            userName = full.Length > 0 ? full : person.Email;
        }

        // The Inbox badge: unread customer messages, as the web counts them.
        int? unread = (await unreadRead)?.Total;

        var open = workspaces.FirstOrDefault(item => item.Id == current);
        if (open is null) workspaces = [new(current, fallbackName), .. workspaces];
        return new MobileShellSnapshot(current, open?.Name ?? fallbackName, workspaces, session.UserId, userName, InboxCount: unread);
    }

    /// <summary>Moves the session to another workspace: a new session, kept before it's used, so reopening lands there too.</summary>
    public async Task<MobileShellSnapshot> SwitchWorkspaceAsync(string id, CancellationToken cancellationToken = default)
    {
        var previous = api.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        using var request = api.Authorized(HttpMethod.Post, $"api/workspaces/{Uri.EscapeDataString(id)}/switch");
        if (!ReferenceEquals(api.Current, previous)) throw new OperationCanceledException("The signed-in account changed.");
        using var response = await api.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<MobileApiSessionData>(cancellationToken);
        if (session is not { Token.Length: > 0 } || session.Expiry <= DateTimeOffset.UtcNow ||
            session.UserId != previous.UserId || session.CurrentWorkspaceId != id)
            throw new HttpRequestException("The server did not confirm the workspace.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, previous)) throw new OperationCanceledException("The signed-in account changed.");
        await api.KeepAsync(session);
        auth.Start(session.ToSignInResult());
        // The new workspace's name is already known from the list: the top bar says it at once. The Inbox badge is the
        // old workspace's, so it waits for a fresh read (the layout asks for one) rather than show a wrong number.
        var known = _last?.Snapshot;
        _last = null;
        if (known?.Workspaces.FirstOrDefault(item => item.Id == id) is { } opened)
            return known with { WorkspaceId = id, WorkspaceName = opened.Name, InboxCount = null };
        return await ReadAsync(cancellationToken);
    }

    private static string NameOf(Workspace item) =>
        !string.IsNullOrWhiteSpace(item.Name) ? item.Name : !string.IsNullOrWhiteSpace(item.TeamName) ? item.TeamName : "Your workspace";

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = api.Authorized(HttpMethod.Get, path);
        using var response = await api.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
    }
}
