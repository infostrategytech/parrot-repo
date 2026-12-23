using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Tools;

/// <summary>Keyed by workspace and id, so one workspace's request id can never meet another's.</summary>
public sealed class EfCalendarEventRepository(IDbContextFactory<ApplicationDbContext> factory) : ICalendarEventRepository
{
    public async Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.CalendarEvents.AsNoTracking().FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId && e.Id == id, ct);
    }

    public async Task<bool> TryAddAsync(CalendarEvent calendarEvent, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        db.CalendarEvents.Add(calendarEvent);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    public async Task<bool> TryCancelAsync(string workspaceId, Guid id, DateTime cancelledAt, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int rows = await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CancelledAt, cancelledAt), ct);
        return rows > 0;
    }

    public async Task<bool> TryUpdateTimesAsync(string workspaceId, Guid id, DateTime startsAt, DateTime endsAt, string timeZone, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int rows = await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.StartsAt, startsAt)
                .SetProperty(e => e.EndsAt, endsAt)
                .SetProperty(e => e.TimeZone, timeZone), ct);
        return rows > 0;
    }

    public async Task<bool> TrySetProductAsync(string workspaceId, Guid id, Guid productId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int rows = await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId && e.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProductId, productId), ct);
        return rows > 0;
    }

    public async Task<bool> TrySetBookingAsync(string workspaceId, Guid id, string externalId, DateTime startsAt, DateTime endsAt, string? link, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int rows = await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ExternalId, externalId)
                .SetProperty(e => e.StartsAt, startsAt)
                .SetProperty(e => e.EndsAt, endsAt)
                .SetProperty(e => e.Link, link), ct);
        return rows > 0;
    }

    public async Task<bool> TryDeleteUnbookedAsync(string workspaceId, Guid id, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId && e.Id == id && e.ExternalId == null && e.ToolId == ToolCatalog.CalCom)
            .ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<bool> HasOverlapAsync(string workspaceId, DateTime startsAt, DateTime endsAt, Guid? excludeId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.CalendarEvents
            .Where(e => e.WorkspaceId == workspaceId
                && (e.ToolId == null || e.ToolId == ToolCatalog.GoogleCalendar)
                && e.CancelledAt == null
                && (excludeId == null || e.Id != excludeId)
                && e.StartsAt < endsAt
                && e.EndsAt > startsAt)
            .AnyAsync(ct);
    }
}
