using System.Text.Json.Serialization;

namespace Parrot.Web.Features.Auth.Models;

public class AuthResponse
{
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }

    // What keeps the browser signed in past the short-lived Token: traded at api/auth/refresh for a new pair before
    // ExpiresAt (SessionRenewal). Null in a session saved before refresh tokens, and in a workspace switch's answer,
    // which keeps the session's own (CarryRefreshFrom).
    public string? RefreshToken { get; set; }
    public DateTime? RefreshTokenExpiresAt { get; set; }
    public Guid? SessionId { get; set; }

    /// <summary>Whether the refresh token can still be traded for a new session token.</summary>
    [JsonIgnore]
    public bool CanRenew => !string.IsNullOrEmpty(RefreshToken) && (RefreshTokenExpiresAt is null || RefreshTokenExpiresAt > DateTime.UtcNow);

    /// <summary>
    /// A session without a refresh token of its own (a workspace switch, a profile update) keeps the one it replaces,
    /// when it's the same person's.
    /// </summary>
    public AuthResponse CarryRefreshFrom(AuthResponse? previous)
    {
        if (string.IsNullOrEmpty(RefreshToken) && previous is { RefreshToken.Length: > 0 } && previous.UserId == UserId)
        {
            RefreshToken = previous.RefreshToken;
            RefreshTokenExpiresAt = previous.RefreshTokenExpiresAt;
            SessionId ??= previous.SessionId;
        }

        return this;
    }
    public string UserId { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    // The workspace this session works in. Everything the token reads and
    // writes belongs to it; switching workspaces issues a new session.
    public string WorkspaceId { get; set; } = string.Empty;

    // A session saved before workspaces has no id. The user's own id is their
    // first workspace, which is what the API assumes for such a token too.
    [JsonIgnore]
    public string CurrentWorkspaceId => string.IsNullOrEmpty(WorkspaceId) ? UserId : WorkspaceId;

    // The current workspace's name. Null until the welcome card has saved one.
    public string? BusinessName { get; set; }

    // The current workspace's logo, or null when none has been uploaded.
    public string? LogoUrl { get; set; }

    // The signed-in user's phone number, if one is set on their account.
    public string? PhoneNumber { get; set; }

    // "Owner", or the role the person was given in this workspace.
    public string Role { get; set; } = "Owner";

    // What the session may do here, e.g. "conversations.reply". The API checks
    // every request itself; this is for showing only what can be used.
    public List<string> Permissions { get; set; } = [];

    // A session saved before teams carries no role, and was always its owner's.
    [JsonIgnore]
    public bool IsOwner => string.IsNullOrEmpty(Role) || Role == "Owner";

    public bool Can(string permission) => IsOwner || Permissions.Contains(permission);

    /// <summary>
    /// Set instead of a session (no token) when the account has two-factor authentication on: the sign-in waits for
    /// its code (Features/Auth/TwoFactor). The API doesn't send this yet.
    /// </summary>
    public Parrot.Web.Features.Auth.TwoFactor.TwoFactorChallenge? TwoFactor { get; set; }

    /// <summary>Whether this session passes an access rule (Parrot.SharedComponents.Layout.AccessRules).</summary>
    public bool Allows(string rule) => Parrot.SharedComponents.Layout.AccessRules.Allows(rule, IsOwner, Can);
}
