using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

/// <summary>
/// What the agent answering a customer may know about their tasks, so it can tell them where an order, a booking or a
/// refund has got to (product, 3 December 2026). Only what the customer could be told: never the team's notes, the
/// history, the details the business wrote for itself ("What's needed"), who it's assigned to, or whether it's urgent.
/// </summary>
/// <param name="Now">The time the answer was read (UTC), for "today" and "tomorrow".</param>
/// <param name="ForTheAgent">How to use it: the rules that hold for every task.</param>
public sealed record CustomerTasksView(List<CustomerTaskView> Tasks, DateTime Now, string ForTheAgent);

/// <param name="Number">The task's number, e.g. 12. add_task_note takes it. Not for reading out.</param>
/// <param name="OrderId">The checkout's order id, for a task a checkout payment raised; null otherwise. For get_payment_status, or order_id here.</param>
/// <param name="Reference">The checkout's prt_ reference, as the customer may quote it; null when there was no checkout.</param>
/// <param name="Type">order, quote, booking, refund_or_complaint, call_back or other.</param>
/// <param name="About">What it's about, as the business titled it. For telling tasks apart, never for reading out.</param>
/// <param name="Phase">open, in_progress, waiting, done or closed: done went ahead, closed didn't.</param>
/// <param name="StatusSince">When it moved to this status: the [status date] in "delivered on [status date]".</param>
/// <param name="DueAt">When it's due; for a booking, the appointment: the [date] and [time].</param>
/// <param name="DueHasTime">False: due_at is a day only, so give no time.</param>
/// <param name="IsLate">Due has passed and it isn't finished: make no new promise.</param>
/// <param name="ValidUntil">A quote's last day; null for no end.</param>
/// <param name="CustomerNumber">The customer's number or handle as the task has it: the [number] for a call back.</param>
public sealed record CustomerTaskView(
    int Number,
    Guid? OrderId,
    string? Reference,
    string Type,
    string About,
    CustomerTaskStatusView Status,
    string Phase,
    DateTime StatusSince,
    DateTime? DueAt,
    bool DueHasTime,
    bool IsLate,
    DateTime? ValidUntil,
    string? Address,
    string? CustomerNumber,
    List<CustomerTaskItemView> Items,
    decimal? Total,
    CustomerTaskPaymentView? Payment,
    DateTime UpdatedAt);

/// <param name="Code">The status as the API names it. Expired is a sent quote past its last day.</param>
/// <param name="Label">The status as the business's screens name it. Never read it out.</param>
/// <param name="Meaning">What it means.</param>
/// <param name="ForTheCustomer">What to tell the customer, in your own words and their language.</param>
/// <param name="HandOver">Past what that line says, hand the conversation to a person.</param>
public sealed record CustomerTaskStatusView(string Code, string Label, string Meaning, string ForTheCustomer, bool HandOver);

public sealed record CustomerTaskItemView(string Name, int Quantity, string? Note);

/// <param name="State">paid, to_check, not_tracked, pay_on_delivery or paid_on_delivery.</param>
/// <param name="Amount">The [amount]: what was paid, or what's to pay on delivery. Null when not tracked.</param>
/// <param name="PaidAt">When it was paid; null when it hasn't been, or isn't tracked.</param>
public sealed record CustomerTaskPaymentView(string State, decimal? Amount, string? Currency, DateTime? PaidAt, string ForTheCustomer, bool HandOver);

public static class CustomerTasks
{
    /// <summary>Closed tasks the agent still sees, for "what happened to my order last week?".</summary>
    public static readonly TimeSpan ClosedFor = TimeSpan.FromDays(30);

    public const int Limit = 10;

    /// <summary>How many of a customer's tasks are searched for an order id: all of them, in practice.</summary>
    public const int ByOrderSearched = 500;

    /// <summary>
    /// No task for that order: a task is raised when the payment is recorded, so the order isn't paid yet, or it's
    /// another customer's.
    /// </summary>
    public static CustomerTasksView NoTaskForOrder(DateTime now) => new([], now,
        "No task for that order in this conversation. A task is raised once its payment is recorded, so it may not be paid yet: "
        + "use get_payment_status with the same order_id. Never guess where the order is.");

    public const string Rules =
        "These are this customer's tasks: everything open, and what closed in the last 30 days, latest first. Never mention anyone else's. "
        + "When they ask about something they ordered, booked or reported, find the task they mean by what it's about or its items. "
        + "If more than one is open and it isn't clear which, ask, or answer about the latest and mention the others. "
        + "Tell them what status.for_the_customer says, in your own voice and their language. Never read out a status label, the task number or about. "
        + "Values in [brackets] come from the task: [items] and [total]; [address]; [date] and [time] from due_at (no time when due_has_time is false); "
        + "[status date] from status_since; [valid until] from valid_until; [number] from customer_number; [amount] from payment. Leave out any part whose value is missing. "
        + "Say dates as people do (today, tomorrow, on Friday, on 12 December), in the business's time zone. now is the time this was read. "
        + "When is_late is true, make no new promise: say \"It's taking a little longer than planned. I've let the team know and they'll update you.\", then tell the team with add_task_note. "
        + "Answer payment apart from the status, from payment.for_the_customer: a paid order can still be on its way. Never confirm a payment the task doesn't show. "
        + "Hand over when status.hand_over or payment.hand_over says so and they want more, when the customer is upset, when they say something doesn't match the task, "
        + "or when they ask about a refund or cancelling. If no task is what they mean, say you'll check with the team and hand over; never guess.";

    public static CustomerTasksView View(IEnumerable<WorkTask> tasks, DateTime now) => new([.. tasks.Select(t => View(t, now))], now, Rules);

    public static CustomerTaskView View(WorkTask task, DateTime now)
    {
        WorkTaskStage stage = WorkTaskStages.Shown(task, now);
        bool finished = stage.State is WorkTaskState.Done or WorkTaskState.Cancelled;
        return new CustomerTaskView(
            task.Number,
            task.Payment?.OrderId,
            task.Payment?.Reference,
            Type(task.Kind),
            task.Title,
            new CustomerTaskStatusView(stage.Code, stage.Label, stage.Meaning, stage.ForCustomer, stage.HandOver),
            Phase(stage.State),
            StatusSince(task, stage),
            task.DueAt,
            task.DueHasTime,
            !finished && task.DueAt is { } due && (task.DueHasTime ? due : due.Date.AddDays(1)) < now,
            task.Kind == WorkTaskKind.Quote ? task.ValidUntil : null,
            task.Address,
            task.CustomerContact,
            [.. task.Lines.Where(l => !l.Charge).Select(l => new CustomerTaskItemView(l.Name, l.Quantity, l.Note))],
            task.Total,
            Payment(task),
            task.LastActivityAt);
    }

    // When it got to where it is: the last move, or the quote's last day for an expired one, or when it was raised.
    private static DateTime StatusSince(WorkTask task, WorkTaskStage shown) =>
        shown == WorkTaskStages.Expired && task.ValidUntil is { } until ? until
        : task.History.Where(e => e.Action == WorkTaskActions.State).Select(e => (DateTime?)e.At).Max() ?? task.RaisedAt;

    private static CustomerTaskPaymentView? Payment(WorkTask task) => task.Payment switch
    {
        { State: WorkTaskPaymentState.Paid } p => new("paid", p.Amount, p.Currency, p.PaidAt,
            "\"We've received your payment of [amount]. Thank you!\"", false),
        { State: WorkTaskPaymentState.ToCheck } p => new("to_check", p.Amount, p.Currency, p.PaidAt,
            "\"We've received [amount]. The team is checking it against your order of [total] and will get back to you.\" Don't say it's paid or what's wrong.", true),
        { State: WorkTaskPaymentState.PayOnDelivery } p => new("pay_on_delivery", p.Amount, p.Currency, null,
            "\"You'll pay [amount] when it's delivered.\" Never say it's been paid. If they say they've paid, say \"Thanks! I'll let the team know.\" and tell the team with add_task_note; "
            + "don't argue or ask for proof. Never chase them for the money.", false),
        { State: WorkTaskPaymentState.Collected } p => new("paid_on_delivery", p.Amount, p.Currency, p.PaidAt,
            "\"Thanks, we've got your payment of [amount].\"", false),
        // Something to pay for, and nothing the wallet or the team recorded: paid some other way, or not yet. A quote is an estimate.
        null when task.Total is not null && task.Kind != WorkTaskKind.Quote => new("not_tracked", null, null, null,
            "Never confirm the payment yourself. Say: \"The team will confirm your payment.\"", false),
        _ => null,
    };

    private static string Type(WorkTaskKind kind) => kind switch
    {
        WorkTaskKind.Order => "order",
        WorkTaskKind.Quote => "quote",
        WorkTaskKind.Booking => "booking",
        WorkTaskKind.Issue => "refund_or_complaint",
        WorkTaskKind.CallBack => "call_back",
        _ => "other",
    };

    private static string Phase(WorkTaskState state) => state switch
    {
        WorkTaskState.Open => "open",
        WorkTaskState.InProgress => "in_progress",
        WorkTaskState.Waiting => "waiting",
        WorkTaskState.Done => "done",
        _ => "closed",
    };
}
