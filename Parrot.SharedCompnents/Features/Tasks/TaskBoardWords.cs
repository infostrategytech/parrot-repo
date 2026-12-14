using System.Globalization;
using System.Text.RegularExpressions;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.SharedComponents.Features.Tasks;

/// <summary>
/// How tasks read on the phone: the same words, marks and tones as the web's TaskWords (designer, 19 November 2026:
/// the phone's Tasks matches the web), for the string kinds and states the shared task records use. Times are the
/// person's own: the phone's clock and calendar.
/// </summary>
public static partial class TaskBoardWords
{
    // Question stays readable for older records; a person never adds one.
    public static readonly string[] Kinds = ["Order", "Quote", "Booking", "Issue", "CallBack", "Other"];

    /// <summary>The five states stored on the phone and supported by the current API.</summary>
    public static readonly string[] States = ["Open", "In progress", "Waiting", "Done", "Cancelled"];

    public static bool IsClosed(string state) => state is "Done" or "Cancelled";
    /// <summary>The business has to act: not waiting on the customer, not closed.</summary>
    public static bool NeedsAction(string state) => state is "Open" or "In progress";

    public static string Kind(string kind) => kind switch
    {
        "Order" => "Order",
        "Quote" => "Quote",
        "Booking" => "Booking",
        "Issue" => "Refund or complaint",
        "CallBack" => "Call back",
        "Question" => "Question",
        _ => "Other",
    };

    public static string DescribeKind(string kind) => kind switch
    {
        "Order" => "An order to confirm, pack or send",
        "Quote" => "A price to work out and send",
        "Booking" => "A time to agree with the customer",
        "Issue" => "A refund, a return or something gone wrong",
        "CallBack" => "A customer wants to hear from a person",
        "Question" => "Something the agent couldn't answer",
        _ => "Anything else that needs doing",
    };

    public static IconName Icon(string kind) => kind switch
    {
        "Order" => IconName.RiShoppingBag3Fill,
        "Quote" => IconName.RiPriceTag3Fill,
        "Booking" => IconName.RiCalendarCheckFill,
        "Issue" => IconName.RiRefund2Fill,
        "CallBack" => IconName.RiPhoneFill,
        "Question" => IconName.RiQuestionAnswerFill,
        // Not the ticked box the web uses: on a phone list it reads as "done" (Pixel review). The Tasks tab's own mark.
        _ => IconName.RiClipboardFill,
    };

    /// <summary>The modifier that tints a kind's mark, as on the web, so a list is easy to scan.</summary>
    public static string Tint(string kind) => "is-" + (Kinds.Contains(kind) || kind == "Question" ? kind : "Other").ToLowerInvariant();

    /// <summary>What the items are called, for the kinds that have any.</summary>
    public static string DetailsTitle(string kind) => kind switch
    {
        "Order" => "What they ordered",
        "Quote" => "What they asked for",
        "Issue" => "What it's about",
        _ => "Items",
    };

    private static string ApiStage(string state) => state == "In progress" ? TaskStages.InProgress : state;
    private static string PhoneState(string stage) => stage == TaskStages.InProgress ? "In progress" : stage;

    /// <summary>
    /// Type-specific statuses (designer, 2 December 2026, as the web): an order
    /// On its way or Ready for pickup (steps of In progress), a booking Confirmed. Offered only where the board can keep them.
    /// </summary>
    public static readonly string[] NewStates = [TaskStages.OnItsWay, TaskStages.ReadyForPickup, TaskStages.Confirmed];

    private static bool Known(string state) => States.Contains(state) || NewStates.Contains(state);

    /// <summary>Its type's states; an older record keeps its current one even if its type doesn't normally offer it.</summary>
    public static IEnumerable<string> MenuStates(string kind, string current, bool extended = false) =>
        TaskStages.Menu(kind, ApiStage(current), extended).Select(PhoneState).Where(Known);

    public static bool OffersState(string kind, string state, bool extended = false) => TaskStages.For(kind, extended).Contains(ApiStage(state));

    /// <summary>A step of another state, listed indented under it: an order's On its way and Ready for pickup.</summary>
    public static bool IsStep(string state) => TaskStages.Parent(state) is not null;

    public static string State(string kind, string state) => Known(state) ? TaskStages.Label(kind, ApiStage(state)) : "Status unavailable";

    /// <summary>A sent quote whose last day has passed: it reads Expired, in amber.</summary>
    public static bool IsExpired(InboxCustomerTask task, DateOnly today, DateTimeOffset? now = null) =>
        task.Kind == "Quote" && task.Status == "Waiting" &&
        (task.ValidUntilAt is { } at ? at < (now ?? DateTimeOffset.UtcNow) : task.ValidUntil is { } until && until < today);

    /// <summary>Its status as it reads: Expired for a sent quote past its last day, else its type's word.</summary>
    public static string State(InboxCustomerTask task, DateOnly today) => IsExpired(task, today) ? "Expired" : State(task.Kind, task.Status);

    public static string DescribeState(string kind, string state) => (kind, state) switch
    {
        (_, "OnItsWay") => "Sent out with a rider or courier",
        (_, "ReadyForPickup") => "Waiting for the customer to collect it",
        (_, "Confirmed") => "Agreed with the customer",
        ("Booking", "Waiting") => "Waiting for the customer to choose a time or pay",
        ("Order", "Open") => "The order hasn't been started",
        ("Order", "Done") => "The customer has received the order",
        ("Quote", "Open") => "The quote still needs to be prepared",
        ("Quote", "Waiting") => "The customer has the quote",
        ("Quote", "Done") => "The customer accepted the quote",
        ("Quote", "Cancelled") => "The customer declined the quote",
        ("Booking", "Open") => "The booking still needs to be agreed",
        ("Booking", "Done") => "The booking has taken place",
        ("Issue", "Done") => "The issue has been resolved",
        ("CallBack", "Open") => "Someone still needs to call the customer",
        ("CallBack", "Waiting") => "The team tried but couldn't reach the customer",
        ("CallBack", "Done") => "The team called the customer",
        (_, "Open") => "Nobody has started it yet",
        (_, "In progress") => "Someone is on it",
        ("Other" or "Question", "Waiting") => "Waiting before work can continue",
        (_, "Waiting") => "Waiting for the customer to reply",
        (_, "Done") => "Finished",
        _ => "Not going ahead",
    };

    public static StatusTone Tone(string kind, string state) => TaskStages.Tone(kind, ApiStage(state));
    public static string Finish(string kind) => TaskStages.Finish(kind);
    public static string WaitingAction(string kind) => kind == "Quote" ? "Mark sent" : State(kind, "Waiting");
    public static string CancelAction(string kind) => kind == "Quote" ? "Mark declined" : "Cancel task";
    public static string StateFailed(string kind, string state, bool wasClosed) => TaskStages.Failed(kind, ApiStage(state), wasClosed);
    public static string? StateToast(string kind, string state, bool wasClosed) => TaskStages.Toast(kind, ApiStage(state), wasClosed);
    public static string HistoryMoved(string kind, string state, bool wasClosed = false) => Known(state)
        ? $"{TaskStages.Moved(kind, ApiStage(state), wasClosed)}." : "Changed the task status.";

    /// <summary>
    /// The type, guessed from what a person typed (adding a task is one sentence). Plain word rules, so it works with
    /// no AI; the person changes it with one tap. The same rules as the web.
    /// </summary>
    public static string Guess(string text)
    {
        var words = text.ToLowerInvariant();
        if (IssueWords().IsMatch(words)) return "Issue";
        if (QuoteWords().IsMatch(words)) return "Quote";
        if (BookingWords().IsMatch(words)) return "Booking";
        if (CallWords().IsMatch(words)) return "CallBack";
        if (OrderWords().IsMatch(words)) return "Order";
        return "Other";
    }

    [GeneratedRegex(@"\b(refund|return|complain|complaint|wrong (size|item|order)|damaged|broken|faulty|exchange|replace)")]
    private static partial Regex IssueWords();
    [GeneratedRegex(@"\b(quote|quotation|estimate|price list|how much)")]
    private static partial Regex QuoteWords();
    [GeneratedRegex(@"\b(book|booking|appointment|fitting|reserv|schedule|session)")]
    private static partial Regex BookingWords();
    [GeneratedRegex(@"\b(call|ring|phone|get back to)")]
    private static partial Regex CallWords();
    [GeneratedRegex(@"\b(order|deliver|delivery|pack|ship|dispatch|send out|pick ?up|pay|payment|transfer|receipt|invoice)")]
    private static partial Regex OrderWords();

    /// <summary>
    /// What a person typed, as a title and the rest: the first sentence (or line) is the title, so one box is enough.
    /// "Send Kemi a quote. She needs it today." → "Send Kemi a quote" and "She needs it today."
    /// </summary>
    public static (string Title, string? More) Split(string text)
    {
        var clean = text.Trim();
        var end = FirstBreak().Match(clean);
        if (!end.Success) return (clean.TrimEnd('.'), null);
        var title = clean[..end.Index].Trim().TrimEnd('.');
        var rest = clean[(end.Index + end.Length)..].Trim();
        return (title, rest.Length == 0 ? null : rest);
    }

    [GeneratedRegex(@"(\r?\n)+|(?<=[.!?])\s+(?=[A-Z0-9₦])")]
    private static partial Regex FirstBreak();

    /// <summary>The title and what's needed as one text again, for editing.</summary>
    public static string Join(string title, string? summary) => string.IsNullOrWhiteSpace(summary) ? title : $"{title}\n{summary}";

    /// <summary>
    /// When it's due, and how much that matters: late is a problem (red), due today a heads-up (amber), and a time
    /// today that has passed is late. "Today, 5pm", "Tomorrow", "Thursday, 11am", "1 day late". Without a time it's
    /// due by the end of that day.
    /// </summary>
    public static (string Text, StatusTone? Tone) Due(DateOnly? day, TimeOnly? time, DateTime now)
    {
        if (day is not { } due) return ("No date", null);
        var days = due.DayNumber - DateOnly.FromDateTime(now).DayNumber;
        var at = time is { } t ? ", " + Hour(t) : "";
        var late = time is { } clock && due.ToDateTime(clock) < now;
        return days switch
        {
            < -1 => ($"{-days} days late", StatusTone.Danger),
            -1 => ("1 day late", StatusTone.Danger),
            0 => ("Today" + at, late ? StatusTone.Danger : StatusTone.Warning),
            1 => ("Tomorrow" + at, null),
            < 7 => (due.ToString("dddd", CultureInfo.InvariantCulture) + at, null),
            _ => (due.ToString("d MMM", CultureInfo.InvariantCulture) + at, null),
        };
    }

    /// <summary>"5pm", "11:30am".</summary>
    public static string Hour(TimeOnly time) =>
        (time.Minute == 0 ? time.ToString("%h", CultureInfo.InvariantCulture) : time.ToString("h:mm", CultureInfo.InvariantCulture))
        + (time.Hour < 12 ? "am" : "pm");

    /// <summary>How long ago, the way people say it: "3h ago", "Yesterday", "2 weeks ago".</summary>
    public static string Ago(DateTimeOffset at, DateTime now)
    {
        var local = at.ToLocalTime().DateTime;
        var gap = now - local;
        if (gap < TimeSpan.FromMinutes(2)) return "Just now";
        if (gap < TimeSpan.FromHours(1)) return $"{(int)gap.TotalMinutes} min ago";
        if (gap < TimeSpan.FromHours(24)) return $"{(int)gap.TotalHours}h ago";
        var days = (now.Date - local.Date).Days;
        if (days <= 1) return "Yesterday";
        // Past a week, the date (designer, 13 December 2026: the same rule as the web's).
        if (days < 7) return $"{days} days ago";
        return local.ToString(local.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
    }

    public static string Channel(string channel) => channel switch
    {
        "whatsapp" => "WhatsApp",
        "instagram" => "Instagram",
        "facebook" => "Facebook",
        "tiktok" => "TikTok",
        "" or "unknown" => "",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(channel),
    };

    /// <summary>"Adaeze", or "Adaeze (you)".</summary>
    public static string Person(string name, bool you) => you ? $"{name} (you)" : name;

    public static string First(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
}
