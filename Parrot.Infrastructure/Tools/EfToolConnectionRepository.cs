using Microsoft.EntityFrameworkCore;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Tools;

/// <summary>Every statement carries the workspace in its WHERE clause, and every change the revision it expects.</summary>
public sealed class EfToolConnectionRepository(IDbContextFactory<ApplicationDbContext> factory) : IToolConnectionRepository
{
    public async Task<IReadOnlyList<ToolConnection>> GetByWorkspaceAsync(string workspaceId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections.AsNoTracking()
            .Where(c => c.WorkspaceId == workspaceId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<ToolConnection?> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.Id == connectionId, ct);
    }

    public async Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision)
            .ExecuteDeleteAsync(ct) == 1;
    }
}
