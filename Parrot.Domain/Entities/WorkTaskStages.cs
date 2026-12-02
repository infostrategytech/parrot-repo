namespace Parrot.Domain.Entities;

/// <summary>
/// A status a task of one type can have, in that type's words: an order In fulfillment, a quote Sent, a call back
/// No answer. Each sits in one of the five <see cref="WorkTaskState"/>s, which the lists, tabs and counts go by.
/// <see cref="Meaning"/> and <see cref="ForCustomer"/> are for the AI agent answering a customer who asks for an update.
/// </summary>
/// <param name="Code">How the API names it, e.g. InFulfillment. Unique within its type.</param>
/// <param name="Label">How the screens name it, e.g. In fulfillment.</param>
/// <param name="State">The state it sits in.</param>
/// <param name="Meaning">What it means, for the agent.</param>
/// <param name="ForCustomer">What the agent may tell the customer, and how.</param>
/// <param name="HandOver">Past this, the agent says what it can and leaves the rest to a person.</param>
/// <param name="Under">A step of another status (an order On its way, under In fulfillment): the menu lists it indented.</param>
public sealed record WorkTaskStage(
    string Code,
    string Label,
    WorkTaskState State,
    string Meaning,
    string ForCustomer,
    bool HandOver = false,
    string? Under = null);

/// <summary>
/// Every type's statuses, in the order its menu lists them (product, 2 December 2026). One list for the API, the
/// screens and the agent, so a status means the same everywhere. A task saved before statuses had types names none;
/// it reads as its type's first status in its state (<see cref="Of"/>).
/// </summary>
public static class WorkTaskStages
{
    public const int MaxCode = 32;

    private const string NoDates = " Only give a date or time the task has; never make one up.";

    private static readonly WorkTaskStage[] Order =
    [
        new("Created", "Created", WorkTaskState.Open,
            "The order is taken down; the business hasn't confirmed it yet.",
            "\"We've got your order for [items] and the team will confirm it shortly.\" Don't say it's confirmed."),
        new("Confirmed", "Confirmed", WorkTaskState.InProgress,
            "The business has accepted the order and will start on it.",
            "\"Your order is confirmed and we're getting started on it.\""),
        new("InFulfillment", "In fulfillment", WorkTaskState.InProgress,
            "Being prepared, made or packed.",
            "\"Your order is being prepared.\" Add \"It should be ready by [date]\" if the task is due then." + NoDates),
        new("OnItsWay", "On its way", WorkTaskState.InProgress,
            "Sent out with a rider or courier.",
            "\"Your order is on its way to [address].\" Add when it should arrive if the task is due then." + NoDates,
            Under: "InFulfillment"),
        new("ReadyForPickup", "Ready for pickup", WorkTaskState.InProgress,
            "Ready at the business for the customer to collect.",
            "\"Your order is ready for pickup.\" Add where and the opening hours if you know them.",
            Under: "InFulfillment"),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused: the business needs something first, often the rest of the payment, an address or a choice.",
            "\"We need something from you before we can go ahead.\" Say what's missing if the conversation or the payment shows it; otherwise \"The team will message you about it.\""),
        new("Completed", "Completed", WorkTaskState.Done,
            "Delivered or collected.",
            "\"Your order has been completed. We hope you love it!\" If they say it hasn't arrived, hand over.",
            HandOver: false),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This order was cancelled.\" Don't guess why or say anything about a refund: hand over if they ask.",
            HandOver: true),
        new("Failed", "Failed", WorkTaskState.Cancelled,
            "Couldn't be fulfilled: out of stock, or the delivery failed.",
            "\"There's a problem with this order and the team will be in touch.\" Don't guess what went wrong or promise a refund.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Quote =
    [
        new("Draft", "Draft", WorkTaskState.Open,
            "The business is working out the price.",
            "\"We're working on your quote and will send it soon.\" Never give a price yourself."),
        new("Sent", "Sent", WorkTaskState.Waiting,
            "The quote has gone to the customer; the business is waiting for their answer.",
            "\"We've sent you the quote. Let us know if you'd like to go ahead.\" Give the total only if the task has one."),
        new("UnderReview", "Under review", WorkTaskState.Waiting,
            "Being looked at again: the customer is deciding, or the business is checking changes they asked for.",
            "\"Your quote is being reviewed and we'll come back to you soon.\""),
        new("Accepted", "Accepted", WorkTaskState.Done,
            "The customer said yes.",
            "\"You accepted the quote; the team will take it from here.\""),
        new("Rejected", "Rejected", WorkTaskState.Cancelled,
            "The customer turned it down.",
            "\"This quote isn't going ahead.\" Offer to ask the team for a new one if they want."),
        new("Expired", "Expired", WorkTaskState.Cancelled,
            "It was only good until a date, and that has passed.",
            "\"That quote has expired.\" Offer to ask the team for a new one; prices may have changed."),
        new("Withdrawn", "Withdrawn", WorkTaskState.Cancelled,
            "The business took the quote back.",
            "\"That quote is no longer available.\" Don't guess why: the team will explain.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Booking =
    [
        new("Requested", "Requested", WorkTaskState.Open,
            "Asked for; the business hasn't confirmed it yet.",
            "\"We've got your booking request and will confirm it shortly.\" Never say it's confirmed."),
        new("Confirmed", "Confirmed", WorkTaskState.InProgress,
            "Agreed with the customer for a date and time.",
            "\"Your booking is confirmed for [date and time].\"" + NoDates),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Happening now.",
            "\"Your booking is under way.\""),
        new("Completed", "Completed", WorkTaskState.Done,
            "It took place.",
            "\"Your booking has been completed. Thanks for coming!\""),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This booking was cancelled.\" Offer to book another time. Don't guess why or talk about refunds: hand over if they ask.",
            HandOver: true),
        new("NoShow", "No show", WorkTaskState.Cancelled,
            "The customer didn't come.",
            "\"We missed you at your booking. Would you like to book again?\" Never blame them; anything about fees or refunds, hand over.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Issue =
    [
        new("Open", "Open", WorkTaskState.Open,
            "Logged; nobody has looked at it yet.",
            "\"We've logged this and the team will look into it.\""),
        new("UnderReview", "Under review", WorkTaskState.InProgress,
            "The team is looking into what happened.",
            "\"The team is looking into this.\" Never promise a refund or say how much."),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Being sorted out: a refund, a replacement or a fix.",
            "\"We're sorting this out for you.\" Never promise an amount or a date the task doesn't have."),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused until the customer or someone else gets back.",
            "\"We need a little more from you to go on.\" Say what if the conversation shows it; otherwise \"The team will message you about it.\""),
        new("Resolved", "Resolved", WorkTaskState.Done,
            "Sorted out.",
            "\"This has been resolved.\" If they say it isn't, hand over."),
        new("Rejected", "Rejected", WorkTaskState.Cancelled,
            "The business decided not to refund or act on it.",
            "\"The team has looked at this and someone will explain.\" Never give or guess the reason yourself.",
            HandOver: true),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Withdrawn, or no longer needed.",
            "\"This has been closed.\" If they still need help, hand over.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] CallBack =
    [
        new("Requested", "Requested", WorkTaskState.Open,
            "The customer asked to be called; no time is set yet.",
            "\"We've noted that you'd like a call and the team will call you.\" Don't promise a time."),
        new("Scheduled", "Scheduled", WorkTaskState.InProgress,
            "A time to call is set.",
            "\"We'll call you at [time].\"" + NoDates),
        new("NoAnswer", "No answer", WorkTaskState.Waiting,
            "The team called and couldn't get through; they'll try again.",
            "\"We tried to call you but couldn't get through. When's a good time?\" Pass their answer on."),
        new("Completed", "Completed", WorkTaskState.Done,
            "The call happened.",
            "\"The team called you.\" If they need more, help or hand over."),
        new("Unreachable", "Unreachable", WorkTaskState.Cancelled,
            "The team gave up after trying several times.",
            "\"We couldn't reach you on the number we have. Is there a better number?\" A new number needs a new call back."),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "No longer needed.",
            "\"The call back was cancelled.\" Offer to ask for another if they want one."),
    ];

    private static readonly WorkTaskStage[] Other =
    [
        new("Pending", "Pending", WorkTaskState.Open,
            "The team has it and hasn't started.",
            "\"The team has it and will get to it soon.\""),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Someone is working on it.",
            "\"The team is working on it.\""),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused for now.",
            "\"It's paused for the moment; the team will update you.\""),
        new("Blocked", "Blocked", WorkTaskState.Waiting,
            "Can't go on until something outside the business's control happens.",
            "\"There's a hold-up and the team will update you.\" Don't guess what it is; hand over if they push.",
            HandOver: true),
        new("Completed", "Completed", WorkTaskState.Done,
            "Done.",
            "\"That's been done.\""),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"That's no longer going ahead.\" Don't guess why: hand over if they ask.",
            HandOver: true),
    ];

    /// <summary>The type's statuses, in menu order.</summary>
    public static IReadOnlyList<WorkTaskStage> For(WorkTaskKind kind) => kind switch
    {
        WorkTaskKind.Order => Order,
        WorkTaskKind.Quote => Quote,
        WorkTaskKind.Booking => Booking,
        WorkTaskKind.Issue => Issue,
        WorkTaskKind.CallBack => CallBack,
        _ => Other,
    };

    /// <summary>The type's status by its code, any case; null when the type has no such status.</summary>
    public static WorkTaskStage? Find(WorkTaskKind kind, string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : For(kind).FirstOrDefault(s => string.Equals(s.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where a task of this type in <paramref name="state"/> starts: the type's first status in it. A type with no
    /// status in that state (a quote is never just in progress) starts at its first status.
    /// </summary>
    public static WorkTaskStage Default(WorkTaskKind kind, WorkTaskState state) =>
        For(kind).FirstOrDefault(s => s.State == state) ?? For(kind)[0];

    /// <summary>The task's status: the one it names, or for a task saved before statuses had types, the default for its state.</summary>
    public static WorkTaskStage Of(WorkTask task) => Find(task.Kind, task.Stage) ?? Default(task.Kind, task.State);
}
