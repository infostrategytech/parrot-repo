using System.Security.Cryptography;
using System.Text;
using Parrot.Application.Audit;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Auth;

public interface ITrustedDeviceRepository
{
    Task AddAsync(TrustedDevice device, CancellationToken ct = default);

    Task<TrustedDevice?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>Marks it used and moves its expiry on, only while it's still active. False when it had ended.</summary>
    Task<bool> TouchAsync(Guid id, DateTime now, DateTime expiresAt, CancellationToken ct = default);

    /// <summary>Ends one device. False when it had already ended.</summary>
    Task<bool> RevokeAsync(Guid id, string reason, DateTime now, CancellationToken ct = default);

    /// <summary>Ends every active device of the person's whose name is <paramref name="deviceName"/>, or all of them when null. How many it ended.</summary>
    Task<int> RevokeAllAsync(string userId, string reason, DateTime now, string? deviceName = null, CancellationToken ct = default);
}

/// <summary>
/// Fingerprint log-in on a phone: registering the phone while signed in gives it a device token
/// (<c>{id}.{secret}</c>), which it trades for a session later. See <see cref="TrustedDevice"/>.
/// </summary>
public sealed class TrustedDevices(ITrustedDeviceRepository devices, IAuthClientContext client, TimeProvider clock, IAuditTrail? audit = null)
{
    /// <summary>A phone not used to log in for this long has to be set up again.</summary>
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(90);

    public const string Ended = "Fingerprint log-in has ended on this phone. Log in with your password.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Trusts this phone for the signed-in person. The same phone set up again replaces its earlier token, so a
    /// person has one per phone.
    /// </summary>
    public async Task<(Guid Id, string Token)> RegisterAsync(string userId)
    {
        DateTime now = Now;
        string? name = Trim(client.DeviceName, 120);
        if (name is not null)
        {
            await devices.RevokeAllAsync(userId, "replaced", now, name);
        }

        string secret = AuthSessions.NewToken();
        TrustedDevice device = new()
        {
            UserId = userId,
            DeviceName = name,
            SecretHash = AuthSessions.Hash(secret),
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = now + IdleLifetime,
        };
        await devices.AddAsync(device);
        return (device.Id, $"{device.Id:N}.{secret}");
    }

    /// <summary>
    /// Trusts this phone, as <see cref="RegisterAsync"/>, only from a session whose sign-in verified it (an emailed code,
    /// Google or Facebook, fingerprint log-in): a password alone isn't enough to make a phone trusted. Refused (403),
    /// it's logged in the person's activity.
    /// </summary>
    public async Task<(Guid Id, string Token)> RegisterFromSessionAsync(string userId, Guid? sessionId, AuthSessions sessions)
    {
        if (sessionId is not { } id || !await sessions.IsDeviceVerifiedAsync(id))
        {
            if (audit is not null)
            {
                await audit.RecordForPersonAsync(userId, AuditActions.DeviceRegistrationBlocked, Trim(client.DeviceName, 120));
            }

            throw new DeviceNotVerifiedException();
        }

        return await RegisterAsync(userId);
    }

    /// <summary>Whose device token this is, if it's still good (401 otherwise). Using it keeps it for another <see cref="IdleLifetime"/>.</summary>
    public async Task<TrustedDevice> UseAsync(string? token)
    {
        TrustedDevice device = await FindAsync(token) ?? throw new UnauthorizedException(Ended);
        DateTime now = Now;
        if (!await devices.TouchAsync(device.Id, now, now + IdleLifetime))
        {
            throw new UnauthorizedException(Ended);
        }

        return device;
    }

    /// <summary>Whether the token is a good one of <paramref name="userId"/>'s: this phone has fingerprint log-in for them. Doesn't use it up.</summary>
    public async Task<bool> IsTrustedForAsync(string? token, string userId) =>
        await FindAsync(token) is { } device && device.UserId == userId;

    /// <summary>Ends the device the token belongs to. Says nothing about whether it existed.</summary>
    public async Task ForgetAsync(string? token, string reason)
    {
        if (await FindAsync(token) is { } device)
        {
            await devices.RevokeAsync(device.Id, reason, Now);
        }
    }

    public Task<int> RevokeAllAsync(string userId, string reason) => devices.RevokeAllAsync(userId, reason, Now);

    // The token names its row; the secret is compared by hash, in constant time.
    private async Task<TrustedDevice?> FindAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 256)
        {
            return null;
        }

        int dot = token.IndexOf('.');
        if (dot <= 0 || !Guid.TryParseExact(token[..dot], "N", out Guid id))
        {
            return null;
        }

        TrustedDevice? device = await devices.FindAsync(id);
        if (device is null || !device.IsActive(Now))
        {
            return null;
        }

        byte[] presented = Encoding.ASCII.GetBytes(AuthSessions.Hash(token[(dot + 1)..]));
        byte[] kept = Encoding.ASCII.GetBytes(device.SecretHash);
        return CryptographicOperations.FixedTimeEquals(presented, kept) ? device : null;
    }

    private static string? Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is { } trimmed && trimmed.Length > max ? trimmed[..max] : value.Trim();
}
