using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

/// <summary>
/// What the agent answering a customer may know about their tasks, so it can tell them where an order, a booking or a
/// refund has got to. Only what the customer could be told: never the team's notes, the history, who is on it, or the
/// details the business wrote for itself.
/// </summary>
/// <param name="ForTheAgent">How to use it: the rules that hold for every status.</param>
public sealed record CustomerTasksView(List<CustomerTaskView> Tasks, string ForTheAgent);

/// <param name="Number">How the business names it, e.g. T-12, if the customer quotes it.</param>
/// <param name="Type">order, quote, booking, refund_or_complaint, call_back or other.</param>
/// <param name="About">What it's about, as the business titled it. For telling tasks apart, not for reading out.</param>
/// <param name="Phase">open, in_progress, waiting, done or closed: done went ahead, closed didn't.</param>
public sealed record CustomerTaskView(
    string Number,
    string Type,
    string About,
    CustomerTaskStatusView Status,
    string Phase,
    DateTime? DueAt,
    bool DueHasTime,
    string? Address,
    List<CustomerTaskItemView> Items,
    decimal? Total,
    CustomerTaskPaymentView? Payment,
    DateTime UpdatedAt);

/// <param name="Code">The status as the API names it.</param>
/// <param name="Label">The status as the business's screens name it. Never read out a label the customer wouldn't understand.</param>
/// <param name="Meaning">What it means.</param>
/// <param name="ForTheCustomer">What to tell the customer, in your own words and their language.</param>
/// <param name="HandOver">Past what you can say, hand the conversation to a person.</param>
public sealed record CustomerTaskStatusView(string Code, string Label, string Meaning, string ForTheCustomer, bool HandOver);

public sealed record CustomerTaskItemView(string Name, int Quantity, string? Note);

/// <param name="State">paid, or to_check: it arrived but doesn't match the order, and the team is checking it.</param>
public sealed record CustomerTaskPaymentView(string State, decimal Amount, string Currency, DateTime PaidAt, string ForTheCustomer);

public static class CustomerTasks
{
    /// <summary>Closed tasks the agent still sees, for "what happened to my order last week?".</summary>
    public static readonly TimeSpan ClosedFor = TimeSpan.FromDays(30);

    public const int Limit = 10;

    public const string Rules =
        "These are this customer's tasks: everything open, and what closed in the last 30 days, latest first. "
        + "When they ask for an update, find the task they mean (by what it's about, its items or its number) and tell them what status.for_the_customer says, "
        + "in your own words and their language. Ask which one if it isn't clear. "
        + "Never read out a status label, the task number or about unless it helps them. "
        + "Only give a date or time the task has (due_at); never make one up or promise one. "
        + "Never promise a refund, an amount or a reason the task doesn't give. "
        + "When status.hand_over is true and they want more than you can say, hand the conversation to a person. "
        + "If none of these is what they mean, say you'll check with the team and hand over; don't guess.";

    public static CustomerTasksView View(IEnumerable<WorkTask> tasks) => new([.. tasks.Select(View)], Rules);

    public static CustomerTaskView View(WorkTask task)
    {
        WorkTaskStage stage = WorkTaskStages.Of(task);
        return new CustomerTaskView(
            $"T-{task.Number}",
            Type(task.Kind),
            task.Title,
            new CustomerTaskStatusView(stage.Code, stage.Label, stage.Meaning, stage.ForCustomer, stage.HandOver),
            Phase(stage.State),
            task.DueAt,
            task.DueHasTime,
            task.Address,
            [.. task.Lines.Where(l => !l.Charge).Select(l => new CustomerTaskItemView(l.Name, l.Quantity, l.Note))],
            task.Total,
            task.Payment is { } p ? Payment(p) : null,
            task.LastActivityAt);
    }

    private static CustomerTaskPaymentView Payment(WorkTaskPayment payment) => payment.State == WorkTaskPaymentState.Paid
        ? new("paid", payment.Amount, payment.Currency, payment.PaidAt,
            "Their payment arrived in full; you can say so.")
        : new("to_check", payment.Amount, payment.Currency, payment.PaidAt,
            "A payment arrived but doesn't match the order. Don't say it's paid or what's wrong: say the team is checking it and will message them.");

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
