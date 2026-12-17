using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Notifications;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Notifications;

public sealed class EfNotificationRepository(IDbContextFactory<ApplicationDbContext> factory) : INotificationRepository
{
    public async Task<bool> AddAsync(UserNotification notification, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        if (notification.DedupeKey is { } key &&
            await db.UserNotifications.AnyAsync(n => n.UserId == notification.UserId && n.DedupeKey == key, ct))
        {
            return false;
        }

        db.UserNotifications.Add(notification);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: ApplicationDbContext.NotificationDedupeConstraint,
        })
        {
            // The same event, delivered twice at once: the other one kept it.
            return false;
        }
    }

    public async Task<IReadOnlyList<UserNotification>> ListAsync(string userId, string workspaceId, int take, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.WorkspaceId == workspaceId)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(take)
            .ToListAsync(ct);
    }

    public async Task<bool> ExistsAsync(string userId, string workspaceId, Guid id, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.UserNotifications.AnyAsync(n => n.Id == id && n.UserId == userId && n.WorkspaceId == workspaceId, ct);
    }

    public async Task<IReadOnlyList<UserNotification>> ListAboutAsync(string userId, string workspaceId, string subjectId,
        IReadOnlyCollection<string> types, DateTime since, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.UserNotifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.SubjectId == subjectId && types.Contains(n.Type) && n.CreatedAt >= since)
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<int> CountUnreadAsync(string userId, string workspaceId, string? type, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        IQueryable<UserNotification> unread = db.UserNotifications
            .Where(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.ReadAt == null && n.ResolvedAt == null);
        if (type is not null) unread = unread.Where(n => n.Type == type);
        return await unread.CountAsync(ct);
    }

    public async Task<int> MarkReadAsync(string userId, string workspaceId, Guid? id, DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        IQueryable<UserNotification> unread = db.UserNotifications
            .Where(n => n.UserId == userId && n.WorkspaceId == workspaceId && n.ReadAt == null);
        if (id is { } one) unread = unread.Where(n => n.Id == one);
        return await unread.ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, now), ct);
    }

    public async Task<IReadOnlyList<string>> ResolveAsync(string workspaceId, string type, string subjectId, string resolution, string? note,
        DateTime now, CancellationToken ct = default)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        IQueryable<UserNotification> open = db.UserNotifications
            .Where(n => n.WorkspaceId == workspaceId && n.Type == type && n.SubjectId == subjectId && n.ResolvedAt == null);
        List<string> people = await open.Select(n => n.UserId).Distinct().ToListAsync(ct);
        if (people.Count == 0) return people;
        await open.ExecuteUpdateAsync(set => set
            .SetProperty(n => n.ResolvedAt, now)
            .SetProperty(n => n.Resolution, resolution)
            .SetProperty(n => n.ResolvedNote, note), ct);
        return people;
    }
}
