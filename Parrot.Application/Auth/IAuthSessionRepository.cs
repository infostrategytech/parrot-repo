using Parrot.Domain.Entities;

namespace Parrot.Application.Auth;

public interface IAuthSessionRepository
{
    Task AddAsync(AuthSession session, CancellationToken ct = default);

    Task<AuthSession?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>The session whose current or previous refresh token has this hash.</summary>
    Task<AuthSession?> FindByTokenHashAsync(string hash, CancellationToken ct = default);

    /// <summary>
    /// Swaps the refresh token, only while <paramref name="expectedHash"/> is still the current one and the session is
    /// active: two refreshes with the same token at once, and only one wins. False when it had already changed.
    /// </summary>
    Task<bool> TryRotateAsync(Guid id, string expectedHash, string newHash, DateTime now, DateTime expiresAt, string? ipAddress, CancellationToken ct = default);

    Task SetWorkspaceAsync(Guid id, string workspaceId, CancellationToken ct = default);

    /// <summary>Revokes one of the person's sessions. False when it isn't theirs or was already revoked.</summary>
    Task<bool> RevokeAsync(string userId, Guid id, string reason, DateTime now, CancellationToken ct = default);

    /// <summary>Revokes every active session of the person's but <paramref name="keep"/>. The ones it revoked.</summary>
    Task<IReadOnlyList<Guid>> RevokeAllAsync(string userId, Guid? keep, string reason, DateTime now, CancellationToken ct = default);

    /// <summary>
    /// Sets (or, with null, clears) the push token of one of the person's active sessions. The same token is taken off
    /// any other session first: one phone is one session. False when the session isn't theirs or has ended.
    /// </summary>
    Task<bool> SetPushTokenAsync(string userId, Guid id, string? token, DateTime now, CancellationToken ct = default);

    /// <summary>
    /// The push tokens of the person's active sessions working in <paramref name="workspaceId"/> now: where that
    /// workspace's notifications for them go. A phone switched to another workspace gets that one's instead.
    /// </summary>
    Task<IReadOnlyList<string>> ListPushTokensAsync(string userId, string workspaceId, DateTime now, CancellationToken ct = default);

    /// <summary>Takes a token off whichever session has it: Firebase said it no longer reaches a phone (the app was removed).</summary>
    Task ForgetPushTokenAsync(string token, DateTime now, CancellationToken ct = default);

    /// <summary>The person's active sessions, most recently used first.</summary>
    Task<IReadOnlyList<AuthSession>> ListActiveAsync(string userId, DateTime now, CancellationToken ct = default);
}

/// <summary>Who's signing in, as the request says: the client kind, the device's name, and its address.</summary>
public interface IAuthClientContext
{
    string Client { get; }

    string? DeviceName { get; }

    string? IpAddress { get; }

    /// <summary>The signed-in person making the request, if any (for the activity log).</summary>
    string? UserId => null;
}

/// <summary>Outside a request (tests, background work): nothing known about the client.</summary>
public sealed class NoAuthClientContext : IAuthClientContext
{
    public string Client => AuthSessions.UnknownClient;

    public string? DeviceName => null;

    public string? IpAddress => null;
}
