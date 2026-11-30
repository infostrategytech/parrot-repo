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
}
