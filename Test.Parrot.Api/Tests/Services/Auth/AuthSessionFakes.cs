using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Auth;

/// <summary>Signed-in sessions kept in memory, as EfAuthSessionRepository keeps them in the database.</summary>
public sealed class FakeAuthSessionRepository : IAuthSessionRepository
{
    public List<AuthSession> Sessions { get; } = [];

    public Task AddAsync(AuthSession session, CancellationToken ct = default)
    {
        Sessions.Add(Copy(session)!);
        return Task.CompletedTask;
    }

    public Task<AuthSession?> FindAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(Copy(Sessions.FirstOrDefault(s => s.Id == id)));

    public Task<AuthSession?> FindByTokenHashAsync(string hash, CancellationToken ct = default) =>
        Task.FromResult(Copy(Sessions.FirstOrDefault(s => s.RefreshTokenHash == hash || s.PreviousTokenHash == hash)));

    public Task<bool> TryRotateAsync(Guid id, string expectedHash, string newHash, DateTime now, DateTime expiresAt, string? ipAddress, CancellationToken ct = default)
    {
        AuthSession? session = Sessions.FirstOrDefault(s => s.Id == id && s.RefreshTokenHash == expectedHash && s.RevokedAt == null && s.ExpiresAt > now);
        if (session is null) return Task.FromResult(false);
        session.PreviousTokenHash = expectedHash;
        session.RefreshTokenHash = newHash;
        session.RotatedAt = now;
        session.LastUsedAt = now;
        session.ExpiresAt = expiresAt;
        session.IpAddress = ipAddress ?? session.IpAddress;
        return Task.FromResult(true);
    }

    public Task SetWorkspaceAsync(Guid id, string workspaceId, CancellationToken ct = default)
    {
        if (Sessions.FirstOrDefault(s => s.Id == id) is { } session) session.WorkspaceId = workspaceId;
        return Task.CompletedTask;
    }

    public Task<bool> RevokeAsync(string userId, Guid id, string reason, DateTime now, CancellationToken ct = default)
    {
        AuthSession? session = Sessions.FirstOrDefault(s => s.Id == id && s.UserId == userId && s.RevokedAt == null);
        if (session is null) return Task.FromResult(false);
        (session.RevokedAt, session.RevokedReason) = (now, reason);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<Guid>> RevokeAllAsync(string userId, Guid? keep, string reason, DateTime now, CancellationToken ct = default)
    {
        List<AuthSession> open = [.. Sessions.Where(s => s.UserId == userId && s.RevokedAt == null && s.Id != keep)];
        foreach (AuthSession session in open) (session.RevokedAt, session.RevokedReason) = (now, reason);
        return Task.FromResult<IReadOnlyList<Guid>>([.. open.Select(s => s.Id)]);
    }

    public Task<bool> SetPushTokenAsync(string userId, Guid id, string? token, DateTime now, CancellationToken ct = default)
    {
        if (token is not null)
        {
            foreach (AuthSession other in Sessions.Where(s => s.PushToken == token && s.Id != id)) (other.PushToken, other.PushTokenUpdatedAt) = (null, now);
        }

        AuthSession? session = Sessions.FirstOrDefault(s => s.Id == id && s.UserId == userId && s.IsActive(now));
        if (session is null) return Task.FromResult(false);
        (session.PushToken, session.PushTokenUpdatedAt) = (token, now);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> ListPushTokensAsync(string userId, string workspaceId, DateTime now, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([.. Sessions.Where(s => s.UserId == userId && s.WorkspaceId == workspaceId && s.IsActive(now) && s.PushToken != null)
            .Select(s => s.PushToken!).Distinct()]);

    public Task ForgetPushTokenAsync(string token, DateTime now, CancellationToken ct = default)
    {
        foreach (AuthSession session in Sessions.Where(s => s.PushToken == token)) (session.PushToken, session.PushTokenUpdatedAt) = (null, now);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuthSession>> ListActiveAsync(string userId, DateTime now, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AuthSession>>([.. Sessions.Where(s => s.UserId == userId && s.IsActive(now)).OrderByDescending(s => s.LastUsedAt).Select(s => Copy(s)!)]);

    private static AuthSession? Copy(AuthSession? s) => s is null ? null : new AuthSession
    {
        Id = s.Id, UserId = s.UserId, WorkspaceId = s.WorkspaceId, Client = s.Client, DeviceName = s.DeviceName, IpAddress = s.IpAddress,
        RefreshTokenHash = s.RefreshTokenHash, PreviousTokenHash = s.PreviousTokenHash, RotatedAt = s.RotatedAt, CreatedAt = s.CreatedAt,
        LastUsedAt = s.LastUsedAt, ExpiresAt = s.ExpiresAt, RevokedAt = s.RevokedAt, RevokedReason = s.RevokedReason, DeviceVerified = s.DeviceVerified,
        PushToken = s.PushToken, PushTokenUpdatedAt = s.PushTokenUpdatedAt,
    };
}

public sealed class FixedAuthClient(string client = "web", string? device = "Chrome on macOS", string? ip = "203.0.113.7") : IAuthClientContext
{
    public string Client => client;

    public string? DeviceName => device;

    public string? IpAddress => ip;
}

public static class AuthSessionFixture
{
    public static AuthSessions Sessions(FakeAuthSessionRepository? repository = null, TimeProvider? clock = null, IAuthClientContext? client = null) =>
        new(repository ?? new FakeAuthSessionRepository(), client ?? new FixedAuthClient(),
            Options.Create(new JwtSettings { Secret = new string('s', 40), Issuer = "ParrotApi", Audience = "ParrotApp", RefreshTokenDays = 30 }),
            new MemoryCache(new MemoryCacheOptions()), clock ?? TimeProvider.System);
}
