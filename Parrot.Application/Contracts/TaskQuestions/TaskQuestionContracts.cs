using Parrot.Application.Tasks;

namespace Parrot.Application.Contracts.TaskQuestions;

/// <summary>
/// A question about a task, as the person who asked, the person asked and the workspace's owner read it.
/// <paramref name="ConnectionId"/> and <paramref name="Sender"/> are the task's conversation; both null for a task
/// with no conversation. Send <paramref name="Revision"/> back with the next change.
/// </summary>
public sealed record TaskQuestionResponse(
    Guid Id,
    int TaskNumber,
    Guid? ConnectionId,
    string? Sender,
    string Text,
    TaskPersonResponse AskedBy,
    TaskPersonResponse AskedOf,
    int Revision,
    DateTime AskedAt,
    DateTime UpdatedAt,
    string? Answer,
    DateTime? AnsweredAt,
    bool Closed,
    DateTime? ClosedAt);

/// <summary>A teammate who can be asked about a task: they work tasks and their channels reach its conversation.</summary>
/// <param name="Role">Their role as the team page names it.</param>
/// <param name="CanReply">They may send replies to customers themselves.</param>
public sealed record TaskTeammateResponse(string Id, string Name, string Role, bool CanReply);

/// <summary><paramref name="RequestId"/> is the screen's own: sending the same ask twice asks once.</summary>
public sealed record AskTaskQuestionRequest(Guid RequestId, string? PersonId, string? Text);

/// <summary><paramref name="Revision"/> is the one the screen read.</summary>
public sealed record AnswerTaskQuestionRequest(Guid RequestId, int Revision, string? Text);

/// <summary><paramref name="Revision"/> is the one the screen read.</summary>
public sealed record CloseTaskQuestionRequest(Guid RequestId, int Revision);

/// <summary>
/// Pushed live to the person who asked, the person asked and the workspace's owner when a question changes, so their
/// screens read it again. Never the words: they come from the read. <paramref name="Change"/> is asked, answered or
/// closed; <paramref name="By"/> made it.
/// </summary>
public sealed record TaskQuestionChangedEvent(
    Guid QuestionId,
    int TaskNumber,
    string Change,
    TaskPersonResponse By,
    TaskPersonResponse AskedBy,
    TaskPersonResponse AskedOf);
