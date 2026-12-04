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

    public async Task<MobileShellSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (api.Current is not { } session) return MobileShellSnapshot.Unavailable;
        var current = session.CurrentWorkspaceId;
        var fallbackName = string.IsNullOrWhiteSpace(session.BusinessName) ? "Your workspace" : session.BusinessName;

        IReadOnlyList<MobileWorkspace> workspaces = [new(current, fallbackName)];
        try
        {
            var listed = await GetAsync<List<Workspace>>("api/workspaces", cancellationToken);
            if (listed is { Count: > 0 }) workspaces = listed.Select(item => new MobileWorkspace(item.Id, NameOf(item))).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { }

        var userName = session.Email;
        try
        {
            if (await GetAsync<Profile>("api/user/profile", cancellationToken) is { } person)
            {
                var full = $"{person.FirstName} {person.LastName}".Trim();
                userName = full.Length > 0 ? full : person.Email;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { }

        // The Inbox badge: unread customer messages, as the web counts them.
        int? unread = null;
        try { unread = (await GetAsync<Unread>("api/conversations/unread", cancellationToken))?.Total; }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { }

        var open = workspaces.FirstOrDefault(item => item.Id == current);
        if (open is null) workspaces = [new(current, fallbackName), .. workspaces];
        return new MobileShellSnapshot(current, open?.Name ?? fallbackName, workspaces, session.UserId, userName, InboxCount: unread);
    }

    /// <summary>Moves the session to another workspace: a new session, kept before it's used, so reopening lands there too.</summary>
    public async Task<MobileShellSnapshot> SwitchWorkspaceAsync(string id, CancellationToken cancellationToken = default)
    {
        using var request = api.Authorized(HttpMethod.Post, $"api/workspaces/{Uri.EscapeDataString(id)}/switch");
        using var response = await api.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<MobileApiSessionData>(cancellationToken);
        if (session is not { Token.Length: > 0 }) throw new HttpRequestException("The server returned no session.");
        await api.KeepAsync(session);
        auth.Start(session.ToSignInResult());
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
