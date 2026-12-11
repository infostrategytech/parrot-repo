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

    /// <summary>The areas, as the first part of a type, for the Area filter.</summary>
    public static readonly IReadOnlySet<string> Areas = new HashSet<string>(StringComparer.Ordinal)
    {
        "agents", "catalog", "inbox", "tools", "channels", "customers", "security", "business", "team", "billing",
    };
}

/// <summary>Who did it.</summary>
public static class AuditActorKinds
{
    public const string Person = "person";
    public const string Agent = "agent";
    public const string System = "system";
}
