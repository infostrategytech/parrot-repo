using Parrot.Domain.Entities;

namespace Parrot.Web.Features.Dashboard.TaskRequests;

/// <summary>
/// What a task is about (designer, 20 October 2026). It picks the icon, the words and which details
/// the panel shows, and the statuses it can have (WorkTaskStages, through TaskWords).
/// </summary>
public enum TaskKind { Order, Quote, Booking, Issue, CallBack, Other, Question }

/// <summary>
/// Where a task's status sits, the same for every type: Open and InProgress need the business, Waiting is on someone
/// else; Done and Cancelled are closed. The lists and tabs go by it; the status itself is <see cref="TaskRequest.Stage"/>.
/// </summary>
public enum TaskState { Open, InProgress, Waiting, Done, Cancelled }

/// <summary>
/// A line of what was ordered or asked for, with the customer's note for that line; the price is optional.
/// A charge (designer, 21 October 2026) is an amount added on top, not an item: a delivery fee, a
/// commission, packaging. It has no quantity worth showing and counts towards the total like an item.
/// </summary>
public sealed record TaskLine(string Name, int Quantity, decimal? Price = null, string? Note = null, bool Charge = false);

/// <summary>
/// Something that happened to a task, said as a sentence by who did it ("Kora raised it…", "Adaeze moved
/// it to In progress"), or an update a person posted (its words in <see cref="Update"/>).
/// </summary>
public sealed record TaskEvent(DateTime At, string What, string Who, string? Update = null);

/// <summary>
/// The customer a task is for. From a conversation (it has one, and the task opens it), or someone the
/// Inbox doesn't know: a walk-in or a phone call, with a name and a number.
/// </summary>
public sealed record TaskCustomer(string Name, string Channel, string? Contact = null, string? ConversationId = null);

/// <summary>Something the business sells, to add to a task with its price: from Products & Services.</summary>
public sealed record TaskItem(string Name, decimal? Price, string? CurrencyCode = null);

/// <summary>
/// What the business's wallet knows about a task's payment (designer, 2 December 2026). Only a payment made through
/// a yára checkout is known: the AI sends the link, the wallet confirms it. Paid is confirmed in full; ToCheck arrived
/// but doesn't match (the wrong amount, or items sold out meanwhile), so a person looks before sending anything.
/// Kept apart from the task's status: a paid order can still be waiting to go out, and a cancelled one isn't refunded.
/// Pay on delivery (designer, 2 December 2026: some vendors offer it): the customer pays the rider, so nothing is
/// owed until it's delivered, and it's only paid once a person says so (Collected). Never claimed by the wallet.
/// Bookings (designer, 17 December 2026, with the payment rules): Requested is a payment link the agent sent that isn't
/// paid yet, often a deposit; Paid with a <see cref="TaskPayment.Rest"/> is a deposit paid, with the rest still due by
/// <see cref="TaskPayment.RestDueAt"/>. The agent sends the link for the rest itself (MVP, designer, 17 December 2026): a
/// booking's on its due date, a made-to-order item's when it's ready for pickup or on its way
/// (<see cref="TaskPayment.RestRequestedAt"/>). Nothing is cancelled when it's late: the task says so and the business
/// decides. A booking paid on the day uses PayOnDelivery, in a booking's words. The API doesn't
/// send these yet (payment-rules-backend-requests).
/// </summary>
public enum TaskPaymentState { Paid, ToCheck, PayOnDelivery, Collected, Requested }

/// <summary>A payment on a task: confirmed by the wallet (with what identifies it there), or paid on delivery.</summary>
public sealed record TaskPayment(
    TaskPaymentState State,
    decimal Amount,
    DateTime? PaidAt = null,
    string? Reference = null,
    string? TransactionId = null,
    string? CurrencyCode = null,
    string? Problem = null,
    /// <summary>The transaction's page in the wallet, which "View transaction" opens.</summary>
    string? TransactionUrl = null,
    /// <summary>Who said a pay-on-delivery order was paid.</summary>
    string? CollectedBy = null,
    /// <summary>What's still to pay after a deposit; null when it's paid in full.</summary>
    decimal? Rest = null,
    /// <summary>When the rest is due: on the day, or the days before it the business set. Null for a made-to-order
    /// item: before it's sent or collected.</summary>
    DateTime? RestDueAt = null,
    /// <summary>When the agent sent the link for the rest; null until it has.</summary>
    DateTime? RestRequestedAt = null,
    /// <summary>A booking paid on the day: when the team was reminded that its time had passed and nobody had marked it paid.</summary>
    DateTime? CollectRemindedAt = null)
{
    /// <summary>A deposit paid, with the rest still to come.</summary>
    public bool IsDeposit => State == TaskPaymentState.Paid && Rest is > 0;

    /// <summary>A deposit whose rest was due before now: someone should ask for it.</summary>
    public bool RestLate(DateTime now) => IsDeposit && RestDueAt < now;

    /// <summary>The payment's word in a task row, in the task type's words.</summary>
    public string RowLabel(TaskKind kind, bool restLate = false) => State switch
    {
        TaskPaymentState.Paid => restLate ? "Rest overdue" : IsDeposit ? (RestRequestedAt is null ? "Deposit paid" : "Rest requested") : "Paid",
        TaskPaymentState.Collected => "Paid",
        TaskPaymentState.ToCheck => "Check payment",
        TaskPaymentState.Requested => Rest is > 0 ? "Awaiting deposit" : "Awaiting payment",
        _ when CollectRemindedAt is not null => "Payment not collected",
        _ => kind == TaskKind.Booking ? "Pays on the day" : "Pay on delivery",
    };
}

/// <summary>A person on the team: who a task is assigned to.</summary>
public sealed record TaskPerson(string Id, string Name);

/// <summary>
/// One thing someone has to do for the business: raised by an agent from a conversation, or added by a
/// person. The title says the action ("Send Kemi's Kitchen a quote…"); what's needed says why. Everything
/// a person can enter is also editable afterwards, as people and agents both make mistakes.
/// </summary>
public sealed class TaskRequest
{
    public required string Id { get; init; }
    public required TaskKind Kind { get; set; }
    public required string Title { get; set; }

    /// <summary>What's needed, in a sentence or two: the agent's summary, or the rest of what a person typed.</summary>
    public string? Summary { get; set; }

    public TaskCustomer? Customer { get; set; }

    /// <summary>Where: a delivery address, or where a booking or a job is.</summary>
    public string? Address { get; set; }

    /// <summary>The agent or the person who raised it.</summary>
    public required string RaisedBy { get; init; }

    /// <summary>The agent's id, so the task shows the look the business chose for it.</summary>
    public string? RaisedById { get; init; }
    public bool RaisedByAgent { get; init; }
    /// <summary>Optional agent handover attached to this task; preserves an existing task's original creator/type.</summary>
    public string? HandoverEventId { get; set; }
    public string? HandoverAgentId { get; set; }
    public string? HandoverAgentName { get; set; }
    public required DateTime RaisedAt { get; init; }

    /// <summary>
    /// The line in the conversation that says the task was raised ("Kora raised a task from this
    /// conversation"). Reply opens the conversation there, with what led to it above (designer, 21 October
    /// 2026: a task comes from a run of messages, so no one message stands for it).
    /// </summary>
    public string? RaisedInMessageId { get; init; }

    /// <summary>Who is on it; null for nobody yet. Only shown once the business has a team.</summary>
    public TaskPerson? Assignee { get; set; }

    /// <summary>Its status, by the API's code for its type (InFulfillment, Sent, NoAnswer). Empty reads as the type's first.</summary>
    public string Stage { get; set; } = "";

    /// <summary>Where its status sits.</summary>
    public TaskState State => TaskWords.StateOf(Kind, Stage);
    public bool Urgent { get; set; }

    /// <summary>When it's due (UTC). Without a time it's due by the end of that day.</summary>
    public DateTime? DueAt { get; set; }
    public bool DueHasTime { get; set; }

    public List<TaskLine> Lines { get; set; } = [];

    /// <summary>The total: the lines' prices added up, or an amount typed when there are no prices.</summary>
    public decimal? Total { get; set; }
    /// <summary>Saved with the amounts. Null means legacy NGN, not the current workspace default.</summary>
    public string? CurrencyCode { get; set; }

    /// <summary>The payment the wallet confirmed for it; null when it wasn't paid through a yára checkout.</summary>
    public TaskPayment? Payment { get; set; }

    /// <summary>
    /// A quote's last day (designer, 2 December 2026): optional, as prices hold for a week or a month depending on the
    /// business. Once it has passed, a sent quote reads Expired. Null: it never expires.
    /// </summary>
    public DateTime? ValidUntil { get; set; }

    /// <summary>A sent quote whose last day has passed.</summary>
    public bool IsExpired(DateTime now) => Kind == TaskKind.Quote && TaskWords.Stage(Kind, Stage).Code == WorkTaskStages.Waiting && ValidUntil is { } until && until < now;

    public List<TaskEvent> History { get; init; } = [];
    public DateTime LastActivityAt { get; set; }

    public bool IsClosed => State is TaskState.Done or TaskState.Cancelled;
    public bool IsOpen => !IsClosed;

    /// <summary>
    /// The business has to act: To do, or plain In progress. On its way, ready for pickup and a confirmed booking are
    /// under way with nothing to do until they happen; waiting is on someone else.
    /// </summary>
    public bool NeedsAction => TaskWords.Stage(Kind, Stage).NeedsBusiness;
}

/// <summary>
/// What a person enters for a task: when adding one, and when editing one. One shape for both, so editing
/// offers exactly the fields adding does.
/// </summary>
public sealed record TaskDraft(
    TaskKind Kind,
    string Title,
    string? Summary = null,
    TaskCustomer? Customer = null,
    string? Address = null,
    IReadOnlyList<TaskLine>? Lines = null,
    decimal? Total = null,
    bool Urgent = false,
    DateTime? DueAt = null,
    bool DueHasTime = false,
    TaskPerson? Assignee = null,
    string? CurrencyCode = null);
