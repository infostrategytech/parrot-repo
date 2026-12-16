using Microsoft.Extensions.Logging;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Tasks;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Application.Notifications;

/// <summary>
/// A teammate's question about a task, into the bell and onto the phone: the person asked gets "A teammate asked you a
/// question." (pushed: it needs them); when it's answered that one is done, and the person who asked gets "Your question
/// has an answer."; when it's closed it's done. Then the live screens are told, as before (<paramref name="inner"/>).
/// A notification that can't be sent never stops the question.
/// </summary>
public sealed class NotifyingTaskQuestionNotifier(ITaskQuestionNotifier inner, NotificationService notifications,
    ILogger<NotifyingTaskQuestionNotifier> logger) : ITaskQuestionNotifier
{
    public const string Place = "Tasks";

    public static string TaskHref(int number) => $"/dashboard/tasks/T-{number}";

    public async Task ChangedAsync(string workspaceId, Guid? connectionId, TaskQuestionChangedEvent change, CancellationToken ct)
    {
        try
        {
            await NotifyAsync(workspaceId, change, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "notifications.task_question_failed QuestionId={QuestionId} Change={Change}", change.QuestionId, change.Change);
        }

        await inner.ChangedAsync(workspaceId, connectionId, change, ct);
    }

    private async Task NotifyAsync(string workspaceId, TaskQuestionChangedEvent change, CancellationToken ct)
    {
        string question = change.QuestionId.ToString();
        string task = $"T-{change.TaskNumber}";
        switch (change.Change)
        {
            case "asked" when change.AskedOf.Id != change.AskedBy.Id:
                await notifications.NotifyAsync(new Notice(workspaceId, NotificationType.TeamQuestionAsked, AlertGroup.NeedsYou,
                    NotificationKind.Action, NotificationMark.Team, Place, TaskHref(change.TaskNumber),
                    Detail: $"{Name(change.AskedBy)} asked about task {task}", SubjectId: question,
                    DedupeKey: $"question-asked:{question}"), [change.AskedOf.Id], ct);
                break;

            case "answered":
                await notifications.ResolveAsync(workspaceId, NotificationType.TeamQuestionAsked, question, NotificationResolution.Answered, ct: ct);
                if (change.AskedBy.Id != change.By.Id)
                {
                    await notifications.NotifyAsync(new Notice(workspaceId, NotificationType.TeamQuestionAnswered, AlertGroup.Tasks,
                        NotificationKind.Update, NotificationMark.Team, Place, TaskHref(change.TaskNumber),
                        Detail: $"{Name(change.By)} answered about task {task}", SubjectId: question,
                        DedupeKey: $"question-answered:{question}"), [change.AskedBy.Id], ct);
                }
                break;

            case "closed":
                NotificationResolution how = change.By.Id == change.AskedBy.Id ? NotificationResolution.Withdrawn : NotificationResolution.Completed;
                await notifications.ResolveAsync(workspaceId, NotificationType.TeamQuestionAsked, question, how, ct: ct);
                break;
        }
    }

    private static string Name(TaskPersonResponse person) => string.IsNullOrWhiteSpace(person.Name) ? "A teammate" : person.Name.Trim();
}
