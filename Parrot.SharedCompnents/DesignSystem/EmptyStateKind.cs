namespace Parrot.SharedComponents.DesignSystem;

/// <summary>
/// What the person is facing when a view has nothing to show (designer, 16 December 2026: the eight kinds from the
/// empty-states audit). Each kind gets its own art, tone and kind of action, so a first visit never looks like a
/// failed load.
/// </summary>
public enum EmptyStateKind
{
    /// <summary>Nothing here yet: say what it's for and give one way to start.</summary>
    FirstUse,

    /// <summary>A search or filter found nothing: offer to clear it.</summary>
    NoResults,

    /// <summary>It couldn't load: say so plainly and offer Try again.</summary>
    Problem,

    /// <summary>Not available here yet: honest and calm, with a way back.</summary>
    NotAvailable,

    /// <summary>The item or link is no longer there: a way back to the list.</summary>
    Gone,

    /// <summary>Not part of their role: who to ask, never a dead button.</summary>
    Locked,

    /// <summary>Blocked by a missing step, such as a channel: the step that unblocks it.</summary>
    Waiting,

    /// <summary>Nothing needs them: a quiet reward, no action.</summary>
    CaughtUp,

    /// <summary>
    /// Nothing chosen yet, beside a list (Inbox's "Select a conversation"): point to where to choose. Not missing,
    /// just waiting for a pick (designer, 16 December 2026).
    /// </summary>
    Select
}

/// <summary>How tall a whole-view empty state's card is, under review (designer, 16 December 2026).</summary>
public enum EmptyStateHeight
{
    /// <summary>The card reaches the bottom of the page, with its content in the middle (Tasks, Customers).</summary>
    Fill,

    /// <summary>The card is as tall as its content and sits in the middle of the free space (Agents).</summary>
    Fit
}

/// <summary>The three directions under review, and today's look to compare against.</summary>
public enum EmptyStateDirection
{
    /// <summary>Today's faint grey icon.</summary>
    Today,

    /// <summary>A: refined icons in a tinted tile, one fixed icon per kind where the kind matters most.</summary>
    Icons,

    /// <summary>B: an agent character acting out the moment, with a small badge for the kind.</summary>
    Characters,

    /// <summary>C: flat brand objects behind frosted glass, with a fine ink line.</summary>
    Glass
}

/// <summary>
/// Exploration only (designer, 16 December 2026): which direction every empty state draws while the three are
/// reviewed, picked on the design system's empty-states page. Once one is approved it becomes the only look and this
/// switch goes away; it never ships to main.
/// </summary>
public static class EmptyStateLooks
{
    // Glass chosen (designer, 16 December 2026). The switch stays only until the other looks are removed.
    public static EmptyStateDirection Current { get; private set; } = EmptyStateDirection.Glass;

    public static void Pick(EmptyStateDirection direction) => Current = direction;

    /// <summary>
    /// Under review (designer, 16 December 2026): whether a whole-view empty state's card fills the page or fits its
    /// content and sits in the middle, as on Agents. Fit is shown first; the review page switches between them.
    /// </summary>
    public static EmptyStateHeight Height { get; private set; } = EmptyStateHeight.Fit;

    public static void PickHeight(EmptyStateHeight height) => Height = height;

    /// <summary>
    /// Until every screen names its kind, a reasonable guess from what it already says: its icon and its title.
    /// </summary>
    public static EmptyStateKind Guess(IconName? glyph, string? title)
    {
        var t = (title ?? "").ToLowerInvariant();
        if (t.Contains("couldn") || t.Contains("could not") || t.Contains("went wrong")) return EmptyStateKind.Problem;
        if (t.Contains("on the way") || t.Contains("on its way") || t.Contains("isn’t available") || t.Contains("isn't available")
            || t.Contains("not on the phone")) return EmptyStateKind.NotAvailable;
        if (t.Contains("not found") || t.Contains("isn't here") || t.Contains("no longer valid") || t.Contains("is not here")) return EmptyStateKind.Gone;
        if (t.Contains("only the") || t.Contains("part of your role") || t.Contains("managed by")) return EmptyStateKind.Locked;
        if (t.Contains("caught up") || t.Contains("nothing needs you")) return EmptyStateKind.CaughtUp;
        if (t.Contains("match") || t.Contains("no results")) return EmptyStateKind.NoResults;
        if (t.Contains("connect a channel") || t.Contains("not connected")) return EmptyStateKind.Waiting;
        return glyph switch
        {
            IconName.RiSearch2Fill => EmptyStateKind.NoResults,
            IconName.RiErrorWarningFill or IconName.RiAlertFill => EmptyStateKind.Problem,
            IconName.RiLockFill or IconName.RiLock2Fill => EmptyStateKind.Locked,
            IconName.RiCheckboxCircleFill => EmptyStateKind.CaughtUp,
            IconName.RiSearchEyeFill => EmptyStateKind.Gone,
            _ => EmptyStateKind.FirstUse
        };
    }
}

/// <summary>
/// What the page is about, so its picture speaks to it (designer, 16 December 2026: "for customers it should be a glass
/// picture that speaks to that"). The subject draws the object behind the glass; the kind draws the glass and its mark.
/// </summary>
public enum EmptyStateSubject
{
    /// <summary>No page of its own (not found, errors, checkout): the kind's own picture.</summary>
    General,
    Inbox,
    Customers,
    Tasks,
    Wallet,
    Products,
    Agents,
    Knowledge,
    Activity,
    Notifications,
    Team,
    Channels
}

/// <summary>Works out the subject from the page's address, on the web and the phone alike.</summary>
public static class EmptyStateSubjects
{
    public static EmptyStateSubject FromPath(string? path)
    {
        var p = (path ?? "").ToLowerInvariant();
        if (p.Contains("notification")) return EmptyStateSubject.Notifications;
        if (p.Contains("activity")) return EmptyStateSubject.Activity;
        if (p.Contains("team")) return EmptyStateSubject.Team;
        if (p.Contains("inbox") || p.Contains("conversation")) return EmptyStateSubject.Inbox;
        if (p.Contains("customer") || p.Contains("contact")) return EmptyStateSubject.Customers;
        if (p.Contains("task")) return EmptyStateSubject.Tasks;
        if (p.Contains("wallet")) return EmptyStateSubject.Wallet;
        if (p.Contains("product") || p.Contains("catalog")) return EmptyStateSubject.Products;
        if (p.Contains("knowledge")) return EmptyStateSubject.Knowledge;
        if (p.Contains("channel")) return EmptyStateSubject.Channels;
        if (p.Contains("agent") || p.Contains("ai-operations")) return EmptyStateSubject.Agents;
        return EmptyStateSubject.General;
    }
}
