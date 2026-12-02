using System.Text.Json.Serialization;

namespace Parrot.Domain.Entities;

/// <summary>Where a tool connection stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ToolConnectionStatus>))]
public enum ToolConnectionStatus
{
    /// <summary>Started but not finished: the business never got through the provider's sign-in and settings.</summary>
    SetupIncomplete,

    Connected,

    /// <summary>The provider stopped accepting it (access removed, password changed): it needs signing in again.</summary>
    NeedsAttention,
}

/// <summary>
/// An app a workspace connected for its agents to use, such as Google Calendar. At most one per
/// tool per workspace: the business's own account, used by its team.
/// </summary>
public class ToolConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string WorkspaceId { get; set; }

    /// <summary>Which tool: "google-calendar".</summary>
    public required string ToolId { get; set; }

    public ToolConnectionStatus Status { get; set; }

    /// <summary>The account it's connected to, as the provider names it (for Google, the email address).</summary>
    public string? AccountName { get; set; }

    /// <summary>The action ids the provider allowed ("create-events"). Google lets people untick permissions.</summary>
    public List<string> GrantedActions { get; set; } = [];

    /// <summary>The provider's long-lived token, encrypted. Null until the business signs in. Never returned.</summary>
    public string? RefreshTokenEncrypted { get; set; }

    public DateTime? ConnectedAt { get; set; }

    /// <summary>The user who finished connecting it.</summary>
    public string? ConnectedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Bumped on every change, so a change made from an old screen is refused rather than lost.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>Tool-specific configuration, serialised as JSON. For Calendly: selected event types, user URI, and
    /// plan capabilities. Null for tools that have no settings (Google Calendar).</summary>
    public string? SettingsJson { get; set; }
}
