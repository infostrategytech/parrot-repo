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

    /// <summary>
    /// A sent quote whose last day has passed. Worked out, never stored (product, 3 December 2026): the team sees
    /// Expired, the agent answers as Expired, and a new last day makes it Sent again.
    /// </summary>
    public static readonly WorkTaskStage Expired = new("Expired", "Expired", WorkTaskState.Waiting,
        "Sent, and its last day (valid_until) has passed.",
        "\"That quote has expired. Would you like an updated one?\" Hand over if they say yes. If they want to go ahead at the old price, don't agree: \"Prices may have changed since then. I'll ask the team for an updated quote.\" Never give an expired quote's price as if it still stands.",
        HandOver: true);

    private static readonly WorkTaskStage[] Order =
    [
        new("Created", "Created", WorkTaskState.Open,
            "The order is taken down; the business hasn't confirmed it yet.",
            "\"We've got your order for [items] and we're getting it ready.\""),
        new("Confirmed", "Confirmed", WorkTaskState.InProgress,
            "The business has accepted the order and will start on it.",
            "\"Your order for [items] is confirmed and we're getting it ready.\""),
        new("InFulfillment", "In fulfillment", WorkTaskState.InProgress,
            "Being prepared, made or packed.",
            "\"Your order is being prepared. It should be ready by [date].\""),
        new("OnItsWay", "On its way", WorkTaskState.InProgress,
            "Sent out with a rider or courier.",
            "\"Your order is on its way to [address]. It should get to you by [date].\"",
            Under: "InFulfillment"),
        new("ReadyForPickup", "Ready for pickup", WorkTaskState.InProgress,
            "Ready at the business for the customer to collect.",
            "\"Your order is ready for pickup at [address].\" Add the business's opening hours if you know them.",
            Under: "InFulfillment"),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused: the business needs something from the customer first, often the delivery address or the rest of the payment.",
            "\"We need something from you before we can go ahead.\" Then say what's missing if the conversation shows it (the delivery address, or the rest of the payment). Otherwise: \"The team will message you about it.\""),
        new("Completed", "Completed", WorkTaskState.Done,
            "Delivered or collected.",
            "\"Your order was delivered on [status date]. We hope you love it!\" If they say it hasn't arrived, hand over."),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This order was cancelled.\" Don't guess why, or say anything about a refund: hand over if they ask.",
            HandOver: true),
        new("Failed", "Failed", WorkTaskState.Cancelled,
            "Couldn't be fulfilled: out of stock, or the delivery failed.",
            "\"There's a problem with this order and the team will be in touch.\" Don't guess what went wrong, or say anything about a refund: hand over.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Quote =
    [
        new("Draft", "Draft", WorkTaskState.Open,
            "The business is working out the price.",
            "\"We're working on your quote and will send it by [date].\" Never give a price yourself."),
        new("Sent", "Sent", WorkTaskState.Waiting,
            "The quote has gone to the customer; the business is waiting for their answer.",
            "\"We sent your quote on [status date]. Let us know if you'd like to go ahead or change anything.\" With valid_until, add \"This price holds until [valid until].\""),
        new("UnderReview", "Under review", WorkTaskState.Waiting,
            "Being looked at again: the customer asked for changes and the business is checking them.",
            "\"We're looking at the changes to your quote and will come back to you by [date].\""),
        new("Accepted", "Accepted", WorkTaskState.Done,
            "The customer said yes.",
            "\"Thanks for accepting the quote. We'll be in touch about the next steps.\""),
        new("Rejected", "Declined", WorkTaskState.Cancelled,
            "The customer didn't go ahead.",
            "\"No problem, you didn't go ahead with this quote. If you change your mind, we can prepare a new one.\""),
        new("Withdrawn", "Withdrawn", WorkTaskState.Cancelled,
            "The business took the quote back.",
            "\"That quote is no longer available. The team will explain.\" Don't guess why.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Booking =
    [
        new("Requested", "Requested", WorkTaskState.Open,
            "Asked for; the business hasn't confirmed it yet.",
            "\"We're confirming your booking for [date] at [time] and will get back to you shortly.\" Never say it's confirmed."),
        new("WaitingOnCustomer", "Waiting on customer", WorkTaskState.Waiting,
            "The business needs something from the customer to confirm it, such as a time or a deposit.",
            "\"We just need you to [choose a time / pay the deposit] to confirm your booking.\" Say what's needed if the conversation shows it. Otherwise: \"The team will message you about what's needed to confirm it.\""),
        new("Confirmed", "Confirmed", WorkTaskState.InProgress,
            "Agreed with the customer for a date and time.",
            "\"You're booked for [date] at [time] at [address]. See you then!\" If the date changed, it stays Confirmed: give the new date and time."),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Happening now.",
            "\"Your booking is under way.\""),
        new("Completed", "Completed", WorkTaskState.Done,
            "It took place.",
            "\"Your booking on [date] is done. Thanks for coming!\""),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This booking was cancelled. Would you like to book another time?\" Don't guess why, or talk about refunds: hand over if they ask.",
            HandOver: true),
        new("NoShow", "No show", WorkTaskState.Cancelled,
            "The customer didn't come.",
            "\"We missed you at your booking. Would you like to book another time?\" Never blame them. Anything about fees or refunds: hand over.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Issue =
    [
        new("Open", "Open", WorkTaskState.Open,
            "Logged; nobody has looked at it yet.",
            "\"Sorry about this. I've passed it to the team and they'll look into it.\""),
        new("UnderReview", "Under review", WorkTaskState.InProgress,
            "The team is looking into what happened.",
            "\"The team is working on it and will update you.\" Never promise a refund or say how much."),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Being sorted out: a refund, a replacement or a fix.",
            "\"The team is working on it and will update you.\" Never promise a refund, an amount or a date."),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused until the customer sends something, such as a photo or the item back.",
            "\"We need something from you to sort this out.\" Then say what's missing if the conversation shows it, such as a photo or the item sent back."),
        new("Resolved", "Resolved", WorkTaskState.Done,
            "Sorted out.",
            "\"This was sorted on [status date].\" If they say it isn't, hand over."),
        new("Rejected", "Rejected", WorkTaskState.Cancelled,
            "The business decided not to refund or act on it.",
            "\"The team has looked into this and someone will explain.\" Never give or guess the reason.",
            HandOver: true),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Withdrawn, or no longer needed.",
            "\"This was closed. If it's still a problem, tell me and I'll pass it back to the team.\""),
    ];

    private static readonly WorkTaskStage[] CallBack =
    [
        new("Requested", "Requested", WorkTaskState.Open,
            "The customer asked to be called; no time is set yet.",
            "\"Someone from the team will call you on [number] by [date].\""),
        new("Scheduled", "Scheduled", WorkTaskState.InProgress,
            "A time to call is set.",
            "\"Someone from the team will call you on [number] on [date] at [time].\""),
        new("NoAnswer", "No answer", WorkTaskState.Waiting,
            "The team called and couldn't get through; they'll try again.",
            "\"We tried to call you but couldn't get through. When's a good time to call?\" Pass their answer to the team with add_task_note."),
        new("Completed", "Completed", WorkTaskState.Done,
            "The call happened.",
            "\"The team called you on [status date]. Is there anything else I can help with?\""),
        new("Unreachable", "Unreachable", WorkTaskState.Cancelled,
            "The team gave up after trying several times.",
            "\"We couldn't reach you on [number]. Is there a better number, or a good time to try again?\" Pass their answer to the team with add_task_note."),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "No longer needed.",
            "\"The call was cancelled. Would you still like someone to call you?\""),
    ];

    private static readonly WorkTaskStage[] Other =
    [
        new("Pending", "Pending", WorkTaskState.Open,
            "The team has it and hasn't started.",
            "\"The team is looking after it and will update you.\""),
        new("InProgress", "In progress", WorkTaskState.InProgress,
            "Someone is working on it.",
            "\"The team is looking after it and will update you.\""),
        new("OnHold", "On hold", WorkTaskState.Waiting,
            "Paused for now.",
            "\"The team is looking after it and will update you.\""),
        new("Blocked", "Blocked", WorkTaskState.Waiting,
            "Can't go on until something outside the business's control happens.",
            "\"The team is looking after it and will update you.\" Don't guess what's holding it up."),
        new("Completed", "Completed", WorkTaskState.Done,
            "Done.",
            "\"That's been done.\""),
        new("Cancelled", "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"That isn't going ahead.\" Hand over if they ask why.",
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

    /// <summary>
    /// The status the customer is told about, and the team sees: <see cref="Of"/>, except that a sent quote past its
    /// last day reads as <see cref="Expired"/>.
    /// </summary>
    public static WorkTaskStage Shown(WorkTask task, DateTime now) =>
        Of(task) is { Code: "Sent" } && task.Kind == WorkTaskKind.Quote && task.ValidUntil is { } until && until < now ? Expired : Of(task);
}
