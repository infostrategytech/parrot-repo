using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Logging;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tasks;

/// <summary>
/// Questions about a task from one teammate to another (designer, 15 November 2026: keep it simple). Whoever asks
/// keeps the task; the person asked answers once; the asker closes it when they've used the answer. Only those two
/// and the workspace's owner read the words: the task's history says only who asked whom and who answered.
/// Anything outside the caller's reach, and a question that isn't theirs to read, is not found, as one that
/// doesn't exist.
/// </summary>
public sealed class TaskQuestionService(
    ITaskQuestionRepository questions,
    TaskService tasks,
    ITaskQuestionNotifier notifier,
    TimeProvider clock,
    IAppLogger<TaskQuestionService> logger)
{
    /// <summary>What <see cref="TaskQuestionChangedEvent.Change"/> says happened.</summary>
    public const string Asked = "asked";
    public const string Answered = "answered";
    public const string Closed = "closed";

    public const int MaxText = 1000;

    /// <summary>How many questions a list carries.</summary>
    public const int Listed = 200;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The open questions the person asked or was asked; every open question for the owner.</summary>
    public async Task<List<TaskQuestionResponse>> ListAsync(string workspaceId, string userId, WorkspaceAccess access, CancellationToken ct)
    {
        List<TaskQuestionEntry> found = await questions.ListAsync(workspaceId, access.IsOwner ? null : userId,
            access.AllowedConnections, taskNumber: null, openOnly: true, Listed, ct);
        return [.. found.Select(ToResponse)];
    }

    /// <summary>A task's questions, open and closed, that the person may read.</summary>
    public async Task<List<TaskQuestionResponse>> ForTaskAsync(string workspaceId, string userId, WorkspaceAccess access, int number, CancellationToken ct)
    {
        await ReachableTaskAsync(workspaceId, access, number, ct);
        List<TaskQuestionEntry> found = await questions.ListAsync(workspaceId, access.IsOwner ? null : userId,
            access.AllowedConnections, number, openOnly: false, Listed, ct);
        return [.. found.Select(ToResponse)];
    }

    /// <summary>
    /// Who works tasks and whose channels reach this one: who it can be passed to or asked about. The person asking
    /// is in it, so a menu can offer them the task; they can't ask themselves.
    /// </summary>
    public async Task<List<TaskTeammateResponse>> TeammatesAsync(string workspaceId, WorkspaceAccess access, int number, CancellationToken ct)
    {
        TaskResponse task = await ReachableTaskAsync(workspaceId, access, number, ct);
        List<TaskTeammate> reaching = [.. (await tasks.TeammatesAsync(workspaceId)).Where(t => Reaches(task.Customer?.ConnectionId, t.Access.AllowedConnections))];
        return [.. reaching.Select(t => new TaskTeammateResponse(t.Person.Id, t.Person.Name, t.Access.Role, t.Access.Can(WorkspacePermissions.ConversationsReply)))];
    }

    public async Task<TaskQuestionResponse> AskAsync(string workspaceId, string userId, WorkspaceAccess access, int number,
        AskTaskQuestionRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) throw new ValidationException("Try that again.");
        string text = Text(request.Text, "Write your question.");
        string personId = request.PersonId?.Trim() ?? "";
        if (personId.Length == 0) throw new ValidationException("Choose who to ask.");
        if (personId == userId) throw new ValidationException("Choose someone else to ask.");

        // Sent twice: the first one asked.
        if (await questions.FindByAskRequestAsync(workspaceId, request.RequestId, ct) is { } sent && sent.Question.AskedById == userId)
            return ToResponse(sent);

        List<TaskTeammate> team = await tasks.TeammatesAsync(workspaceId);
        TaskPersonResponse me = team.FirstOrDefault(t => t.Person.Id == userId)?.Person
            ?? throw new ForbiddenException("You can't ask about tasks in this workspace.");

        TaskQuestionEntry? asked = await questions.AskAsync(workspaceId, number, (task, open) =>
        {
            if (!Reaches(task.ConnectionId, access.AllowedConnections)) throw new NotFoundException("Task not found.");
            if (task.IsClosed) throw new ValidationException("This task is closed, so there's nothing to ask about.");
            TaskTeammate person = team.FirstOrDefault(t => t.Person.Id == personId && t.Person.Id != userId && Reaches(task.ConnectionId, t.Access.AllowedConnections))
                ?? throw new ValidationException("That person can't be asked about this task.");
            if (open.Any(q => q.AskedById == userId && q.AskedOfId == personId))
                throw new ConflictException($"You've already asked {person.Person.Name} about this task. Wait for their answer, or close that question first.");

            WorkTaskQuestion question = new()
            {
                WorkspaceId = workspaceId,
                TaskId = task.Id,
                Text = text,
                AskedById = me.Id,
                AskedByName = me.Name,
                AskedOfId = person.Person.Id,
                AskedOfName = person.Person.Name,
                AskedAt = Now,
                UpdatedAt = Now,
                AskRequestId = request.RequestId,
                LastRequestId = request.RequestId,
            };
            return (question, Event(WorkTaskActions.Asked, me, person.Person));
        }, ct) ?? throw new NotFoundException("Task not found.");

        logger.LogInformation("task_question.asked WorkspaceId={WorkspaceId} TaskNumber={TaskNumber} QuestionId={QuestionId} AskedById={AskedById} AskedOfId={AskedOfId}",
            workspaceId, number, asked.Question.Id, asked.Question.AskedById, asked.Question.AskedOfId);
        await NotifyAsync(workspaceId, asked, Asked, userId, ct);
        return ToResponse(asked);
    }

    public async Task<TaskQuestionResponse> AnswerAsync(string workspaceId, string userId, WorkspaceAccess access, int number, Guid questionId,
        AnswerTaskQuestionRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) throw new ValidationException("Try that again.");
        string text = Text(request.Text, "Write your answer.");

        TaskQuestionEntry answered = await ChangeAsync(workspaceId, userId, access, number, questionId, request.RequestId, request.Revision, (question, me) =>
        {
            if (question.AskedOfId != userId) throw new ForbiddenException("Only the person asked can answer this question.");
            if (question.IsClosed) throw new ConflictException("This question is closed.");
            if (question.IsAnswered) throw new ConflictException("This question has already been answered.");

            question.Answer = text;
            question.AnsweredAt = Now;
            return Event(WorkTaskActions.Answered, me, new TaskPersonResponse(question.AskedById, question.AskedByName));
        }, ct);

        logger.LogInformation("task_question.answered WorkspaceId={WorkspaceId} TaskNumber={TaskNumber} QuestionId={QuestionId}", workspaceId, number, questionId);
        await NotifyAsync(workspaceId, answered, Answered, userId, ct);
        return ToResponse(answered);
    }

    /// <summary>The asker is done with it: used the answer, or no longer needs one. Closing a closed one changes nothing.</summary>
    public async Task<TaskQuestionResponse> CloseAsync(string workspaceId, string userId, WorkspaceAccess access, int number, Guid questionId,
        CloseTaskQuestionRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) throw new ValidationException("Try that again.");

        TaskQuestionEntry closed = await ChangeAsync(workspaceId, userId, access, number, questionId, request.RequestId, request.Revision, (question, _) =>
        {
            if (question.AskedById != userId) throw new ForbiddenException("Only the person who asked can close this question.");
            question.ClosedAt = Now;
            question.ClosedById = userId;
            return null;
        }, ct, skipWhenClosed: true);

        logger.LogInformation("task_question.closed WorkspaceId={WorkspaceId} TaskNumber={TaskNumber} QuestionId={QuestionId}", workspaceId, number, questionId);
        await NotifyAsync(workspaceId, closed, Closed, userId, ct);
        return ToResponse(closed);
    }

    private Task NotifyAsync(string workspaceId, TaskQuestionEntry entry, string change, string userId, CancellationToken ct)
    {
        WorkTaskQuestion q = entry.Question;
        TaskPersonResponse askedBy = new(q.AskedById, q.AskedByName);
        TaskPersonResponse askedOf = new(q.AskedOfId, q.AskedOfName);
        TaskPersonResponse by = userId == q.AskedOfId ? askedOf : askedBy;
        return notifier.ChangedAsync(workspaceId, entry.ConnectionId, new TaskQuestionChangedEvent(q.Id, entry.TaskNumber, change, by, askedBy, askedOf), ct);
    }

    // Loads and checks the question is the person's to read, then applies the change once: a repeat of the last
    // request returns it as it is, and a screen that read an older revision is told to refresh.
    private async Task<TaskQuestionEntry> ChangeAsync(string workspaceId, string userId, WorkspaceAccess access, int number, Guid questionId,
        Guid requestId, int revision, Func<WorkTaskQuestion, TaskPersonResponse, WorkTaskEvent?> change, CancellationToken ct, bool skipWhenClosed = false)
    {
        TaskQuestionEntry? entry = await questions.ChangeAsync(workspaceId, number, questionId, (task, question) =>
        {
            if (!Reaches(task.ConnectionId, access.AllowedConnections) || !CanRead(question, userId, access))
                throw new NotFoundException("Question not found.");
            if (question.LastRequestId == requestId || skipWhenClosed && question.IsClosed) return null;
            if (question.Revision != revision) throw new ConflictException("This question changed. Refresh and try again.");

            TaskPersonResponse me = new(userId, question.AskedById == userId ? question.AskedByName : question.AskedOfName);
            WorkTaskEvent? history = change(question, me);
            question.Revision++;
            question.UpdatedAt = Now;
            question.LastRequestId = requestId;
            return history;
        }, ct);
        return entry ?? throw new NotFoundException("Question not found.");
    }

    // The task, if the person's channels reach it: one they can't reach is not found, as one that doesn't exist.
    private async Task<TaskResponse> ReachableTaskAsync(string workspaceId, WorkspaceAccess access, int number, CancellationToken ct) =>
        await tasks.FindAsync(workspaceId, access.AllowedConnections, number, ct) ?? throw new NotFoundException("Task not found.");

    private static bool CanRead(WorkTaskQuestion question, string userId, WorkspaceAccess access) =>
        access.IsOwner || question.AskedById == userId || question.AskedOfId == userId;

    private static bool Reaches(Guid? connectionId, IReadOnlySet<Guid>? reach) =>
        reach is null || connectionId is not { } connection || reach.Contains(connection);

    private static string Text(string? raw, string missing)
    {
        string text = raw?.Trim() ?? "";
        if (text.Length == 0) throw new ValidationException(missing);
        return text.Length > MaxText ? throw new ValidationException("Keep it under 1,000 characters.") : text;
    }

    private WorkTaskEvent Event(string action, TaskPersonResponse who, TaskPersonResponse other) =>
        new() { Action = action, Who = who.Name, WhoId = who.Id, At = Now, Value = other.Name, TargetId = other.Id };

    public static TaskQuestionResponse ToResponse(TaskQuestionEntry entry)
    {
        WorkTaskQuestion q = entry.Question;
        return new TaskQuestionResponse(q.Id, entry.TaskNumber, entry.ConnectionId, entry.Sender, q.Text,
            new TaskPersonResponse(q.AskedById, q.AskedByName), new TaskPersonResponse(q.AskedOfId, q.AskedOfName),
            q.Revision, q.AskedAt, q.UpdatedAt, q.Answer, q.AnsweredAt, q.IsClosed, q.ClosedAt);
    }
}
