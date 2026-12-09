using Microsoft.EntityFrameworkCore;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Auth;

public sealed class EfTrustedDeviceRepository(IDbContextFactory<ApplicationDbContext> factory) : ITrustedDeviceRepository
{
    public async Task AddAsync(TrustedDevice device, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        db.TrustedDevices.Add(device);
        await db.SaveChangesAsync(ct);
    }

    public async Task<TrustedDevice?> FindAsync(Guid id, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.TrustedDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    public async Task<bool> TouchAsync(Guid id, DateTime now, DateTime expiresAt, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int changed = await db.TrustedDevices
            .Where(d => d.Id == id && d.RevokedAt == null && d.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.LastUsedAt, now).SetProperty(d => d.ExpiresAt, expiresAt), ct);
        return changed == 1;
    }

    public async Task<bool> RevokeAsync(Guid id, string reason, DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int changed = await db.TrustedDevices
            .Where(d => d.Id == id && d.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, now).SetProperty(d => d.RevokedReason, reason), ct);
        return changed == 1;
    }

    public async Task<int> RevokeAllAsync(string userId, string reason, DateTime now, string? deviceName = null, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.TrustedDevices
            .Where(d => d.UserId == userId && d.RevokedAt == null && (deviceName == null || d.DeviceName == deviceName))
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, now).SetProperty(d => d.RevokedReason, reason), ct);
    }
}
