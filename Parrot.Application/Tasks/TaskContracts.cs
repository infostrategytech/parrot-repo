using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

/// <summary>
/// The customer a task is for: from a conversation (its connection and the
/// customer's sender id), or someone the Inbox doesn't know, with a name and a number.
/// </summary>
public sealed record TaskCustomerDto(string Name, string? Channel, string? Contact, Guid? ConnectionId, string? Sender);

/// <summary>A person on the team a task can be given to.</summary>
public sealed record TaskPersonResponse(string Id, string Name);

/// <summary>Something that happened to a task. <paramref name="Action"/> is one of <see cref="WorkTaskActions"/>.</summary>
public sealed record TaskEventResponse(
    DateTime At,
    string Action,
    string Who,
    string? WhoId,
    string? Value,
    string? TargetId,
    string? Note);

/// <summary>
/// A task's payment. <paramref name="State"/> is the wallet's Paid, or ToCheck when it doesn't match the order and
/// <paramref name="Problem"/> says how; or the team's PayOnDelivery, and Collected once they say it was paid.
/// </summary>
public sealed record TaskPaymentResponse(
    string State,
    decimal Amount,
    string Currency,
    DateTime? PaidAt,
    string? Reference,
    string? TransactionId,
    Guid? OrderId,
    string? Problem,
    string? CollectedBy = null,
    decimal? Rest = null,
    DateTime? RestDueAt = null,
    DateTime? RestRequestedAt = null,
    DateTime? CollectRemindedAt = null);

/// <summary>
/// A task as the screens read it. <paramref name="Kind"/> and <paramref name="State"/>
/// are the names of <see cref="WorkTaskKind"/> and <see cref="WorkTaskState"/>; the
/// history is newest first. <paramref name="Stage"/> is its status in its type's words, by code
/// (one of <see cref="WorkTaskStages.For"/>), and <paramref name="StageLabel"/> how the screens name it.
/// </summary>
public sealed record TaskResponse(
    Guid Id,
    int Number,
    string Kind,
    string Title,
    string? Summary,
    TaskCustomerDto? Customer,
    string? Address,
    string RaisedBy,
    string? RaisedById,
    bool RaisedByAgent,
    DateTime RaisedAt,
    string? RaisedInMessageId,
    TaskPersonResponse? Assignee,
    string State,
    bool Urgent,
    DateTime? DueAt,
    bool DueHasTime,
    List<WorkTaskLine> Lines,
    decimal? Total,
    List<TaskEventResponse> History,
    DateTime LastActivityAt,
    string Stage = "",
    string StageLabel = "",
    TaskPaymentResponse? Payment = null,
    DateTime? ValidUntil = null);

/// <summary>A status a type of task can have, as the menus list it, with what it means for the agent.</summary>
public sealed record TaskStageResponse(
    string Code,
    string Label,
    string State,
    string? Under,
    string Meaning,
    string ForCustomer,
    bool HandOver);

/// <summary>A type of task and its statuses, in menu order.</summary>
public sealed record TaskKindStagesResponse(string Kind, List<TaskStageResponse> Stages);

/// <summary>Who tasks can be given to in the workspace, and which of them is asking.</summary>
public sealed record TaskTeamResponse(TaskPersonResponse Me, List<TaskPersonResponse> People);

/// <summary>
/// What a person enters for a task, when adding it and when editing it. Editing
/// changes what was entered (title, kind, what's needed, customer, where, lines,
/// total); urgency, due date and assignee have their own changes.
/// </summary>
public sealed record SaveTaskRequest(
    string Kind,
    string Title,
    string? Summary = null,
    TaskCustomerDto? Customer = null,
    string? Address = null,
    List<WorkTaskLine>? Lines = null,
    decimal? Total = null,
    bool Urgent = false,
    DateTime? DueAt = null,
    bool DueHasTime = false,
    string? AssigneeId = null);

/// <summary>
/// A task an agent raises from a conversation it is answering. The customer's
/// name and contact are as the agent knows them. The agent is named as Omni
/// names it (agt_…) and, if it says, by its name; neither is looked up, as
/// agents live in Omni. The conversation must be the workspace's. <c>Stage</c> is where it
/// starts, as one of its type's statuses (a booking the agent already put in the calendar is
/// Confirmed); left out, or not one of the type's, it starts at the type's first.
/// </summary>
public sealed record RaiseTaskRequest(
    string? AgentId,
    string Kind,
    string Title,
    Guid ConnectionId,
    string Sender,
    string? CustomerName = null,
    string? CustomerContact = null,
    string? Summary = null,
    string? RaisedInMessageId = null,
    string? Address = null,
    List<WorkTaskLine>? Lines = null,
    decimal? Total = null,
    bool Urgent = false,
    DateTime? DueAt = null,
    bool DueHasTime = false,
    string? AgentName = null,
    string? Stage = null);

/// <summary>
/// Where to move a task: one of its type's statuses by code (InFulfillment, NoAnswer), or one of the five states
/// (Open, InProgress, Waiting, Done, Cancelled), which moves it to its type's first status in that state.
/// </summary>
public sealed record SetTaskStateRequest(string State);

public sealed record SetTaskUrgentRequest(bool Urgent);

/// <summary>
/// How the workspace's tasks are set up. <paramref name="ChatPayments"/>: agents send checkout links and the wallet
/// confirms payments, so a task with no payment was paid some other way and isn't told to create a wallet.
/// </summary>
public sealed record TaskSetupResponse(bool ChatPayments);

/// <summary>A quote's last day; null for no end.</summary>
public sealed record SetTaskValidUntilRequest(DateTime? ValidUntil);

/// <summary>
/// Pay on delivery, as the team sets it on an order: PayOnDelivery (the customer pays the rider), Collected (they
/// did), or null to take it off. A payment the wallet recorded can't be changed.
/// </summary>
public sealed record SetTaskPaymentRequest(string? State);

public sealed record SetTaskDueRequest(DateTime? DueAt, bool HasTime);

/// <summary>Null to unassign.</summary>
public sealed record AssignTaskRequest(string? AssigneeId);

public sealed record PostTaskNoteRequest(string Text);
