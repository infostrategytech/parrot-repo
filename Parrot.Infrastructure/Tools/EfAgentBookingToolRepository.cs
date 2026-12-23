using Microsoft.EntityFrameworkCore;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Tools;

/// <summary>Every statement carries the workspace in its WHERE clause, so another workspace's agent is never touched.</summary>
public sealed class EfAgentBookingToolRepository(IDbContextFactory<ApplicationDbContext> factory) : IAgentBookingToolRepository
{
    public async Task<string?> FindAsync(string workspaceId, string agentId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AgentBookingTools.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.AgentId == agentId)
            .Select(t => t.ToolId)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<AgentBookingTool>> ListAsync(string workspaceId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AgentBookingTools.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId)
            .OrderBy(t => t.AgentId)
            .Take(IAgentBookingToolRepository.MaxListed)
            .ToListAsync(ct);
    }

    public async Task SetAsync(string workspaceId, string agentId, string toolId, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        // One statement, so two saves at once leave one row (the later one), never a unique-key error.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "AgentBookingTools" ("WorkspaceId", "AgentId", "ToolId", "UpdatedAt")
            VALUES ({workspaceId}, {agentId}, {toolId}, {now})
            ON CONFLICT ("WorkspaceId", "AgentId") DO UPDATE SET "ToolId" = EXCLUDED."ToolId", "UpdatedAt" = EXCLUDED."UpdatedAt"
            """,
            ct);
    }

    public async Task<bool> TryDeleteAsync(string workspaceId, string agentId, string toolId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.AgentBookingTools
            .Where(t => t.WorkspaceId == workspaceId && t.AgentId == agentId && t.ToolId == toolId)
            .ExecuteDeleteAsync(ct) > 0;
    }
}
