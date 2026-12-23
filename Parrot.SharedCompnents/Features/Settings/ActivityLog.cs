using Parrot.SharedComponents.DesignSystem;

namespace Parrot.Web.Features.Settings;

/// <summary>
/// The place in yára an event belongs to: one area per page, named as the app names it (designer, 9 November 2026:
/// never two places grouped as one). <see cref="Other"/> is for a type the frontend doesn't know yet; it isn't offered
/// as a filter.
/// </summary>
public enum ActivityArea { Agents, Products, Tools, Channels, Customers, Security, Business, Team, Billing, Other, Inbox, Tasks, Orders, Bookings, Knowledge }

/// <summary>Who did it: a person on the team, an AI agent, or yára itself (a connection lost, a link expiring).</summary>
public enum ActorKind { Person, Agent, System }

/// <param name="Detail">A short second line: a person's role, or "AI agent".</param>
public sealed record ActivityActor(ActorKind Kind, string Id, string Name, string? Detail = null);

/// <summary>One field that changed, before and after (null where there was nothing).</summary>
public sealed record ActivityChange(string Field, string? From, string? To);

/// <summary>
/// One thing that changed in the business (designer, 9 November 2026: an audit log, "who changed what, and when").
/// The action is a fixed type (<see cref="Action"/>, e.g. "team.invited") and its subject; the sentence a person
/// reads is the frontend's own template for that type (<see cref="ActivityWords"/>), so every event of a kind reads
/// alike. Read-only: nothing here is ever edited or removed.
/// </summary>
/// <param name="Subject">What it was done to: a person, a role, a channel, an item.</param>
/// <param name="Detail">A word the sentence needs: the role someone was invited as, how many items.</param>
/// <param name="Link">Where the thing lives in yára now, to open it (null once it's gone).</param>
/// <param name="Device">For sign-ins and security changes: the browser and system.</param>
/// <param name="Location">For sign-ins and security changes: roughly where, from the address.</param>
/// <param name="Client">Where the change was made from: "web", "mobile" or "unknown".</param>
public sealed record ActivityEvent(
    string Id, DateTime OccurredAt, ActivityActor Actor, string Action,
    string? Subject = null, string? Detail = null, IReadOnlyList<ActivityChange>? Changes = null,
    string? Link = null, string? Device = null, string? Location = null, string? Client = null);

/// <summary>What the list is narrowed to. <see cref="Days"/>: 1 for today, 7, 30, or null for any time.</summary>
public sealed record ActivityQuery(string? Search = null, string? ActorId = null, ActivityArea? Area = null, int? Days = null, int Offset = 0, int Limit = 15);

/// <summary>One page of events, newest first; the total for the query; and everyone who appears, for the Who filter.</summary>
public sealed record ActivityPage(IReadOnlyList<ActivityEvent> Items, int Total, IReadOnlyList<ActivityActor> Actors);

/// <summary>The business's activity log (the API's, ApiActivityLog).</summary>
public interface IActivityLog
{
    /// <summary>False until the API records events: the page says the log is coming instead of looking empty.</summary>
    bool Available { get; }
    Task<ActivityPage> ListAsync(ActivityQuery query, CancellationToken ct = default);

    /// <summary>Every event the query matches (not just a page), as CSV, for the download.</summary>
    Task<string> ExportCsvAsync(ActivityQuery query, CancellationToken ct = default);
}

/// <summary>No activity log in the API yet: nothing is listed or claimed.</summary>
public sealed class UnavailableActivityLog : IActivityLog
{
    public bool Available => false;
    public Task<ActivityPage> ListAsync(ActivityQuery query, CancellationToken ct = default) => Task.FromResult(new ActivityPage([], 0, []));
    public Task<string> ExportCsvAsync(ActivityQuery query, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>Times and links as the activity log shows them.</summary>
public static class ActivityTime
{
    /// <summary>"9 Nov 2026, 2:14pm", in the person's own time zone.</summary>
    public static string Exact(DateTime utc, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return $"{local.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}, {hour}:{local.Minute:00}{(local.Hour < 12 ? "am" : "pm")}";
    }

    /// <summary>The button that opens the thing an event is about, named for where it goes.</summary>
    public static string LinkLabel(string link) => link switch
    {
        _ when link.StartsWith("/dashboard/settings/team", StringComparison.Ordinal) => "Open Team",
        _ when link.StartsWith("/dashboard/settings/security", StringComparison.Ordinal) => "Open Sign-in & security",
        _ when link.StartsWith("/dashboard/settings/business", StringComparison.Ordinal) => "Open Business profile",
        _ when link.StartsWith("/dashboard/settings/billing", StringComparison.Ordinal) => "Open Plan & billing",
        _ when link.StartsWith("/dashboard/channels", StringComparison.Ordinal) => "Open Channels",
        _ when link.StartsWith("/dashboard/tools", StringComparison.Ordinal) => "Open Tools",
        _ when link.StartsWith("/dashboard/ai-operations", StringComparison.Ordinal) => "Open Agents",
        _ when link.StartsWith("/dashboard/knowledge", StringComparison.Ordinal) => "Open Knowledge",
        _ when link.StartsWith("/dashboard/products", StringComparison.Ordinal) => "Open Products & Services",
        _ when link.StartsWith("/dashboard/customers", StringComparison.Ordinal) => "Open Customers",
        _ when link.StartsWith("/dashboard/inbox", StringComparison.Ordinal) => "Open Inbox",
        _ when link.StartsWith("/dashboard/tasks", StringComparison.Ordinal) => "Open Tasks",
        _ when link.StartsWith("/dashboard/wallet", StringComparison.Ordinal) => "Open Wallet",
        _ => "Open",
    };
}

/// <summary>
/// What the activity log calls things: the area each type belongs to, and the one sentence each type reads as. Fixed
/// templates (as notifications' headlines are): the subject and a detail are filled in, nothing else varies. A type
/// the frontend doesn't know yet still shows, in plain words, rather than disappearing.
/// </summary>
public static class ActivityWords
{
    /// <summary>The Area filter's choices, in the app's own order: the rail's pages, then Settings' tabs.</summary>
    public static IReadOnlyList<ActivityArea> Areas { get; } =
    [
        ActivityArea.Inbox, ActivityArea.Tasks, ActivityArea.Orders, ActivityArea.Bookings, ActivityArea.Agents, ActivityArea.Knowledge,
        ActivityArea.Products,
        ActivityArea.Tools, ActivityArea.Channels, ActivityArea.Customers,
        ActivityArea.Security, ActivityArea.Business, ActivityArea.Team, ActivityArea.Billing,
    ];

    /// <summary>The page's own name, as the rail (NavMap) and Settings (SettingsSections) call it.</summary>
    public static string AreaName(ActivityArea area) => area switch
    {
        ActivityArea.Inbox => "Inbox",
        ActivityArea.Tasks => "Tasks",
        ActivityArea.Orders => "Orders & payments",
        ActivityArea.Bookings => "Bookings",
        ActivityArea.Agents => "Agents",
        ActivityArea.Knowledge => "Knowledge",
        ActivityArea.Products => "Products & Services",
        ActivityArea.Tools => "Tools",
        ActivityArea.Channels => "Channels",
        ActivityArea.Customers => "Customers",
        ActivityArea.Security => "Sign-in & security",
        ActivityArea.Business => "Business profile",
        ActivityArea.Team => "Team",
        ActivityArea.Billing => "Plan & billing",
        _ => "Other",
    };

    /// <summary>The page's own icon, as the rail and Settings draw it.</summary>
    public static IconName AreaIcon(ActivityArea area) => area switch
    {
        ActivityArea.Inbox => IconName.RiChat3Fill,
        ActivityArea.Tasks => IconName.RiClipboardFill,
        ActivityArea.Orders => IconName.RiBankCardFill,
        ActivityArea.Bookings => IconName.RiCalendarCheckFill,
        ActivityArea.Agents => IconName.RiRobot3Fill,
        ActivityArea.Knowledge => IconName.RiBookOpenFill,
        ActivityArea.Products => IconName.RiShoppingBag3Fill,
        ActivityArea.Tools => IconName.RiExchangeBoxFill,
        ActivityArea.Channels => IconName.RiLinksFill,
        ActivityArea.Customers => IconName.RiContactsBook3Fill,
        ActivityArea.Security => IconName.RiLock2Fill,
        ActivityArea.Business => IconName.RiStore2Fill,
        ActivityArea.Team => IconName.RiTeamFill,
        ActivityArea.Billing => IconName.RiBankCardFill,
        _ => IconName.RiFileList3Fill,
    };

    /// <summary>The first part of a type for an area, as the API filters by it.</summary>
    public static string? AreaKey(ActivityArea area) => area switch
    {
        ActivityArea.Inbox => "inbox",
        ActivityArea.Tasks => "tasks",
        ActivityArea.Orders => "orders",
        ActivityArea.Bookings => "bookings",
        ActivityArea.Agents => "agents",
        ActivityArea.Knowledge => "knowledge",
        ActivityArea.Products => "catalog",
        ActivityArea.Tools => "tools",
        ActivityArea.Channels => "channels",
        ActivityArea.Customers => "customers",
        ActivityArea.Security => "security",
        ActivityArea.Business => "business",
        ActivityArea.Team => "team",
        ActivityArea.Billing => "billing",
        _ => null,
    };

    /// <summary>Where a change was made from, as people say it.</summary>
    public static string? ClientName(string? client) => client switch
    {
        "web" => "Web",
        "mobile" => "Mobile app",
        _ => null,
    };

    /// <summary>The area a type belongs to, from its first part ("team" in "team.invited").</summary>
    public static ActivityArea AreaOf(string action) => action.Split('.')[0] switch
    {
        "inbox" => ActivityArea.Inbox,
        "tasks" => ActivityArea.Tasks,
        "orders" => ActivityArea.Orders,
        "bookings" => ActivityArea.Bookings,
        "agents" => ActivityArea.Agents,
        "knowledge" => ActivityArea.Knowledge,
        "catalog" => ActivityArea.Products,
        "tools" => ActivityArea.Tools,
        "channels" => ActivityArea.Channels,
        "customers" => ActivityArea.Customers,
        "security" => ActivityArea.Security,
        "business" => ActivityArea.Business,
        "team" => ActivityArea.Team,
        "billing" => ActivityArea.Billing,
        _ => ActivityArea.Other,
    };

    /// <summary>The sentence for an event, without who did it (the Who column says that).</summary>
    public static string Sentence(ActivityEvent e)
    {
        var s = e.Subject ?? "";
        var d = e.Detail ?? "";
        return e.Action switch
        {
            "security.signed_in" => d.Length > 0 ? $"Signed in with {d}" : "Signed in",
            "security.password_changed" => "Changed their password",
            "security.password_reset" => "Reset their password from an email link",
            "security.two_factor_on" => "Turned on two-factor authentication",
            "security.two_factor_off" => "Turned off two-factor authentication",
            "security.recovery_codes" => "Got new recovery codes",
            "security.two_factor_method_added" => d.Length > 0 ? $"Added {d} for two-factor authentication" : "Added a way to get sign-in codes",
            "security.two_factor_method_removed" => d.Length > 0 ? $"Removed {d} from two-factor authentication" : "Removed a way to get sign-in codes",
            "security.email_changed" => "Changed their sign-in email",
            "security.devices_signed_out" => d.Length > 0 ? $"Signed out their other devices ({d})" : "Signed out their other devices",
            "security.device_signed_out" => d.Length > 0 ? $"Signed out {d}" : "Signed out a device",
            "security.code_reused" => "Had a sign-in code refused because it had already been used",
            "security.device_registration_blocked" => d.Length > 0
                ? $"Was stopped from turning on fingerprint log-in on {d}: the phone wasn't verified"
                : "Was stopped from turning on fingerprint log-in: the phone wasn't verified",
            "security.access_blocked" => s.Length > 0 ? $"Was blocked: {s} isn't part of their access" : "Was blocked from something their access doesn't allow",
            "team.invited" => d.Length > 0 ? $"Invited {s} as {d}" : $"Invited {s}",
            "team.invite_resent" => $"Sent {s} their invite again",
            "team.invite_withdrawn" => $"Withdrew {s}'s invite",
            "team.invite_expired" => $"{s}'s invite expired without being accepted",
            "team.joined" => d.Length > 0 ? $"Joined the team as {d}" : "Joined the team",
            "team.role_changed" => $"Changed {s}'s role",
            "team.access_changed" => $"Changed {s}'s access",
            "team.removed" => $"Removed {s} from the team",
            "team.role_created" => $"Created the {s} role",
            "team.role_edited" => $"Edited the {s} role",
            "team.role_deleted" => $"Deleted the {s} role",
            "team.permissions_granted" => d.Length > 0 ? $"Gave the {s} role more permissions ({d})" : $"Gave the {s} role more permissions",
            "team.permissions_revoked" => d.Length > 0 ? $"Took permissions away from the {s} role ({d})" : $"Took permissions away from the {s} role",
            "business.profile_changed" => "Updated the business profile",
            "business.logo_changed" => "Changed the business logo",
            "billing.plan_changed" => $"Changed the plan to {d}",
            "channels.connected" or "tools.connected" => $"Connected {s}",
            "channels.disconnected" or "tools.disconnected" => $"Disconnected {s}",
            "channels.connection_lost" => $"Lost the connection to {s}",
            "agents.created" => $"Created the AI agent {s}",
            "agents.edited" => $"Edited {s}",
            "agents.turned_on" => $"Turned on {s}",
            "agents.turned_off" => $"Turned off {s}",
            "agents.deleted" => $"Deleted the AI agent {s}",
            "agents.approval_allowed" => d.Length > 0 ? $"Approved {s}'s request: {d}" : $"Approved {s}'s request",
            "agents.approval_declined" => d.Length > 0 ? $"Turned down {s}'s request: {d}" : $"Turned down {s}'s request",
            "agents.question_answered" => d.Length > 0 ? $"Answered an agent's question in {s}'s chat: {d}" : $"Answered an agent's question in {s}'s chat",
            "agents.question_dismissed" => $"Closed an agent's question in {s}'s chat without answering",
            "agents.tool_denied" => d.Length > 0 ? $"Wasn't allowed to use {s}: {d}" : $"Wasn't allowed to use {s}",
            "agents.question_asked" when e.Actor.Kind == ActorKind.System =>
                $"Asked you about {s}, which the business's knowledge doesn't answer",
            "agents.question_asked" => d.Length > 0 ? $"Asked for approval to use {s}: {d}" : $"Asked for approval to use {s}",
            "agents.handoff" => d.Length > 0 ? d : $"Handed the conversation to {s}",
            "agents.tool_executed" => d.Length > 0 ? $"Used {s} ({d})" : $"Used {s}",
            "agents.tool_failed" => d.Length > 0 ? $"Tried to use {s}, but it failed: {d}" : $"Tried to use {s}, but it failed",
            // Omni words the detail of a decision as its own sentence ("Approved a detail"); the area follows it.
            "knowledge.ingestion_completed" => d.Length > 0 ? $"Learned from {s}: {d}" : $"Learned from {s}",
            "knowledge.ingestion_failed" => d.Length > 0 ? $"Had trouble learning from {s}: {d}" : $"Had trouble learning from {s}",
            "knowledge.suggestion_approved" => d.Length > 0 ? $"{d} about {s}" : $"Approved a detail about {s}",
            "knowledge.suggestion_rejected" => d.Length > 0 ? $"{d} about {s}" : $"Rejected a detail about {s}",
            "knowledge.suggestion_published" => d.Length > 0 ? $"{d} about {s}" : $"Published details about {s}",
            "inbox.taken_over" => d.Length > 0 ? $"Took over {s}'s chat from the AI for {d}" : $"Took over {s}'s chat from the AI",
            "inbox.ai_resumed" => $"Handed {s}'s chat back to the AI",
            "inbox.note_added" => d.Length > 0 ? $"Added a note to {s}'s chat: {d}" : $"Added a note to {s}'s chat",
            "inbox.note_deleted" => $"Deleted a note in {s}'s chat",
            "inbox.pinned" => $"Pinned {s}'s chat",
            "inbox.unpinned" => $"Unpinned {s}'s chat",
            "catalog.items_added" => $"Added {d} to Products & Services",
            "catalog.item_added" => $"Added {s} to Products & Services",
            "catalog.item_edited" => $"Edited {s}",
            "catalog.item_published" => $"Published {s}",
            "catalog.item_deleted" => $"Deleted {s}",
            "catalog.item_availability" => $"Changed whether {s} is available",
            "catalog.items_imported" => d.Length > 0 ? $"Imported items from {s}: {d}" : $"Imported items from {s}",
            "catalog.imported" => d.Length > 0 ? $"Brought in the {s}: {d}" : $"Brought in the {s}",
            "tasks.created" => d.Length > 0 ? $"Added a task ({d}): {s}" : $"Added a task: {s}",
            "tasks.raised" => d.Length > 0 ? $"Raised a task from a chat ({d}): {s}" : $"Raised a task from a chat: {s}",
            "tasks.edited" => $"Edited the task {s}",
            "tasks.status_changed" => d.Length > 0 ? $"Moved {s} to {d}" : $"Changed the status of {s}",
            "tasks.completed" or "tasks.cancelled" => d.Length > 0 ? $"Marked {s} {d}" : $"Closed {s}",
            "tasks.assigned" => d.Length > 0 ? $"Gave {s} to {d}" : $"Assigned {s}",
            "tasks.unassigned" => d.Length > 0 ? $"Took {s} off {d}" : $"Left {s} with nobody",
            "tasks.priority_changed" => d.Length > 0 ? $"Marked {s} {d}" : $"Changed whether {s} is urgent",
            "tasks.due_changed" => $"Changed when {s} is due",
            "tasks.payment_changed" => d.Length > 0 ? $"Set {s}'s payment to {d}" : $"Changed {s}'s payment",
            "tasks.note_added" => d.Length > 0 ? $"Added a note to {s}: {d}" : $"Added a note to {s}",
            "orders.created" => d.Length > 0 ? $"Sent a checkout to {s}: {d}" : $"Sent a checkout to {s}",
            "orders.cancelled" => d.Length > 0 ? $"Cancelled {s}'s order: {d}" : $"Cancelled {s}'s order",
            "orders.checkout_expired" => $"{s}'s checkout ran out before they pressed Pay",
            "orders.link_created" => d.Length > 0 ? $"Made a payment link for {s} ({d})" : $"Made a payment link for {s}",
            "orders.link_expired" => $"{s}'s payment link ran out unpaid",
            "orders.payment_failed" => d.Length > 0 ? $"{s}'s payment couldn't be started: {d}" : $"{s}'s payment couldn't be started",
            "orders.paid" => d.Length > 0 ? $"Received {s}'s payment: {d}" : $"Received {s}'s payment",
            "orders.slot_released" => d.Length > 0 ? $"Let go of {s}'s unpaid booking ({d})" : $"Let go of {s}'s unpaid booking",
            "orders.slot_not_released" => d.Length > 0 ? $"{s}'s unpaid booking couldn't be cancelled: {d}" : $"{s}'s unpaid booking couldn't be cancelled",
            "orders.payment_needs_attention" => d.Length > 0 ? $"{s}'s payment needs a look: {d}" : $"{s}'s payment needs a look",
            "bookings.created" => d.Length > 0 ? $"Booked {s} for {d}" : $"Booked {s}",
            "bookings.rescheduled" => d.Length > 0 ? $"Moved {s} to {d}" : $"Moved {s}",
            "bookings.cancelled" => d.Length > 0 ? $"Cancelled {s} ({d})" : $"Cancelled {s}",
            "customers.imported" => $"Imported {d}",
            "customers.added" => $"Added {s} as a customer",
            "customers.merged" => $"Merged {s}",
            "customers.separated" => $"Separated {s}",
            "customers.exported" => "Downloaded the customer list",
            "customers.deleted" => $"Deleted {s}",
            _ => s.Length > 0 ? $"Changed {s}" : "Made a change",
        };
    }
}
