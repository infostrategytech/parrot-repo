namespace Parrot.Domain.Entities;

/// <summary>What a task is about. It picks the icon, the words and the statuses it can have (<see cref="WorkTaskStages"/>).</summary>
public enum WorkTaskKind { Order, Quote, Booking, Issue, CallBack, Other }

/// <summary>
/// Where a task has got to, the same for every type: Open and InProgress need the business, Waiting is on someone
/// else; Done and Cancelled are closed. Each type's own statuses (<see cref="WorkTask.Stage"/>) sit in one of these.
/// </summary>
public enum WorkTaskState { Open, InProgress, Waiting, Done, Cancelled }

/// <summary>
/// One thing someone has to do for a customer: raised by an agent from a
/// conversation, or added by a person. Called a work task so it never reads
/// as <see cref="System.Threading.Tasks.Task"/>.
/// </summary>
public class WorkTask
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The workspace it belongs to. Every lookup is scoped by it.</summary>
    public required string WorkspaceId { get; set; }

    /// <summary>The workspace's own count, 1 up: how people name it (T-12) and how its address reads.</summary>
    public int Number { get; set; }

    public WorkTaskKind Kind { get; set; }

    public required string Title { get; set; }

    /// <summary>What's needed: the agent's summary, or the rest of what a person typed.</summary>
    public string? Summary { get; set; }

    /// <summary>
    /// The customer's name as it was when the task was raised or last edited.
    /// Null when the task is for nobody in particular.
    /// </summary>
    public string? CustomerName { get; set; }

    /// <summary>whatsapp, instagram, facebook or tiktok; empty for a walk-in or a phone call.</summary>
    public string? CustomerChannel { get; set; }

    /// <summary>A number or @handle to reach them by.</summary>
    public string? CustomerContact { get; set; }

    /// <summary>
    /// The conversation it came from, as the connection and the customer's
    /// sender id. Both null for a customer the Inbox doesn't know. The
    /// connection is also what limits a task to the team members whose
    /// channels reach it.
    /// </summary>
    public Guid? ConnectionId { get; set; }

    public string? CustomerSender { get; set; }

    /// <summary>Where: a delivery address, or where a booking or a job is.</summary>
    public string? Address { get; set; }

    /// <summary>The agent's or the person's name, as it was then.</summary>
    public required string RaisedBy { get; set; }

    /// <summary>The agent's id, or the person's user id.</summary>
    public string? RaisedById { get; set; }

    public bool RaisedByAgent { get; set; }

    public DateTime RaisedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The message in the conversation where the agent raised it, for Reply to open the thread there.</summary>
    public string? RaisedInMessageId { get; set; }

    /// <summary>Who is on it, by user id; null for nobody yet.</summary>
    public string? AssigneeId { get; set; }

    /// <summary>Their name when it was given to them, so a task still says who had it after they leave the team.</summary>
    public string? AssigneeName { get; set; }

    /// <summary>The state its status sits in. Kept with <see cref="Stage"/>: the lists and counts go by it.</summary>
    public WorkTaskState State { get; set; } = WorkTaskState.Open;

    /// <summary>
    /// Its status in its type's words, by code (InFulfillment, Sent, NoAnswer): one of <see cref="WorkTaskStages.For"/>.
    /// Null for a task saved before statuses had types; <see cref="WorkTaskStages.Of"/> reads it from the state then.
    /// </summary>
    public string? Stage { get; set; }

    /// <summary>
    /// What's known about paying for it: the wallet's record of a checkout payment, copied in when the payment raised
    /// it, or pay on delivery as the team set it. Null: not tracked (paid some other way, or not yet).
    /// </summary>
    public WorkTaskPayment? Payment { get; set; }

    /// <summary>A quote's last day (UTC); null for no end. Once it passes, a sent quote reads Expired (<see cref="WorkTaskStages.Shown"/>).</summary>
    public DateTime? ValidUntil { get; set; }

    public bool Urgent { get; set; }

    /// <summary>When it's due (UTC). Without a time it's due by the end of that day.</summary>
    public DateTime? DueAt { get; set; }

    public bool DueHasTime { get; set; }

    /// <summary>What was ordered or asked for, copied in: a later price change never rewrites an old order.</summary>
    public List<WorkTaskLine> Lines { get; set; } = [];

    /// <summary>The lines' prices added up, or an amount typed when there are no prices.</summary>
    public decimal? Total { get; set; }

    public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;

    /// <summary>When it was marked done or cancelled; null while open.</summary>
    public DateTime? ClosedAt { get; set; }

    public List<WorkTaskEvent> History { get; set; } = [];

    public bool IsClosed => State is WorkTaskState.Done or WorkTaskState.Cancelled;
}

/// <summary>
/// A line of what was ordered or asked for. A charge is an amount on top
/// (a delivery fee, packaging): it counts towards the total like an item.
/// </summary>
public sealed record WorkTaskLine(string Name, int Quantity, decimal? Price = null, string? Note = null, bool Charge = false);

/// <summary>
/// Paid and ToCheck are the wallet's: a checkout payment in full, or one that doesn't match the order. PayOnDelivery
/// and Collected are the team's: the customer pays the rider, and it's paid only once a person says so.
/// </summary>
public enum WorkTaskPaymentState { Paid, ToCheck, PayOnDelivery, Collected }

/// <summary>
/// A task's payment, kept apart from its status: a paid order can still be on hold. The wallet's record is copied in
/// when a checkout payment raises the task, and nothing changes it after. Pay on delivery is set by the team.
/// </summary>
/// <param name="PaidAt">When it was paid; null while a pay-on-delivery order is still to collect.</param>
/// <param name="Reference">The checkout's reference; null for pay on delivery.</param>
/// <param name="OrderId">The checkout's order; null for pay on delivery.</param>
/// <param name="Problem">Why it needs checking: the wrong amount, items sold out meanwhile. Null when it's paid in full.</param>
/// <param name="CollectedBy">Who on the team said a pay-on-delivery order was paid.</param>
/// <param name="Rest">After a deposit: what's still to pay. 0 once the rest is paid; null for an order paid in one go.</param>
/// <param name="RestDueAt">When the rest is due; null when it isn't known (a made-to-order item: before it's sent or collected).</param>
/// <param name="RestRequestedAt">When the customer was asked for the rest; null until then.</param>
/// <param name="CollectRemindedAt">
/// For a booking paid on the day: when the team was reminded that the appointment had passed and nobody had marked it
/// paid. Marking it Collected answers the reminder.
/// </param>
public sealed record WorkTaskPayment(
    WorkTaskPaymentState State,
    decimal Amount,
    string Currency,
    DateTime? PaidAt,
    string? Reference,
    string? TransactionId,
    Guid? OrderId,
    string? Problem = null,
    string? CollectedBy = null,
    decimal? Rest = null,
    DateTime? RestDueAt = null,
    DateTime? RestRequestedAt = null,
    DateTime? CollectRemindedAt = null)
{
    /// <summary>The wallet's record: never changed by the team.</summary>
    public bool FromWallet => State is WorkTaskPaymentState.Paid or WorkTaskPaymentState.ToCheck;
}

/// <summary>What a history entry records. The screens put it into words.</summary>
public static class WorkTaskActions
{
    /// <summary>An agent raised it from a conversation.</summary>
    public const string Raised = "raised";

    /// <summary>A person added it.</summary>
    public const string Added = "added";

    public const string Edited = "edited";

    /// <summary>Value: the status it moved to, by its type's code (InFulfillment); older entries name a state (InProgress).</summary>
    public const string State = "state";

    /// <summary>Value: the assignee's name; TargetId: their user id.</summary>
    public const string Assigned = "assigned";

    public const string Unassigned = "unassigned";

    /// <summary>Value: "set" or "cleared".</summary>
    public const string Due = "due";

    /// <summary>Values of a <see cref="Payment"/> entry the checkout writes: the rest of a deposit asked for, then paid.</summary>
    public const string RestRequested = "RestRequested";

    public const string RestPaid = "RestPaid";

    /// <summary>Value of a <see cref="Payment"/> entry: a booking paid on the day is past and nobody has marked it paid.</summary>
    public const string CollectReminder = "CollectReminder";

    /// <summary>Value: "on" or "off".</summary>
    public const string Urgent = "urgent";

    /// <summary>An internal note for the team, in Note. From an agent, it's what the customer said for the team.</summary>
    public const string Note = "note";

    /// <summary>Value: "PayOnDelivery", "Collected" or "cleared".</summary>
    public const string Payment = "payment";

    /// <summary>A quote's last day. Value: the day (yyyy-MM-dd), or "cleared".</summary>
    public const string ValidUntil = "valid";

    /// <summary>An agent put a booking in the business's calendar and raised it Confirmed. Value: Confirmed.</summary>
    public const string Booked = "booked";

    /// <summary>A teammate was asked a question about it. Value: their name; TargetId: their user id. Never the question.</summary>
    public const string Asked = "asked";

    /// <summary>A teammate answered a question about it. Value: the asker's name; TargetId: their user id. Never the answer.</summary>
    public const string Answered = "answered";
}

/// <summary>
/// Something that happened to a task, written by the server when the change
/// is saved, so the trail is what really happened rather than what a screen sent.
/// </summary>
public class WorkTaskEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TaskId { get; set; }

    public DateTime At { get; set; } = DateTime.UtcNow;

    /// <summary>One of <see cref="WorkTaskActions"/>.</summary>
    public required string Action { get; set; }

    /// <summary>The agent's or the person's name, as it was then.</summary>
    public required string Who { get; set; }

    public string? WhoId { get; set; }

    public string? Value { get; set; }

    public string? TargetId { get; set; }

    public string? Note { get; set; }
}
