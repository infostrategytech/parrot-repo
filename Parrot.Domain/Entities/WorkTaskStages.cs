namespace Parrot.Domain.Entities;

/// <summary>
/// A status a task of one type can have, in that type's words: an order Delivered, a quote Sent, a call back
/// Couldn't reach. Each sits in one of the five <see cref="WorkTaskState"/>s, which the lists, tabs and counts go by.
/// <see cref="Meaning"/> and <see cref="ForCustomer"/> are for the AI agent answering a customer who asks for an update.
/// </summary>
/// <param name="Code">How the API names it: the state it is (Open, Waiting, Done…), or OnItsWay, ReadyForPickup, Confirmed.</param>
/// <param name="Label">How the screens name it, in the type's words.</param>
/// <param name="State">The state it sits in.</param>
/// <param name="Meaning">What it means, for the agent.</param>
/// <param name="ForCustomer">What the agent may tell the customer, and how.</param>
/// <param name="HandOver">Past this, the agent says what it can and leaves the rest to a person.</param>
/// <param name="Under">A step of another status (an order On its way, under In progress): the menu lists it indented.</param>
public sealed record WorkTaskStage(
    string Code,
    string Label,
    WorkTaskState State,
    string Meaning,
    string ForCustomer,
    bool HandOver = false,
    string? Under = null)
{
    /// <summary>
    /// Whether the business has to act: To do, and plain In progress. An order on its way or ready for pickup, and a
    /// confirmed booking, are under way with nothing to do until they happen (designer, 2 December 2026).
    /// </summary>
    public bool NeedsBusiness => State == WorkTaskState.Open || Code == WorkTaskStages.InProgress;
}

/// <summary>
/// Every type's statuses, in the order its menu lists them (designer, 2 December 2026). The codes are the five states,
/// plus an order's two steps of In progress and a booking's Confirmed; each type offers only those that mean something
/// for it, in its own words. One list for the API, the screens and the agent, so a status means the same everywhere.
/// </summary>
public static class WorkTaskStages
{
    public const int MaxCode = 32;

    public const string Open = "Open", InProgress = "InProgress", Waiting = "Waiting", Done = "Done", Cancelled = "Cancelled";

    /// <summary>An order sent out with a rider or courier: a step of In progress.</summary>
    public const string OnItsWay = "OnItsWay";

    /// <summary>An order waiting at the business for the customer to collect: a step of In progress.</summary>
    public const string ReadyForPickup = "ReadyForPickup";

    /// <summary>A booking agreed with the customer, by a person or by the agent through the business's calendar.</summary>
    public const string Confirmed = "Confirmed";

    /// <summary>
    /// A sent quote whose last day has passed. Worked out, never stored (designer, 2 December 2026): the team sees
    /// Expired, the agent answers as Expired, and a later last day makes it Sent again.
    /// </summary>
    public static readonly WorkTaskStage Expired = new("Expired", "Expired", WorkTaskState.Waiting,
        "Sent, and its last day (valid_until) has passed.",
        "\"That quote has expired. Would you like an updated one?\" Hand over if they say yes. If they want to go ahead at the old price, don't agree: \"Prices may have changed since then. I'll ask the team for an updated quote.\" Never give an expired quote's price as if it still stands.",
        HandOver: true);

    private static readonly WorkTaskStage[] Order =
    [
        new(Open, "New", WorkTaskState.Open,
            "The order is taken down and the business is getting it ready.",
            "\"We've got your order for [items] and we're getting it ready.\""),
        new(InProgress, "In progress", WorkTaskState.InProgress,
            "Being prepared, made or packed.",
            "\"Your order is being prepared. It should be ready by [date].\""),
        new(OnItsWay, "On its way", WorkTaskState.InProgress,
            "Sent out with a rider or courier.",
            "\"Your order is on its way to [address]. It should get to you by [date].\"",
            Under: InProgress),
        new(ReadyForPickup, "Ready for pickup", WorkTaskState.InProgress,
            "Ready at the business for the customer to collect.",
            "\"Your order is ready for pickup at [address].\" Add the business's opening hours if you know them.",
            Under: InProgress),
        new(Waiting, "Waiting on customer", WorkTaskState.Waiting,
            "The business needs something from the customer first, often the delivery address or the rest of the payment.",
            "\"We need something from you before we can go ahead.\" Then say what's missing if the conversation shows it (the delivery address, or the rest of the payment). Otherwise: \"The team will message you about it.\""),
        new(Done, "Delivered", WorkTaskState.Done,
            "Delivered or collected.",
            "\"Your order was delivered on [status date]. We hope you love it!\" If they say it hasn't arrived, hand over."),
        new(Cancelled, "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This order was cancelled.\" Don't guess why, or say anything about a refund: hand over if they ask.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Quote =
    [
        new(Open, "To prepare", WorkTaskState.Open,
            "The business is working out the price.",
            "\"We're working on your quote and will send it by [date].\" Never give a price yourself."),
        new(Waiting, "Sent", WorkTaskState.Waiting,
            "The quote has gone to the customer; the business is waiting for their answer.",
            "\"We sent your quote on [status date]. Let us know if you'd like to go ahead or change anything.\" With valid_until, add \"This price holds until [valid until].\""),
        new(Done, "Accepted", WorkTaskState.Done,
            "The customer said yes.",
            "\"Thanks for accepting the quote. We'll be in touch about the next steps.\""),
        new(Cancelled, "Declined", WorkTaskState.Cancelled,
            "The customer didn't go ahead.",
            "\"No problem, you didn't go ahead with this quote. If you change your mind, we can prepare a new one.\""),
    ];

    private static readonly WorkTaskStage[] Booking =
    [
        new(Open, "To confirm", WorkTaskState.Open,
            "Asked for; the business hasn't confirmed it yet.",
            "\"We're confirming your booking for [date] at [time] and will get back to you shortly.\" Never say it's confirmed."),
        new(Waiting, "Waiting on customer", WorkTaskState.Waiting,
            "The business needs something from the customer to confirm it, such as a time or a deposit.",
            "\"We just need you to [choose a time / pay the deposit] to confirm your booking.\" Say what's needed if the conversation shows it. Otherwise: \"The team will message you about what's needed to confirm it.\""),
        new(Confirmed, "Confirmed", WorkTaskState.InProgress,
            "Agreed with the customer for a date and time.",
            "\"You're booked for [date] at [time] at [address]. See you then!\" If the date changed, it stays Confirmed: give the new date and time."),
        new(Done, "Completed", WorkTaskState.Done,
            "It took place.",
            "\"Your booking on [date] is done. Thanks for coming!\""),
        new(Cancelled, "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"This booking was cancelled. Would you like to book another time?\" Don't guess why, or talk about refunds: hand over if they ask.",
            HandOver: true),
    ];

    private static readonly WorkTaskStage[] Issue =
    [
        new(Open, "New", WorkTaskState.Open,
            "Logged; nobody has looked at it yet.",
            "\"Sorry about this. I've passed it to the team and they'll look into it.\""),
        new(InProgress, "In progress", WorkTaskState.InProgress,
            "The team is looking into it or sorting it out.",
            "\"The team is working on it and will update you.\" Never promise a refund, an amount or a date."),
        new(Waiting, "Waiting on customer", WorkTaskState.Waiting,
            "Paused until the customer sends something, such as a photo or the item back.",
            "\"We need something from you to sort this out.\" Then say what's missing if the conversation shows it, such as a photo or the item sent back."),
        new(Done, "Resolved", WorkTaskState.Done,
            "Sorted out.",
            "\"This was sorted on [status date].\" If they say it isn't, hand over."),
        new(Cancelled, "Cancelled", WorkTaskState.Cancelled,
            "Closed without going further.",
            "\"This was closed. If it's still a problem, tell me and I'll pass it back to the team.\""),
    ];

    private static readonly WorkTaskStage[] CallBack =
    [
        new(Open, "To call", WorkTaskState.Open,
            "The customer asked to be called.",
            "\"Someone from the team will call you on [number] by [date].\""),
        new(Waiting, "Couldn't reach", WorkTaskState.Waiting,
            "The team called and couldn't get through.",
            "\"We tried to call you but couldn't get through. When's a good time to call?\" Pass their answer to the team with add_task_note."),
        new(Done, "Called", WorkTaskState.Done,
            "The call happened.",
            "\"The team called you on [status date]. Is there anything else I can help with?\""),
        new(Cancelled, "Cancelled", WorkTaskState.Cancelled,
            "No longer needed.",
            "\"The call was cancelled. Would you still like someone to call you?\""),
    ];

    private static readonly WorkTaskStage[] Other =
    [
        new(Open, "To do", WorkTaskState.Open,
            "The team has it and hasn't started.",
            "\"The team is looking after it and will update you.\""),
        new(InProgress, "In progress", WorkTaskState.InProgress,
            "Someone is working on it.",
            "\"The team is looking after it and will update you.\""),
        new(Waiting, "Waiting", WorkTaskState.Waiting,
            "Waiting on the customer or someone else.",
            "\"The team is looking after it and will update you.\""),
        new(Done, "Done", WorkTaskState.Done,
            "Done.",
            "\"That's been done.\""),
        new(Cancelled, "Cancelled", WorkTaskState.Cancelled,
            "Not going ahead.",
            "\"That isn't going ahead.\" Hand over if they ask why.",
            HandOver: true),
    ];

    // Codes saved for a day under an earlier list (2 December 2026), and where each sat: read as the type's status
    // for that state, so nothing saved then is lost.
    private static readonly Dictionary<string, WorkTaskState> Earlier = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Created"] = WorkTaskState.Open, ["Draft"] = WorkTaskState.Open, ["Requested"] = WorkTaskState.Open, ["Pending"] = WorkTaskState.Open,
        ["InFulfillment"] = WorkTaskState.InProgress, ["Scheduled"] = WorkTaskState.InProgress, ["UnderReview"] = WorkTaskState.InProgress,
        ["OnHold"] = WorkTaskState.Waiting, ["Sent"] = WorkTaskState.Waiting, ["WaitingOnCustomer"] = WorkTaskState.Waiting,
        ["NoAnswer"] = WorkTaskState.Waiting, ["Blocked"] = WorkTaskState.Waiting, ["Expired"] = WorkTaskState.Waiting,
        ["Completed"] = WorkTaskState.Done, ["Resolved"] = WorkTaskState.Done, ["Accepted"] = WorkTaskState.Done,
        ["Failed"] = WorkTaskState.Cancelled, ["Rejected"] = WorkTaskState.Cancelled, ["Withdrawn"] = WorkTaskState.Cancelled,
        ["NoShow"] = WorkTaskState.Cancelled, ["Unreachable"] = WorkTaskState.Cancelled,
    };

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
    /// Where a task of this type in <paramref name="state"/> sits: the type's first status in it. A type with no status
    /// in that state (a quote is never just in progress) sits at its first status.
    /// </summary>
    public static WorkTaskStage Default(WorkTaskKind kind, WorkTaskState state) =>
        For(kind).FirstOrDefault(s => s.State == state) ?? For(kind)[0];

    /// <summary>
    /// What any value names for this type: one of its statuses, else the type's status for the state it names (a
    /// state, another type's step such as OnItsWay, or a code from the earlier list). Null for anything else.
    /// </summary>
    public static WorkTaskStage? Resolve(WorkTaskKind kind, string? code)
    {
        if (Find(kind, code) is { } found) return found;
        if (string.IsNullOrWhiteSpace(code)) return null;
        string trimmed = code.Trim();
        if (Enum.TryParse(trimmed, ignoreCase: true, out WorkTaskState state) && Enum.IsDefined(state)) return Default(kind, state);
        if (trimmed.Equals(OnItsWay, StringComparison.OrdinalIgnoreCase) || trimmed.Equals(ReadyForPickup, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals(Confirmed, StringComparison.OrdinalIgnoreCase))
            return Default(kind, WorkTaskState.InProgress);
        return Earlier.TryGetValue(trimmed, out WorkTaskState earlier) ? Default(kind, earlier) : null;
    }

    /// <summary>The task's status: the one it names, or, for one saved before or under another list, the type's for its state.</summary>
    public static WorkTaskStage Of(WorkTask task) => Find(task.Kind, task.Stage) ?? Default(task.Kind, task.State);

    /// <summary>
    /// The status the customer is told about and the team sees: <see cref="Of"/>, except that a sent quote past its
    /// last day reads as <see cref="Expired"/>.
    /// </summary>
    public static WorkTaskStage Shown(WorkTask task, DateTime now) =>
        task.Kind == WorkTaskKind.Quote && Of(task).Code == Waiting && task.ValidUntil is { } until && until < now ? Expired : Of(task);
}
