using Microsoft.EntityFrameworkCore;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Auth;

public sealed class EfAuthSessionRepository(IDbContextFactory<ApplicationDbContext> factory) : IAuthSessionRepository
{
    public async Task AddAsync(AuthSession session, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        db.AuthSessions.Add(session);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AuthSession?> FindAsync(Guid id, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AuthSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
    }

    public async Task<AuthSession?> FindByTokenHashAsync(string hash, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AuthSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.RefreshTokenHash == hash || s.PreviousTokenHash == hash, ct);
    }

    public async Task<bool> TryRotateAsync(Guid id, string expectedHash, string newHash, DateTime now, DateTime expiresAt, string? ipAddress, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int changed = await db.AuthSessions
            .Where(s => s.Id == id && s.RefreshTokenHash == expectedHash && s.RevokedAt == null && s.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.PreviousTokenHash, expectedHash)
                .SetProperty(s => s.RefreshTokenHash, newHash)
                .SetProperty(s => s.RotatedAt, now)
                .SetProperty(s => s.LastUsedAt, now)
                .SetProperty(s => s.ExpiresAt, expiresAt)
                .SetProperty(s => s.IpAddress, s => ipAddress ?? s.IpAddress), ct);
        return changed == 1;
    }

    public async Task SetWorkspaceAsync(Guid id, string workspaceId, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await db.AuthSessions.Where(s => s.Id == id).ExecuteUpdateAsync(set => set.SetProperty(s => s.WorkspaceId, workspaceId), ct);
    }

    public async Task<bool> RevokeAsync(string userId, Guid id, string reason, DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int changed = await db.AuthSessions
            .Where(s => s.Id == id && s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now).SetProperty(s => s.RevokedReason, reason), ct);
        return changed == 1;
    }

    public async Task<IReadOnlyList<Guid>> RevokeAllAsync(string userId, Guid? keep, string reason, DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        IQueryable<AuthSession> open = db.AuthSessions.Where(s => s.UserId == userId && s.RevokedAt == null && (keep == null || s.Id != keep));
        List<Guid> ids = await open.Select(s => s.Id).ToListAsync(ct);
        if (ids.Count > 0)
        {
            await db.AuthSessions.Where(s => ids.Contains(s.Id) && s.RevokedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now).SetProperty(s => s.RevokedReason, reason), ct);
        }

        return ids;
    }

    public async Task<IReadOnlyList<AuthSession>> ListActiveAsync(string userId, DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AuthSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastUsedAt)
            .ToListAsync(ct);
    }
}
