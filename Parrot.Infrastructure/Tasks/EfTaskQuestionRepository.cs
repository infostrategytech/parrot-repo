using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Tasks;

public sealed class EfTaskQuestionRepository(IDbContextFactory<ApplicationDbContext> factory) : ITaskQuestionRepository
{
    public async Task<List<TaskQuestionEntry>> ListAsync(string workspaceId, string? partyId, IReadOnlySet<Guid>? reach, int? taskNumber,
        bool openOnly, int limit, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);

        IQueryable<WorkTaskQuestion> asked = db.WorkTaskQuestions.AsNoTracking().Where(q => q.WorkspaceId == workspaceId);
        if (partyId is not null) asked = asked.Where(q => q.AskedById == partyId || q.AskedOfId == partyId);
        if (openOnly) asked = asked.Where(q => q.ClosedAt == null);

        IQueryable<WorkTask> scoped = db.WorkTasks.AsNoTracking().Where(t => t.WorkspaceId == workspaceId);
        if (taskNumber is { } number) scoped = scoped.Where(t => t.Number == number);
        if (reach is not null)
        {
            List<Guid> reachable = [.. reach];
            scoped = scoped.Where(t => t.ConnectionId == null || reachable.Contains(t.ConnectionId.Value));
        }

        return await asked
            .Join(scoped, q => q.TaskId, t => t.Id, (q, t) => new { Question = q, t.Number, t.ConnectionId, t.CustomerSender })
            .OrderByDescending(row => row.Question.AskedAt)
            .Take(limit)
            .Select(row => new TaskQuestionEntry(row.Question, row.Number, row.ConnectionId, row.CustomerSender))
            .ToListAsync(ct);
    }

    public async Task<TaskQuestionEntry?> FindByAskRequestAsync(string workspaceId, Guid requestId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.WorkTaskQuestions.AsNoTracking()
            .Where(q => q.WorkspaceId == workspaceId && q.AskRequestId == requestId)
            .Join(db.WorkTasks.Where(t => t.WorkspaceId == workspaceId), q => q.TaskId, t => t.Id,
                (q, t) => new TaskQuestionEntry(q, t.Number, t.ConnectionId, t.CustomerSender))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<TaskQuestionEntry?> AskAsync(string workspaceId, int taskNumber,
        Func<WorkTask, IReadOnlyList<WorkTaskQuestion>, (WorkTaskQuestion Question, WorkTaskEvent Entry)> ask, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        WorkTask? task = await db.WorkTasks.AsNoTracking().FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Number == taskNumber, ct);
        if (task is null) return null;

        List<WorkTaskQuestion> open = await db.WorkTaskQuestions.AsNoTracking()
            .Where(q => q.TaskId == task.Id && q.ClosedAt == null)
            .ToListAsync(ct);
        (WorkTaskQuestion question, WorkTaskEvent entry) = ask(task, open);
        question.TaskId = task.Id;
        entry.TaskId = task.Id;
        db.WorkTaskQuestions.Add(question);
        db.WorkTaskEvents.Add(entry);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // The same ask sent twice at once, or a second open question to the same person: the check above lost the race.
            throw new ConflictException("You've already asked them about this task. Refresh to see it.");
        }

        return new TaskQuestionEntry(question, task.Number, task.ConnectionId, task.CustomerSender);
    }

    public async Task<TaskQuestionEntry?> ChangeAsync(string workspaceId, int taskNumber, Guid questionId,
        Func<WorkTask, WorkTaskQuestion, WorkTaskEvent?> change, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        WorkTask? task = await db.WorkTasks.AsNoTracking().FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Number == taskNumber, ct);
        if (task is null) return null;
        WorkTaskQuestion? question = await db.WorkTaskQuestions
            .FirstOrDefaultAsync(q => q.Id == questionId && q.TaskId == task.Id && q.WorkspaceId == workspaceId, ct);
        if (question is null) return null;

        WorkTaskEvent? entry = change(task, question);
        if (entry is not null)
        {
            entry.TaskId = task.Id;
            db.WorkTaskEvents.Add(entry);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This question changed. Refresh and try again.");
        }

        return new TaskQuestionEntry(question, task.Number, task.ConnectionId, task.CustomerSender);
    }

    public async Task CloseOpenForTaskAsync(Guid taskId, DateTime at, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await db.WorkTaskQuestions
            .Where(q => q.TaskId == taskId && q.ClosedAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(q => q.ClosedAt, at)
                .SetProperty(q => q.UpdatedAt, at)
                .SetProperty(q => q.Revision, q => q.Revision + 1), ct);
    }
}
