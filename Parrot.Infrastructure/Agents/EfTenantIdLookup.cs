using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Agents;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Agents;

public sealed class EfTenantIdLookup(IDbContextFactory<ApplicationDbContext> factory, IMemoryCache cache) : ITenantIdLookup
{
    // A workspace's owner never changes, and every AI service call asks, so the answer is kept a while.
    private static readonly TimeSpan IdentityFreshFor = TimeSpan.FromMinutes(10);

    public async Task<string?> FindOwnerIdAsync(string workspaceId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        Workspace? workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        return workspace?.OwnerId;
    }

    public async Task<AiServiceIdentity?> FindAiServiceIdentityAsync(string workspaceOrOwnerId, CancellationToken ct)
    {
        string key = $"ai_service_identity:{workspaceOrOwnerId}";
        if (cache.TryGetValue(key, out AiServiceIdentity? cached) && cached is not null)
            return cached;

        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        // A workspace id first: on accounts from before workspaces it is also the owner's user id.
        AiServiceIdentity? found = await db.Workspaces.AsNoTracking()
            .Where(w => w.Id == workspaceOrOwnerId)
            .Select(w => new AiServiceIdentity(w.OwnerId, w.Id))
            .FirstOrDefaultAsync(ct)
            ?? await db.Workspaces.AsNoTracking()
                .Where(w => w.OwnerId == workspaceOrOwnerId)
                .OrderBy(w => w.CreatedAt)
                .Select(w => new AiServiceIdentity(w.OwnerId, w.Id))
                .FirstOrDefaultAsync(ct);

        if (found is not null)
            cache.Set(key, found, IdentityFreshFor);
        return found;
    }
}
