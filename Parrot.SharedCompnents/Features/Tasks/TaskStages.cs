using Parrot.SharedComponents.DesignSystem;

namespace Parrot.SharedComponents.Features.Tasks;

/// <summary>
/// Each type of task in its own words (designer, 2 December 2026). The backend keeps five states for every task
/// (Open, InProgress, Waiting, Done, Cancelled); a type gives them names that say what happens next, so a task is
/// understood without opening it, by the business and by the AI that tells the customer where it has got to.
/// Three more are designed with demo data until the backend keeps them (extended): an order On its way or Ready for
/// pickup, both steps of In progress, and a booking Confirmed. A type offers only the states that mean something
/// for it; one sitting in another (an older task, or its type changed) keeps its general name, so nothing is lost.
/// Kinds and states are the API's names ("CallBack", "InProgress"), so the web and the phone read the same words.
/// </summary>
public static class TaskStages
{
    public const string Open = "Open", InProgress = "InProgress", Waiting = "Waiting", Done = "Done", Cancelled = "Cancelled";

    /// <summary>An order sent out with a rider or courier: a step of In progress.</summary>
    public const string OnItsWay = "OnItsWay";

    /// <summary>An order waiting at the business for the customer to collect: a step of In progress.</summary>
    public const string ReadyForPickup = "ReadyForPickup";

    /// <summary>A booking agreed with the customer, by a person or by the agent through the business's calendar.</summary>
    public const string Confirmed = "Confirmed";

    // Menu order for any state, so one a type doesn't offer still lands in a sensible place.
    private static readonly string[] Every = [Open, InProgress, OnItsWay, ReadyForPickup, Waiting, Confirmed, Done, Cancelled];

    /// <summary>The states a type offers, in the order its menu lists them. Without extended, the API's five only.</summary>
    public static IReadOnlyList<string> For(string kind, bool extended = true) => (Type(kind), extended) switch
    {
        ("Order", true) => [Open, InProgress, OnItsWay, ReadyForPickup, Waiting, Done, Cancelled],
        ("Booking", true) => [Open, Waiting, Confirmed, Done, Cancelled],
        ("Quote" or "Booking" or "CallBack", _) => [Open, Waiting, Done, Cancelled],
        _ => [Open, InProgress, Waiting, Done, Cancelled],
    };

    /// <summary>The states its menu offers: its type's, and where it is now if that isn't one of them.</summary>
    public static IReadOnlyList<string> Menu(string kind, string current, bool extended = true) =>
        For(kind, extended).Contains(current) ? For(kind, extended) : [.. Every.Where(state => For(kind, extended).Contains(state) || state == current)];

    /// <summary>The state a step sits under in the menu (On its way and Ready for pickup under In progress); null for a state of its own.</summary>
    public static string? Parent(string state) => state is OnItsWay or ReadyForPickup ? InProgress : null;

    /// <summary>"Delivered", "Sent", "To confirm": the state in this type's words.</summary>
    public static string Label(string kind, string state) => (Type(kind), state) switch
    {
        (_, OnItsWay) => "On its way",
        (_, ReadyForPickup) => "Ready for pickup",
        (_, Confirmed) => "Confirmed",
        ("Order", Open) => "New",
        ("Order", Waiting) => "Waiting on customer",
        ("Order", Done) => "Delivered",
        ("Quote", Open) => "To prepare",
        ("Quote", Waiting) => "Sent",
        ("Quote", Done) => "Accepted",
        ("Quote", Cancelled) => "Declined",
        ("Booking", Open) => "To confirm",
        ("Booking", Waiting) => "Waiting on customer",
        ("Booking", Done) => "Completed",
        ("Issue", Open) => "New",
        ("Issue", Waiting) => "Waiting on customer",
        ("Issue", Done) => "Resolved",
        ("CallBack", Open) => "To call",
        ("CallBack", Waiting) => "Couldn't reach",
        ("CallBack", Done) => "Called",
        (_, Open) => "To do",
        (_, InProgress) => "In progress",
        (_, Waiting) => "Waiting",
        (_, Done) => "Done",
        _ => "Cancelled",
    };

    /// <summary>
    /// Where it sits in the list, the same for every type: To do needs the business; In progress is underway (being
    /// worked, sent out, ready to collect, booked); Waiting is on someone else; Closed is finished either way.
    /// </summary>
    public static string Group(string state) => state switch
    {
        Open => "To do",
        InProgress or OnItsWay or ReadyForPickup or Confirmed => "In progress",
        Waiting => "Waiting",
        _ => "Closed",
    };

    /// <summary>
    /// The colour of its dot. Blue to start, brand while it's underway, amber while it waits on someone, green when
    /// it's done, grey when it isn't going ahead.
    /// </summary>
    public static StatusTone Tone(string kind, string state) => state switch
    {
        Open => StatusTone.Info,
        InProgress or OnItsWay or ReadyForPickup or Confirmed => StatusTone.Brand,
        Waiting => StatusTone.Warning,
        Done => StatusTone.Success,
        _ => StatusTone.Neutral,
    };

    /// <summary>What someone did, for the history: "Sent it out", "Marked it delivered", "Couldn't reach them".</summary>
    public static string Moved(string kind, string state, bool wasClosed)
    {
        var label = Label(kind, state);
        return (Type(kind), state) switch
        {
            (_, Open) when wasClosed => "Opened it again",
            (_, OnItsWay) => "Sent it out",
            (_, ReadyForPickup) => "Marked it ready for pickup",
            (_, Confirmed) => "Confirmed it",
            ("CallBack", Waiting) => "Couldn't reach them",
            ("CallBack", Done) => "Called them",
            ("Quote", Waiting) => "Marked it sent",
            (_, Cancelled) when label == "Cancelled" => "Cancelled it",
            (_, Done or Cancelled) => $"Marked it {Lower(label)}",
            _ => $"Moved it to {label}",
        };
    }

    /// <summary>The toast after a change from the list or the panel: "Marked delivered.", "Cancelled."; null when it stays in view.</summary>
    public static string? Toast(string kind, string state, bool wasClosed)
    {
        var label = Label(kind, state);
        return state switch
        {
            Done => $"Marked {Lower(label)}.",
            Cancelled => label == "Cancelled" ? "Cancelled." : $"Marked {Lower(label)}.",
            Waiting => $"Moved to {label}.",
            _ when wasClosed => "Opened again.",
            _ => null,
        };
    }

    /// <summary>The button that finishes it: "Mark delivered", "Mark accepted", "Mark done".</summary>
    public static string Finish(string kind) => $"Mark {Lower(Label(kind, Done))}";

    /// <summary>What a change that didn't save was for: "Couldn't mark it delivered."</summary>
    public static string Failed(string kind, string state, bool wasClosed)
    {
        var label = Label(kind, state);
        return state switch
        {
            Open when wasClosed => "Couldn't open it again.",
            Cancelled when label == "Cancelled" => "Couldn't cancel it.",
            Done or Cancelled or Confirmed or ReadyForPickup => $"Couldn't mark it {Lower(label)}.",
            _ => $"Couldn't move it to {label}.",
        };
    }

    // Older types (a question) read as Other.
    private static string Type(string kind) => kind is "Order" or "Quote" or "Booking" or "Issue" or "CallBack" ? kind : "Other";

    private static string Lower(string label) => label.Length == 0 ? label : char.ToLowerInvariant(label[0]) + label[1..];
}
