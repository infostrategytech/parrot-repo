namespace Parrot.Application.Audit;

/// <summary>
/// The activity log's event types: the area first, then what happened. The web and the app turn each into its own
/// sentence, so these never change once used; a new kind gets a new type.
/// </summary>
public static class AuditActions
{
    // Sign-in & security: a person's own account, logged in every business they're in.
    public const string SignedIn = "security.signed_in";
    public const string PasswordChanged = "security.password_changed";
    public const string PasswordReset = "security.password_reset";
    public const string TwoFactorOn = "security.two_factor_on";
    public const string TwoFactorOff = "security.two_factor_off";
    public const string EmailChanged = "security.email_changed";
    public const string DeviceSignedOut = "security.device_signed_out";
    public const string DevicesSignedOut = "security.devices_signed_out";

    /// <summary>Someone tried something their access in the business doesn't allow, and was refused.</summary>
    public const string AccessBlocked = "security.access_blocked";
    /// <summary>A sign-in code (two-factor or a new phone's) sent again after it had finished a sign-in, and refused.</summary>
    public const string SignInCodeReused = "security.code_reused";
    /// <summary>Fingerprint log-in refused: the session's sign-in didn't verify the phone. Detail: the phone.</summary>
    public const string DeviceRegistrationBlocked = "security.device_registration_blocked";

    // Team: the owner's team, logged in the owner's business.
    public const string TeamInvited = "team.invited";
    public const string TeamInviteResent = "team.invite_resent";
    public const string TeamInviteWithdrawn = "team.invite_withdrawn";
    public const string TeamInviteExpired = "team.invite_expired";
    public const string TeamJoined = "team.joined";
    public const string TeamRoleChanged = "team.role_changed";
    public const string TeamAccessChanged = "team.access_changed";
    public const string TeamRemoved = "team.removed";
    public const string TeamRoleCreated = "team.role_created";
    public const string TeamRoleEdited = "team.role_edited";
    public const string TeamRoleDeleted = "team.role_deleted";
    public const string TeamPermissionsGranted = "team.permissions_granted";
    public const string TeamPermissionsRevoked = "team.permissions_revoked";

    // Business profile.
    public const string BusinessProfileChanged = "business.profile_changed";
    public const string BusinessLogoChanged = "business.logo_changed";

    // Channels and tools.
    public const string ChannelConnected = "channels.connected";
    public const string ChannelDisconnected = "channels.disconnected";
    public const string ToolConnected = "tools.connected";
    public const string ToolDisconnected = "tools.disconnected";

    // AI agents.
    public const string AgentCreated = "agents.created";
    public const string AgentEdited = "agents.edited";
    public const string AgentTurnedOn = "agents.turned_on";
    public const string AgentTurnedOff = "agents.turned_off";
    public const string AgentDeleted = "agents.deleted";
    public const string AgentApprovalAllowed = "agents.approval_allowed";
    public const string AgentApprovalDeclined = "agents.approval_declined";
    public const string AgentQuestionAnswered = "agents.question_answered";
    public const string AgentQuestionDismissed = "agents.question_dismissed";

    // What agents do that never reaches Parrot's API, from Omni-AI's activity.events (as the agent, or yára).
    /// <summary>Policy refused a tool call. Subject: the tool; detail: the policy's reason.</summary>
    public const string AgentToolDenied = "agents.tool_denied";
    /// <summary>
    /// The agent needs a person: approval for a tool (as the agent; subject: the tool) or a question the business's
    /// knowledge doesn't answer (as yára; subject: the topic).
    /// </summary>
    public const string AgentQuestionAsked = "agents.question_asked";
    /// <summary>The conversation changed hands. Detail: Omni's sentence ("Handed the conversation to the team").</summary>
    public const string AgentHandoff = "agents.handoff";
    /// <summary>A change made inside Omni-AI (a customer note, a refund). Subject: the tool.</summary>
    public const string AgentToolExecuted = "agents.tool_executed";
    /// <summary>Detail: the tool's error.</summary>
    public const string AgentToolFailed = "agents.tool_failed";

    // The business's knowledge, from Omni-AI's activity.events (as the person who did it, or yára).
    /// <summary>
    /// Files, links, a description or a channel import finished processing. Subject: what was sent ("menu.pdf") or the
    /// channels; detail: what was found ("Found 12 details").
    /// </summary>
    public const string KnowledgeIngestionCompleted = "knowledge.ingestion_completed";
    /// <summary>That processing failed. Detail: how ("It couldn't be read").</summary>
    public const string KnowledgeIngestionFailed = "knowledge.ingestion_failed";
    /// <summary>A suggestion approved or answered. Subject: the area of the business; detail: Omni's words ("Approved a detail").</summary>
    public const string KnowledgeSuggestionApproved = "knowledge.suggestion_approved";
    /// <summary>A suggestion rejected. Subject: the area of the business.</summary>
    public const string KnowledgeSuggestionRejected = "knowledge.suggestion_rejected";
    /// <summary>An agent setup review form went live. Subject: its topic; detail: "Published 5 details".</summary>
    public const string KnowledgeSuggestionPublished = "knowledge.suggestion_published";

    // Inbox: what the team does in a conversation (the subject is the customer).
    public const string InboxTakenOver = "inbox.taken_over";
    public const string InboxAiResumed = "inbox.ai_resumed";
    public const string InboxNoteAdded = "inbox.note_added";
    public const string InboxNoteDeleted = "inbox.note_deleted";
    public const string InboxPinned = "inbox.pinned";
    public const string InboxUnpinned = "inbox.unpinned";

    // Customers: what's done to the list by hand, not each conversation's routine updates.
    public const string CustomerAdded = "customers.added";
    public const string CustomersMerged = "customers.merged";
    public const string CustomersSeparated = "customers.separated";

    // Products & Services: written from the catalog service's events (catalog.events).
    public const string CatalogItemAdded = "catalog.item_added";
    public const string CatalogItemEdited = "catalog.item_edited";
    public const string CatalogItemPublished = "catalog.item_published";
    public const string CatalogItemDeleted = "catalog.item_deleted";

    /// <summary>Only the availability changed, from the list's quick switch. Changes: Availability, before and after.</summary>
    public const string CatalogItemAvailability = "catalog.item_availability";

    /// <summary>The WhatsApp catalogue was brought in. Subject: the number; detail: how many added, updated, removed.</summary>
    public const string CatalogImported = "catalog.imported";

    /// <summary>
    /// Items brought in together from a price list, a spreadsheet or posts: one entry for the lot. Subject: where they
    /// came from; detail: how many added and updated; changes: each item, as Added or Updated.
    /// </summary>
    public const string CatalogItemsImported = "catalog.items_imported";

    // Tasks: from each task's own history, so a change is logged as it was saved. The subject is the task
    // ("Blue bag for Ada (T-12)"); orders, quotes, bookings, refunds and complaints are tasks of their type.
    public const string TaskCreated = "tasks.created";
    /// <summary>An agent raised it from a conversation (the actor is the agent).</summary>
    public const string TaskRaised = "tasks.raised";
    public const string TaskEdited = "tasks.edited";
    /// <summary>Detail: the status it moved to, in its type's words. Changes: Status.</summary>
    public const string TaskStatusChanged = "tasks.status_changed";
    /// <summary>Closed as done (Delivered, Completed, Accepted, Resolved…). Detail: that status.</summary>
    public const string TaskCompleted = "tasks.completed";
    /// <summary>Closed without going ahead (Cancelled, Declined…). Detail: that status.</summary>
    public const string TaskCancelled = "tasks.cancelled";
    /// <summary>Detail: who it was given to.</summary>
    public const string TaskAssigned = "tasks.assigned";
    /// <summary>Detail: who had it.</summary>
    public const string TaskUnassigned = "tasks.unassigned";
    /// <summary>Detail: urgent or not urgent.</summary>
    public const string TaskPriorityChanged = "tasks.priority_changed";
    /// <summary>Changes: Due, before and after.</summary>
    public const string TaskDueChanged = "tasks.due_changed";
    /// <summary>Pay on delivery set, collected, or taken off. Detail: which.</summary>
    public const string TaskPaymentChanged = "tasks.payment_changed";
    /// <summary>Detail: the note, kept to one short line.</summary>
    public const string TaskNoteAdded = "tasks.note_added";

    // Orders, checkout and payments: an agent's cart and what became of it. The subject is the customer and the
    // order's reference; detail the amount or what happened.
    /// <summary>An agent sent the customer a checkout (the actor is the agent, when it said which it is).</summary>
    public const string OrderCreated = "orders.created";
    /// <summary>A newer cart for the same conversation replaced it.</summary>
    public const string OrderCancelled = "orders.cancelled";
    /// <summary>The checkout's time ran out before the customer pressed Pay.</summary>
    public const string OrderCheckoutExpired = "orders.checkout_expired";
    /// <summary>The customer pressed Pay and got a payment link.</summary>
    public const string PaymentLinkCreated = "orders.link_created";
    /// <summary>The payment link ran out unpaid.</summary>
    public const string PaymentLinkExpired = "orders.link_expired";
    /// <summary>The payment link couldn't be made. Detail: why.</summary>
    public const string PaymentFailed = "orders.payment_failed";
    /// <summary>Accelerate confirmed the money arrived, for the order's amount. Detail: how it was confirmed.</summary>
    public const string PaymentVerified = "orders.paid";
    /// <summary>Money arrived but the order needs a look (the wrong amount, or out of stock by then). Detail: why.</summary>
    public const string PaymentNeedsAttention = "orders.payment_needs_attention";
    /// <summary>The checkout ran out unpaid, so the slot booked for it was let go: its booking cancelled. Detail: when the slot was.</summary>
    public const string OrderSlotReleased = "orders.slot_released";
    /// <summary>The checkout ran out unpaid, but its booking couldn't be cancelled: someone has to. Detail: why.</summary>
    public const string OrderSlotNotReleased = "orders.slot_not_released";

    // Bookings: appointments put in the business's Google Calendar from a conversation. Subject: the appointment;
    // detail: when.
    public const string BookingCreated = "bookings.created";
    /// <summary>Changes: Time, before and after.</summary>
    public const string BookingRescheduled = "bookings.rescheduled";
    public const string BookingCancelled = "bookings.cancelled";

    /// <summary>The areas, as the first part of a type, for the Area filter.</summary>
    public static readonly IReadOnlySet<string> Areas = new HashSet<string>(StringComparer.Ordinal)
    {
        "agents", "knowledge", "catalog", "inbox", "tasks", "orders", "bookings", "tools", "channels", "customers", "security", "business",
        "team", "billing",
    };
}

/// <summary>Who did it.</summary>
public static class AuditActorKinds
{
    public const string Person = "person";
    public const string Agent = "agent";
    public const string System = "system";
}
