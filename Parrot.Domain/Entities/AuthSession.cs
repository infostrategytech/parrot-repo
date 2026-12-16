namespace Parrot.Domain.Entities;

/// <summary>
/// One signed-in device or browser: what keeps a person signed in past their short-lived access token. Its refresh
/// token is kept only as a hash and changes every time it's used (rotation), so a copied one stops working at the
/// next refresh and, if it's then used, gives itself away. Revoking a session signs that device out: its refresh
/// token is refused, and its access token within a minute (the API checks the session on each request).
/// </summary>
public class AuthSession
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string UserId { get; set; }

    /// <summary>The workspace the session works in now; a workspace switch moves it.</summary>
    public required string WorkspaceId { get; set; }

    /// <summary>web, mobile, or unknown: what the client said it is (the X-Yara-Client header).</summary>
    public required string Client { get; set; }

    /// <summary>What the client called the device ("Pixel 8", "Chrome on macOS"), for the person's list of sessions.</summary>
    public string? DeviceName { get; set; }

    /// <summary>Where it was last used from, for the person's list of sessions.</summary>
    public string? IpAddress { get; set; }

    /// <summary>SHA-256 of the refresh token that works now (hex).</summary>
    public required string RefreshTokenHash { get; set; }

    /// <summary>SHA-256 of the one it replaced: presented again, it was copied, and the session is revoked.</summary>
    public string? PreviousTokenHash { get; set; }

    /// <summary>When the refresh token last changed.</summary>
    public DateTime? RotatedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime LastUsedAt { get; set; }

    /// <summary>When it ends unless it's used: each refresh moves it on (30 days by default).</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>signed_out, revoked, others_revoked, password_changed, password_reset, reused, locked.</summary>
    public string? RevokedReason { get; set; }

    /// <summary>
    /// The phone's Firebase push token, while push is on there: the API sends this session's person their
    /// notifications through it. Ends with the session, so a signed-out phone gets nothing more.
    /// </summary>
    public string? PushToken { get; set; }

    /// <summary>When <see cref="PushToken"/> was last set.</summary>
    public DateTime? PushTokenUpdatedAt { get; set; }

    /// <summary>
    /// The sign-in that started it proved this device, not only the password: an emailed code (two-factor, or a new
    /// phone's check), Google or Facebook, fingerprint log-in, or a new account's own sign-up. Only such a session can
    /// turn fingerprint log-in on. A password alone (the web, or a phone that already has fingerprint log-in) can't.
    /// </summary>
    public bool DeviceVerified { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}
