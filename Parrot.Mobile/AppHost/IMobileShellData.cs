namespace Parrot.Mobile.AppHost;

public sealed record MobileWorkspace(string Id, string Name, string? LogoUrl = null);
public sealed record MobileWorkspacePreference(IReadOnlyList<MobileWorkspace> Workspaces, string? DefaultWorkspaceId);
public sealed record MobileWorkspaceIdentity(string WorkspaceId, string UserId);

public interface IMobileWorkspacePreference
{
    bool Available { get; }
    Task<MobileWorkspacePreference> ReadPreferenceAsync(CancellationToken token);
    Task<MobileWorkspacePreference> SetPreferenceAsync(string? workspaceId, CancellationToken token);
}
public sealed record MobileShellSnapshot(string WorkspaceId, string WorkspaceName, IReadOnlyList<MobileWorkspace> Workspaces,
    string UserId, string UserName, int? InboxCount = null, int? TaskCount = null, int? NotificationCount = null,
    string? UserImageUrl = null)
{
    public static MobileShellSnapshot Unavailable { get; } = new("", "Your workspace", [], "", "");
}

/// <summary>Navigation context only. Real session/workspace clients are a separate reviewed increment.</summary>
public interface IMobileShellData
{
    Task<MobileShellSnapshot> ReadAsync(CancellationToken cancellationToken = default);
    // A feature that only needs its workspace should not wait for profile details or badges.
    async Task<string> ReadWorkspaceIdAsync(CancellationToken cancellationToken = default) =>
        (await ReadAsync(cancellationToken)).WorkspaceId;
    async Task<MobileWorkspaceIdentity> ReadWorkspaceIdentityAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadAsync(cancellationToken);
        return new(snapshot.WorkspaceId, snapshot.UserId);
    }
    Task<MobileShellSnapshot> SwitchWorkspaceAsync(string id, CancellationToken cancellationToken = default);
}

public sealed class UnavailableMobileShellData : IMobileShellData
{
    public Task<MobileShellSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(MobileShellSnapshot.Unavailable);
    public Task<MobileShellSnapshot> SwitchWorkspaceAsync(string id, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Mobile workspace access has not been connected yet.");
}
