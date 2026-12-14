using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Tools;

/// <summary>Every statement carries the workspace in its WHERE clause, and every guarded change the revision it expects.</summary>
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

    public async Task<ToolConnection> GetOrAddAsync(string workspaceId, string toolId, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        ToolConnection? found = await db.ToolConnections.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId && c.ToolId == toolId, ct);
        if (found is not null)
        {
            return found;
        }

        ToolConnection added = new ()
        {
            WorkspaceId = workspaceId,
            ToolId = toolId,
            Status = ToolConnectionStatus.SetupIncomplete,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.ToolConnections.Add(added);
        try
        {
            await db.SaveChangesAsync(ct);
            return added;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Started twice at once: the other made the row, so this one uses it.
            await using ApplicationDbContext retry = await factory.CreateDbContextAsync(ct);
            return await retry.ToolConnections.AsNoTracking().FirstAsync(c => c.WorkspaceId == workspaceId && c.ToolId == toolId, ct);
        }
    }

    public async Task<bool> TrySaveGrantAsync(
        string workspaceId, Guid connectionId, string? accountName, IReadOnlyList<string> granted, string refreshTokenEncrypted, string? settingsJson, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        List<string> actions = [.. granted];
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.AccountName, accountName)
                .SetProperty(c => c.GrantedActions, actions)
                .SetProperty(c => c.RefreshTokenEncrypted, refreshTokenEncrypted)
                .SetProperty(c => c.SettingsJson, settingsJson)
                .SetProperty(c => c.UpdatedAt, now)
                .SetProperty(c => c.Revision, c => c.Revision + 1), ct) == 1;
    }

    public async Task<bool> TrySaveSettingsAsync(string workspaceId, Guid connectionId, string? settingsJson, int expectedRevision, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.SettingsJson, settingsJson)
                .SetProperty(c => c.UpdatedAt, now)
                .SetProperty(c => c.Revision, expectedRevision + 1), ct) == 1;
    }

    public async Task<bool> TryConnectAsync(string workspaceId, Guid connectionId, int expectedRevision, string? userId, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision && c.RefreshTokenEncrypted != null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, ToolConnectionStatus.Connected)
                .SetProperty(c => c.ConnectedAt, now)
                .SetProperty(c => c.ConnectedBy, userId)
                .SetProperty(c => c.UpdatedAt, now)
                .SetProperty(c => c.Revision, expectedRevision + 1), ct) == 1;
    }

    public async Task<bool> TryReplaceRefreshTokenAsync(string workspaceId, Guid connectionId, string expectedEncrypted, string refreshTokenEncrypted, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.RefreshTokenEncrypted == expectedEncrypted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.RefreshTokenEncrypted, refreshTokenEncrypted)
                .SetProperty(c => c.UpdatedAt, now), ct) == 1;
    }

    public async Task<bool> TryMarkNeedsAttentionAsync(string workspaceId, Guid connectionId, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Status == ToolConnectionStatus.Connected)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, ToolConnectionStatus.NeedsAttention)
                .SetProperty(c => c.UpdatedAt, now)
                .SetProperty(c => c.Revision, c => c.Revision + 1), ct) == 1;
    }

    public async Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.ToolConnections
            .Where(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision)
            .ExecuteDeleteAsync(ct) == 1;
    }
}
