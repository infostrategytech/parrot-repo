namespace Parrot.Domain.Entities;

/// <summary>
/// A phone the person turned fingerprint log-in on for. The phone keeps a device token in its secure storage and only
/// hands it over after its own fingerprint check; the API keeps only the token's hash. Trading the token signs the
/// person in without their password or the two-factor code: the phone was set up from a session that had passed both.
/// Ends when turned off, on "Not you?", when the password changes or is reset, or after
/// <c>TrustedDevices.IdleLifetime</c> unused.
/// </summary>
public class TrustedDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string UserId { get; set; }

    /// <summary>What the phone called itself ("Pixel 8"), from X-Yara-Device.</summary>
    public string? DeviceName { get; set; }

    /// <summary>SHA-256 of the device token's secret (hex).</summary>
    public required string SecretHash { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime LastUsedAt { get; set; }

    /// <summary>When it ends unless it's used: each log-in with it moves it on.</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>turned_off, forgotten, password_changed, password_reset, replaced.</summary>
    public string? RevokedReason { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}
