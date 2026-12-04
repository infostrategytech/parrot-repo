namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Portable task-led Inbox boundary. Implementations must authorise the workspace and viewer.</summary>
public sealed record InboxLinkedTask(InboxConversationKey Conversation, string CustomerName, string Channel, InboxCustomerTask Task);
public sealed record InboxTaskColleague(InboxTaskPerson Person, string Role, bool CanReply);
public sealed record InboxTaskQuestion(string Id, string TaskId, InboxConversationKey Conversation, string Text,
    InboxTaskPerson AskedBy, InboxTaskPerson AskedOf, int Revision, DateTimeOffset UpdatedAt, string? Answer = null, bool Closed = false)
{
    public bool Waits(string viewer) => !Closed && (Answer is null ? AskedOf.Id == viewer : AskedBy.Id == viewer);
}
public enum InboxQuestionAction { Ask, Answer, Close }
public sealed record InboxQuestionCommand(Guid RequestId, InboxQuestionAction Action, string TaskId,
    string? QuestionId = null, int Revision = 0, string? Text = null, string? PersonId = null)
{
    public const int MaxLength = 1000;
    public string? Validate() => RequestId == Guid.Empty || string.IsNullOrWhiteSpace(TaskId) ? "Open the task again."
        : Action == InboxQuestionAction.Ask && string.IsNullOrWhiteSpace(PersonId) ? "Choose who to ask."
        : Action is InboxQuestionAction.Ask or InboxQuestionAction.Answer && string.IsNullOrWhiteSpace(Text) ? "Write your question or answer."
        : Text?.Trim().Length > MaxLength ? "Keep it under 1,000 characters."
        : Action != InboxQuestionAction.Ask && (string.IsNullOrWhiteSpace(QuestionId) || Revision < 1) ? "Refresh before trying again."
        : !Enum.IsDefined(Action) ? "This action isn't available." : null;
}
public sealed record InboxPassTask(Guid RequestId, string TaskId, int Revision, string PersonId, string? Note = null);
/// <summary>A line in a chat for something done to its tasks, as the web Inbox shows them ("Adaeze answered Kora.",
/// "Adaeze passed the order to Tolu."): status, owner and the agent's question only, never urgency, dates or notes.</summary>
public sealed record InboxChatEvent(string Id, InboxConversationKey Conversation, string Text, DateTimeOffset At);
public sealed record InboxWorkSnapshot(IReadOnlyList<InboxLinkedTask> Tasks, IReadOnlyList<InboxTaskQuestion> Questions,
    IReadOnlyList<InboxChatEvent>? Events = null)
{
    public static readonly InboxWorkSnapshot Empty = new([], []);
    public IEnumerable<InboxLinkedTask> For(InboxConversationKey key) => Tasks.Where(item => item.Conversation == key);
    public IEnumerable<InboxChatEvent> EventsFor(InboxConversationKey key) => (Events ?? []).Where(item => item.Conversation == key);
    public bool Needs(string viewer, InboxConversationKey key) =>
        For(key).Any(item => InboxWorkRules.NeedsAction(item.Task) && (item.Task.AssigneeId is null || item.Task.AssigneeId == viewer))
        || Questions.Any(item => item.Conversation == key && item.Waits(viewer));
}
public static class InboxWorkRules
{
    public static bool NeedsAction(InboxCustomerTask task) => task.Status is "Open" or "In progress";
    /// <summary>Tasks' Mine, and the Tasks tab's badge: yours to do now, or a teammate's question waiting on you.</summary>
    public static IEnumerable<InboxLinkedTask> Mine(InboxWorkSnapshot work, string viewer) => work.Tasks.Where(item => item.Task.Kind != "Question" &&
        (NeedsAction(item.Task) && item.Task.AssigneeId == viewer || work.Questions.Any(question => question.TaskId == item.Task.Id && question.Waits(viewer))));
    public static string AppendAnswer(string draft, string answer) => string.IsNullOrWhiteSpace(draft) ? answer : draft.TrimEnd() + "\n" + answer;
}
public interface IInboxTaskWork
{
    bool Available { get; }
    event Action<string>? Changed;
    Task<InboxWorkSnapshot> ReadWorkAsync(string workspace, CancellationToken token);
    Task<IReadOnlyList<InboxTaskColleague>> PeopleAsync(string workspace, string taskId, CancellationToken token);
    Task<InboxTaskQuestion> QuestionAsync(string workspace, InboxQuestionCommand command, CancellationToken token);
    /// <summary>Atomic reassignment plus optional note; does not complete or duplicate the task.</summary>
    Task<InboxLinkedTask> PassAsync(string workspace, InboxPassTask command, CancellationToken token);
}
public sealed class UnavailableInboxTaskWork : IInboxTaskWork
{
    public bool Available => false;
    public event Action<string>? Changed { add { } remove { } }
    public Task<InboxWorkSnapshot> ReadWorkAsync(string workspace, CancellationToken token) => Task.FromResult(InboxWorkSnapshot.Empty);
    public Task<IReadOnlyList<InboxTaskColleague>> PeopleAsync(string workspace, string taskId, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxTaskColleague>>([]);
    public Task<InboxTaskQuestion> QuestionAsync(string workspace, InboxQuestionCommand command, CancellationToken token) => throw new NotSupportedException("Teammate questions aren't connected yet.");
    public Task<InboxLinkedTask> PassAsync(string workspace, InboxPassTask command, CancellationToken token) => throw new NotSupportedException("Passing tasks on isn't connected yet.");
}
