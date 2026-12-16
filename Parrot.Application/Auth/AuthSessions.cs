using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Auth;

/// <summary>
/// Signed-in devices and their refresh tokens. A sign-in starts a session and hands back an access token (short:
/// JwtSettings:ExpirationInMinutes) and a refresh token (long: JwtSettings:RefreshTokenDays, from its last use). The
/// client trades the refresh token for a new pair before the access token runs out; each trade replaces the refresh
/// token (rotation), and the old one presented again means it was copied, so the session is revoked.
/// </summary>
public sealed class AuthSessions(
    IAuthSessionRepository sessions,
    IAuthClientContext client,
    IOptions<JwtSettings> jwt,
    IMemoryCache cache,
    TimeProvider clock)
{
    public const string WebClient = "web";
    public const string MobileClient = "mobile";
    public const string UnknownClient = "unknown";

    /// <summary>
    /// How long a refresh token handed over in a redirect (Google or Facebook sign-in on the web) works before it's
    /// first used: long enough for the page to trade it, short enough that one left in a log is worthless.
    /// </summary>
    public static readonly TimeSpan HandoffLifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The replaced refresh token presented this soon after it was replaced is two tabs or two requests refreshing at
    /// once, not a copy: refused, but the session is kept.
    /// </summary>
    public static readonly TimeSpan RotationGrace = TimeSpan.FromSeconds(30);

    /// <summary>How long a session found active is taken as active by <see cref="IsActiveAsync"/> on this server.</summary>
    public static readonly TimeSpan ActiveCheckCache = TimeSpan.FromSeconds(30);

    public const string Expired = "Your session has ended. Sign in again.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public TimeSpan RefreshLifetime => TimeSpan.FromDays(Math.Max(1, jwt.Value.RefreshTokenDays));

    /// <summary>Starts a session for a sign-in. <paramref name="handoff"/>: its first refresh token is short-lived (see <see cref="HandoffLifetime"/>).</summary>
    /// <param name="deviceVerified">The sign-in proved the device as well as the password (see <see cref="AuthSession.DeviceVerified"/>).</param>
    public async Task<(AuthSession Session, string RefreshToken)> StartAsync(string userId, string workspaceId, bool handoff = false, bool deviceVerified = true)
    {
        string token = NewToken();
        DateTime now = Now;
        AuthSession session = new()
        {
            UserId = userId,
            WorkspaceId = workspaceId,
            Client = Normalize(client.Client),
            DeviceName = Trim(client.DeviceName, 120),
            IpAddress = Trim(client.IpAddress, 64),
            RefreshTokenHash = Hash(token),
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = now + (handoff ? HandoffLifetime : RefreshLifetime),
            DeviceVerified = deviceVerified,
        };
        await sessions.AddAsync(session);
        return (session, token);
    }

    /// <summary>
    /// Trades a refresh token for a new one. Refused (401) when it's unknown, expired or revoked, or was already
    /// traded; traded longer ago than <see cref="RotationGrace"/>, it was copied, and the session is revoked too.
    /// </summary>
    public async Task<(AuthSession Session, string RefreshToken)> RotateAsync(string? presented)
    {
        if (string.IsNullOrWhiteSpace(presented) || presented.Length > 256)
        {
            throw new UnauthorizedException(Expired);
        }

        string hash = Hash(presented);
        DateTime now = Now;
        AuthSession? session = await sessions.FindByTokenHashAsync(hash);
        if (session is null || !session.IsActive(now))
        {
            throw new UnauthorizedException(Expired);
        }

        if (session.RefreshTokenHash != hash)
        {
            // The token this one was replaced by is out there. Within the grace it's a race between two refreshes;
            // after it, someone kept a copy: end the session for whoever holds it.
            if (session.RotatedAt is not { } rotated || now - rotated > RotationGrace)
            {
                await RevokeAsync(session.UserId, session.Id, "reused");
            }

            throw new UnauthorizedException(Expired);
        }

        string next = NewToken();
        DateTime expires = now + RefreshLifetime;
        if (!await sessions.TryRotateAsync(session.Id, hash, Hash(next), now, expires, Trim(client.IpAddress, 64)))
        {
            // Another refresh with the same token got there first.
            throw new UnauthorizedException(Expired);
        }

        session.PreviousTokenHash = hash;
        session.RefreshTokenHash = Hash(next);
        session.RotatedAt = now;
        session.LastUsedAt = now;
        session.ExpiresAt = expires;
        return (session, next);
    }

    public Task MoveAsync(Guid id, string workspaceId) => sessions.SetWorkspaceAsync(id, workspaceId);

    public Task<IReadOnlyList<AuthSession>> ListAsync(string userId) => sessions.ListActiveAsync(userId, Now);

    /// <summary>The longest push token taken: Firebase's are about 160 characters.</summary>
    public const int PushTokenMax = 512;

    /// <summary>
    /// Where this session's person gets push: the phone's token, or null to stop. A token that's blank, too long or has
    /// spaces in it is refused. False when the session has ended or isn't theirs.
    /// </summary>
    public Task<bool> SetPushTokenAsync(string userId, Guid id, string? token)
    {
        if (token is not null && (token.Length is 0 or > PushTokenMax || token.Any(char.IsWhiteSpace)))
        {
            throw new ValidationException("That push token isn't one Firebase gives.");
        }

        return sessions.SetPushTokenAsync(userId, id, token, Now);
    }

    /// <summary>
    /// Where the person's push about <paramref name="workspaceId"/> goes: each of their signed-in phones with push on
    /// that is working in that workspace now. One switched to another workspace gets that one's push instead, so a
    /// tapped notification always opens in the workspace it's about.
    /// </summary>
    public Task<IReadOnlyList<string>> PushTokensAsync(string userId, string workspaceId) => sessions.ListPushTokensAsync(userId, workspaceId, Now);

    /// <summary>
    /// Firebase answered that a token no longer reaches a phone (UNREGISTERED: the app was removed, or its data
    /// cleared): it's taken off its session, so nothing more is sent to it. The session itself stays signed in.
    /// </summary>
    public Task ForgetPushTokenAsync(string token) => sessions.ForgetPushTokenAsync(token, Now);

    public async Task<bool> RevokeAsync(string userId, Guid id, string reason)
    {
        bool revoked = await sessions.RevokeAsync(userId, id, reason, Now);
        cache.Remove(CacheKey(id));
        return revoked;
    }

    /// <summary>Signs the person out everywhere but <paramref name="keep"/> (null: everywhere).</summary>
    public async Task<int> RevokeAllAsync(string userId, Guid? keep, string reason)
    {
        IReadOnlyList<Guid> revoked = await sessions.RevokeAllAsync(userId, keep, reason, Now);
        // Other servers notice within ActiveCheckCache; this one at once.
        foreach (Guid id in revoked)
        {
            cache.Remove(CacheKey(id));
        }

        return revoked.Count;
    }

    /// <summary>
    /// Whether an access token's session still stands. Answered from a short cache, so a revoked session's access
    /// token stops working within <see cref="ActiveCheckCache"/> on every server, and at once on the one that revoked it.
    /// </summary>
    /// <summary>The request comes from the app (X-Yara-Client: mobile).</summary>
    public bool FromApp => Normalize(client.Client) == MobileClient;

    /// <summary>Whether the session is still going and its sign-in proved the device (it may turn on fingerprint log-in).</summary>
    public async Task<bool> IsDeviceVerifiedAsync(Guid id) =>
        await sessions.FindAsync(id) is { } session && session.IsActive(Now) && session.DeviceVerified;

    public async Task<bool> IsActiveAsync(Guid id)
    {
        if (cache.TryGetValue(CacheKey(id), out bool active))
        {
            return active;
        }

        AuthSession? session = await sessions.FindAsync(id);
        active = session?.IsActive(Now) == true;
        cache.Set(CacheKey(id), active, ActiveCheckCache);
        return active;
    }

    /// <summary>32 random bytes, URL-safe.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string CacheKey(Guid id) => $"auth-session:{id}";

    private static string Normalize(string? value) =>
        value?.Trim().ToLowerInvariant() is WebClient or MobileClient ? value.Trim().ToLowerInvariant() : UnknownClient;

    private static string? Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is { } trimmed && trimmed.Length > max ? trimmed[..max] : value.Trim();
}
