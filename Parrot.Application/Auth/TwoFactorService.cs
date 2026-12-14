using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Parrot.Application.DTOs.Auth;
using Parrot.Application.Email;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Auth;

/// <summary>Thrown by a sign-in that checked out for an account with two-factor on; the controller answers with the challenge.</summary>
public sealed class TwoFactorRequiredException(TwoFactorChallengeResponse challenge) : Exception("A code is needed to finish signing in.")
{
    public TwoFactorChallengeResponse Challenge { get; } = challenge;
}

/// <summary>
/// Email two-factor: when it's on, every sign-in (password, Google or Facebook) ends with a 6-digit code emailed to the
/// account, and turning it on or off takes the password (and, to turn on, a code, which proves the mailbox). An account
/// with no password (made with Google or Facebook) proves itself by the emailed code alone: to turn on, the setup code;
/// to turn off, a code of its own (<see cref="BeginDisableAsync"/>).
///
/// Nothing is stored per challenge. The challenge id is a time-limited, encrypted note of who is signing in and a
/// random nonce; the code is Identity's email TOTP for a purpose that includes that nonce, so a code only works for
/// the challenge it was sent for, and a password change (a new security stamp) voids every code out. Wrong codes
/// count toward the same lockout as wrong passwords.
///
/// A resend at sign-in answers with a new challenge id good for another <see cref="ChallengeLifetime"/>, so a slow
/// email or a wait for the resend doesn't run the sign-in out; it keeps the nonce, so a code from an earlier email
/// still works. The note carries when the sign-in started, how many resends it has had and when the last code went,
/// so resends are capped (<see cref="MaxResends"/>, <see cref="ResendGap"/>, <see cref="SignInLimit"/>) without
/// storing anything.
/// </summary>
public sealed class TwoFactorService(
    UserManager<ApplicationUser> users,
    IDataProtectionProvider protection,
    IEmailService email,
    IOptions<EmailSettings> emailSettings,
    IOptions<AuthSettings> authSettings,
    IWebHostEnvironment env,
    TimeProvider clock,
    IAppLogger<TwoFactorService> logger,
    Parrot.Application.Audit.IAuditTrail? audit = null)
{
    public const string EmailMethod = "email";
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>However many resends, a sign-in can't be finished later than this after it started.</summary>
    public static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(30);

    /// <summary>Codes a sign-in can ask for again; then it's started over.</summary>
    public const int MaxResends = 5;

    /// <summary>The least time between two codes for one sign-in (the apps wait 30 seconds before they offer one).</summary>
    public static readonly TimeSpan ResendGap = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A password log-in in the app from a phone it doesn't know (no fingerprint log-in set up there): the same
    /// emailed code, before the phone gets a session it could turn fingerprint log-in on with. Unlike a two-factor
    /// sign-in, each resend sends a new code and the earlier ones stop working.
    /// </summary>
    public static readonly TimeSpan DeviceResendGap = TimeSpan.FromSeconds(55);

    /// <summary>Why a sign-in is waiting for a code: the account has two-factor on, or the phone is new.</summary>
    public const string TwoFactorReason = "two_factor";
    public const string NewDeviceReason = "new_device";

    private const string SignInPurpose = "signin";
    private const string DevicePurpose = "device";

    // Sign-ins a code has finished, by nonce, so a code (or its challenge) can't finish a second one. The last few
    // are enough: a challenge can't be finished later than SignInLimit after it started.
    private const string UsedProvider = "Parrot.SignInCodes";
    private const string UsedName = "used";
    private const int UsedKept = 20;
    private const string SetupPurpose = "setup";
    private const string DisablePurpose = "disable";

    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("Parrot.Auth.TwoFactor.v1").ToTimeLimitedDataProtector();

    // ------------------------------------------------------------------ Sign-in

    /// <summary>Emails a code and returns the challenge the client finishes the sign-in with.</summary>
    public async Task<TwoFactorChallengeResponse> StartSignInAsync(ApplicationUser user)
    {
        (string id, DateTime expires) = await IssueAsync(user, SignInPurpose);
        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogInformation("Two-factor code sent for sign-in. Email: {Email}", user.Email);
        }

        return Challenge(id, user, expires);
    }

    /// <summary>A password log-in from a phone the account doesn't trust yet: emails a code the phone must enter first.</summary>
    public async Task<TwoFactorChallengeResponse> StartNewDeviceAsync(ApplicationUser user)
    {
        (string id, DateTime expires) = await IssueAsync(user, DevicePurpose);
        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogInformation("New device: verification code sent. Email: {Email}", user.Email);
        }

        return Challenge(id, user, expires, NewDeviceReason);
    }

    /// <summary>
    /// Emails a code again and answers with the challenge to finish with from now on: another
    /// <see cref="ChallengeLifetime"/>, up to <see cref="SignInLimit"/> from the sign-in. Codes already sent still work.
    /// </summary>
    public async Task<TwoFactorChallengeResponse> ResendSignInAsync(string? challengeId)
    {
        Opened challenge = await OpenNoteAsync(challengeId, SignInPurpose, orDevice: true);
        ApplicationUser user = challenge.User;
        await RefuseIfLockedAsync(user, signingIn: true);
        bool device = challenge.Purpose == DevicePurpose;

        DateTimeOffset now = clock.GetUtcNow();
        if (challenge.Resends >= MaxResends)
        {
            throw TwoFactorException.TooManyResends();
        }

        if (challenge.SentAt is { } sent && now - sent < (device ? DeviceResendGap : ResendGap))
        {
            throw TwoFactorException.ResendTooSoon();
        }

        DateTimeOffset started = challenge.StartedAt ?? now;
        DateTimeOffset expires = Min(now.Add(ChallengeLifetime), started.Add(SignInLimit));
        // A new device gets a new code: the one it replaces stops working. A two-factor sign-in keeps its codes.
        string nonce = device ? NewNonce() : challenge.Nonce;
        string id = Protect(challenge.Purpose, user.Id, nonce, started, challenge.Resends + 1, now, expires);

        if (device)
        {
            // The challenge it replaces is over too, so the code sent with it can't finish the sign-in either.
            await MarkUsedAsync(user, challenge.Nonce);
        }

        if (!await SendCodeAsync(user, challenge.Purpose, nonce))
        {
            // Said now, rather than left to look like an email that's slow to come.
            throw TwoFactorException.NotSent();
        }

        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogInformation("Two-factor code sent again for sign-in ({Resends} of {Max}). Email: {Email}",
                challenge.Resends + 1, MaxResends, user.Email);
        }

        return Challenge(id, user, expires.UtcDateTime, device ? NewDeviceReason : TwoFactorReason);
    }

    /// <summary>The account whose sign-in the code finishes; the caller issues the session.</summary>
    public async Task<ApplicationUser> VerifySignInAsync(string? challengeId, string? code) =>
        (await VerifyAnySignInAsync(challengeId, code)).User;

    /// <summary>
    /// The account whose sign-in the code finishes, and whether it was a new device's. A code finishes one sign-in:
    /// sent again (the same code, or the same challenge with any code) it's refused, and logged.
    /// </summary>
    public async Task<(ApplicationUser User, bool NewDevice)> VerifyAnySignInAsync(string? challengeId, string? code)
    {
        Opened challenge = await OpenNoteAsync(challengeId, SignInPurpose, orDevice: true);
        ApplicationUser user = challenge.User;
        bool device = challenge.Purpose == DevicePurpose;
        if (await UsedAsync(user, challenge.Nonce))
        {
            await RefuseReuseAsync(user);
        }

        await CheckCodeAsync(user, challenge.Purpose, challenge.Nonce, code);
        if (!await MarkUsedAsync(user, challenge.Nonce))
        {
            // Another request finished it at the same moment.
            await RefuseReuseAsync(user);
        }

        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogInformation(device ? "New device verified. Email: {Email}" : "Two-factor sign-in completed. Email: {Email}", user.Email);
        }

        return (user, device);
    }

    // ---------------------------------------------------------------- Settings

    public async Task<AccountSecurityResponse> ReadAsync(string userId)
    {
        ApplicationUser user = await FindAsync(userId);
        IList<UserLoginInfo> logins = await users.GetLoginsAsync(user);
        return new AccountSecurityResponse(
            await users.HasPasswordAsync(user),
            logins.Select(login => login.LoginProvider).Distinct().ToList(),
            user.TwoFactorEnabled,
            user.TwoFactorEnabled ? [EmailMethod] : []);
    }

    /// <summary>
    /// Checks the password (an account without one skips it) and emails a code; two-factor is on only once that code
    /// comes back.
    /// </summary>
    public async Task<TwoFactorSetupResponse> BeginSetupAsync(string userId, string? currentPassword)
    {
        ApplicationUser user = await FindAsync(userId);
        if (user.TwoFactorEnabled)
        {
            throw new ConflictException("Two-factor authentication is already on.");
        }

        if (await users.HasPasswordAsync(user))
        {
            await CheckPasswordAsync(user, currentPassword);
        }

        (string id, DateTime expires) = await IssueAsync(user, SetupPurpose);
        return new TwoFactorSetupResponse(id, user.Email!, expires);
    }

    public async Task<TwoFactorSetupResponse> ResendSetupAsync(string userId, string? setupId)
    {
        (ApplicationUser user, string nonce, DateTime expires) = await OpenAsync(setupId, SetupPurpose, userId);
        if (!await SendCodeAsync(user, SetupPurpose, nonce))
        {
            throw TwoFactorException.NotSent();
        }

        return new TwoFactorSetupResponse(setupId!, user.Email!, expires);
    }

    public async Task<AccountSecurityResponse> ConfirmSetupAsync(string userId, string? setupId, string? code)
    {
        (ApplicationUser user, string nonce, _) = await OpenAsync(setupId, SetupPurpose, userId);
        await CheckCodeAsync(user, SetupPurpose, nonce, code);

        if (!user.TwoFactorEnabled)
        {
            IdentityResult result = await users.SetTwoFactorEnabledAsync(user, true);
            if (!result.Succeeded)
            {
                throw new ValidationException(result.Errors.Select(e => e.Description));
            }

            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogInformation("Two-factor authentication turned on. Email: {Email}", user.Email);
            }

            await NotifyAsync(user, on: true);
            if (audit is not null) await audit.RecordForPersonAsync(user.Id, Parrot.Application.Audit.AuditActions.TwoFactorOn);
        }

        return await ReadAsync(userId);
    }

    /// <summary>
    /// For an account without a password: emails the code that turns two-factor off (<see cref="DisableAsync"/> with
    /// it). An account with a password turns it off with the password instead (400).
    /// </summary>
    public async Task<TwoFactorSetupResponse> BeginDisableAsync(string userId)
    {
        ApplicationUser user = await FindAsync(userId);
        if (!user.TwoFactorEnabled)
        {
            throw new ConflictException("Two-factor authentication is already off.");
        }

        if (await users.HasPasswordAsync(user))
        {
            throw new ValidationException("Enter your password to turn off two-factor authentication.");
        }

        await RefuseIfLockedAsync(user, signingIn: false);
        (string id, DateTime expires) = await IssueAsync(user, DisablePurpose);
        return new TwoFactorSetupResponse(id, user.Email!, expires);
    }

    /// <summary>With the password; or, for an account without one, the code <see cref="BeginDisableAsync"/> emailed.</summary>
    public async Task<AccountSecurityResponse> DisableAsync(string userId, string? currentPassword, string? disableId = null, string? code = null)
    {
        ApplicationUser user = await FindAsync(userId);
        if (await users.HasPasswordAsync(user))
        {
            await CheckPasswordAsync(user, currentPassword);
        }
        else
        {
            (ApplicationUser owner, string nonce, _) = await OpenAsync(disableId, DisablePurpose, userId);
            await CheckCodeAsync(owner, DisablePurpose, nonce, code);
        }

        if (user.TwoFactorEnabled)
        {
            IdentityResult result = await users.SetTwoFactorEnabledAsync(user, false);
            if (!result.Succeeded)
            {
                throw new ValidationException(result.Errors.Select(e => e.Description));
            }

            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogWarning("Two-factor authentication turned off. Email: {Email}", user.Email);
            }

            await NotifyAsync(user, on: false);
            if (audit is not null) await audit.RecordForPersonAsync(user.Id, Parrot.Application.Audit.AuditActions.TwoFactorOff);
        }

        return await ReadAsync(userId);
    }

    // ------------------------------------------------------------------ Pieces

    private async Task<(string Id, DateTime ExpiresAt)> IssueAsync(ApplicationUser user, string purpose)
    {
        string nonce = NewNonce();
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset expires = now.Add(ChallengeLifetime);
        string id = Protect(purpose, user.Id, nonce, now, 0, now, expires);
        // A failed send leaves the challenge standing: the code page says so if a resend fails too.
        await SendCodeAsync(user, purpose, nonce);
        return (id, expires.UtcDateTime);
    }

    private string Protect(string purpose, string userId, string nonce, DateTimeOffset started, int resends, DateTimeOffset sent, DateTimeOffset expires) =>
        _protector.Protect(string.Join('\n', purpose, userId, nonce,
            started.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            resends.ToString(System.Globalization.CultureInfo.InvariantCulture),
            sent.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)), expires);

    private static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private async Task<bool> UsedAsync(ApplicationUser user, string nonce) =>
        (await users.GetAuthenticationTokenAsync(user, UsedProvider, UsedName))?.Split(' ').Contains(nonce, StringComparer.Ordinal) == true;

    // False when it couldn't be saved: another request changed the account at the same moment (it may have used it).
    private async Task<bool> MarkUsedAsync(ApplicationUser user, string nonce)
    {
        string[] kept = (await users.GetAuthenticationTokenAsync(user, UsedProvider, UsedName))?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        IdentityResult? saved = await users.SetAuthenticationTokenAsync(user, UsedProvider, UsedName,
            string.Join(' ', kept.Append(nonce).TakeLast(UsedKept)));
        return saved is not { Succeeded: false };
    }

    private async Task RefuseReuseAsync(ApplicationUser user)
    {
        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogWarning("A sign-in code was used again and refused. Email: {Email}", user.Email);
        }

        if (audit is not null)
        {
            await audit.RecordForPersonAsync(user.Id, Parrot.Application.Audit.AuditActions.SignInCodeReused);
        }

        throw TwoFactorException.Expired(signingIn: true);
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private sealed record Opened(ApplicationUser User, string Purpose, string Nonce, DateTimeOffset ExpiresAt, DateTimeOffset? StartedAt, int Resends, DateTimeOffset? SentAt);

    // Who the challenge is for, if it's still good. A setup is only ever the signed-in account's own.
    private async Task<(ApplicationUser User, string Nonce, DateTime ExpiresAt)> OpenAsync(string? id, string purpose, string? ownerId = null)
    {
        Opened opened = await OpenNoteAsync(id, purpose, ownerId);
        return (opened.User, opened.Nonce, opened.ExpiresAt.UtcDateTime);
    }

    // orDevice: a sign-in's challenge may be a new device's as well as a two-factor one.
    private async Task<Opened> OpenNoteAsync(string? id, string purpose, string? ownerId = null, bool orDevice = false)
    {
        bool signingIn = purpose == SignInPurpose;
        if (string.IsNullOrWhiteSpace(id))
        {
            throw TwoFactorException.Expired(signingIn);
        }

        string note;
        DateTimeOffset expires;
        try
        {
            note = _protector.Unprotect(id, out expires);
        }
        catch (CryptographicException)
        {
            // Expired, tampered with, or not one of ours: all the same to the person.
            throw TwoFactorException.Expired(signingIn);
        }

        // The data protector checks the time on the machine's clock; this checks it on the service's, as everything
        // else here does.
        if (expires <= clock.GetUtcNow())
        {
            throw TwoFactorException.Expired(signingIn);
        }

        // Three parts: a challenge issued before resends were counted (still good until it expires); six: now.
        string[] parts = note.Split('\n');
        bool purposeFits = parts.Length > 0 && (parts[0] == purpose || (orDevice && parts[0] == DevicePurpose));
        if (parts.Length is not (3 or 6) || !purposeFits || (ownerId is not null && parts[1] != ownerId))
        {
            throw TwoFactorException.Expired(signingIn);
        }

        DateTimeOffset? started = null, sent = null;
        int resends = 0;
        if (parts.Length == 6)
        {
            if (!long.TryParse(parts[3], out long startedAt) || !int.TryParse(parts[4], out resends) || !long.TryParse(parts[5], out long sentAt))
            {
                throw TwoFactorException.Expired(signingIn);
            }

            started = DateTimeOffset.FromUnixTimeSeconds(startedAt);
            sent = DateTimeOffset.FromUnixTimeSeconds(sentAt);
        }

        ApplicationUser user = await users.FindByIdAsync(parts[1]) ?? throw TwoFactorException.Expired(signingIn);
        if (signingIn && parts[0] == SignInPurpose && !user.TwoFactorEnabled)
        {
            // Turned off since (on another device): this sign-in started under rules that no longer hold.
            throw TwoFactorException.Expired(signingIn);
        }

        return new Opened(user, parts[0], parts[2], expires, started, resends, sent);
    }

    private async Task CheckCodeAsync(ApplicationUser user, string purpose, string nonce, string? raw)
    {
        bool signingIn = purpose is SignInPurpose or DevicePurpose;
        await RefuseIfLockedAsync(user, signingIn);

        string? code = Digits(raw);
        bool right = code is not null && (IsDevelopmentCode(code)
            || await users.VerifyUserTokenAsync(user, TokenOptions.DefaultEmailProvider, Purpose(purpose, nonce), code));

        if (!right)
        {
            // Six digits are few enough to guess: wrong ones count toward the lockout wrong passwords do.
            await users.AccessFailedAsync(user);
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogWarning("Two-factor code refused ({Purpose}). Email: {Email}", purpose, user.Email);
            }

            if (await users.IsLockedOutAsync(user))
            {
                throw TwoFactorException.Locked(signingIn);
            }

            throw TwoFactorException.WrongCode();
        }

        await users.ResetAccessFailedCountAsync(user);
    }

    private async Task RefuseIfLockedAsync(ApplicationUser user, bool signingIn)
    {
        if (await users.IsLockedOutAsync(user))
        {
            throw TwoFactorException.Locked(signingIn);
        }
    }

    private async Task CheckPasswordAsync(ApplicationUser user, string? password)
    {
        if (!await users.HasPasswordAsync(user))
        {
            throw new ValidationException("Set a password for your account first: two-factor needs it to turn on or off.");
        }

        if (string.IsNullOrEmpty(password) || !await users.CheckPasswordAsync(user, password))
        {
            throw new ValidationException("Current password is incorrect.");
        }
    }

    private async Task<ApplicationUser> FindAsync(string userId) =>
        await users.FindByIdAsync(userId) ?? throw new NotFoundException("Account not found.");

    /// <summary>False when the email couldn't be sent.</summary>
    private async Task<bool> SendCodeAsync(ApplicationUser user, string purpose, string nonce)
    {
        if (env.IsDevelopment() && !emailSettings.Value.SendInDevelopment)
        {
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogInformation("Two-factor email skipped in Development; use the development code. Email: {Email}", user.Email);
            }

            return true;
        }

        string code = DevelopmentCode() ?? await users.GenerateUserTokenAsync(user, TokenOptions.DefaultEmailProvider, Purpose(purpose, nonce));
        bool newDevice = purpose == DevicePurpose;
        bool signingIn = purpose == SignInPurpose || newDevice;
        bool disabling = purpose == DisablePurpose;
        string subject = newDevice ? "Your Parrot code for a new device"
            : signingIn ? "Your Parrot sign-in code"
            : disabling ? "Your Parrot code to turn off two-factor authentication"
            : "Your Parrot code to turn on two-factor authentication";
        string lead = newDevice ? "Someone logged in to your Parrot account on a phone we don't know yet. Enter this code on that phone to finish logging in:"
            : signingIn ? "Enter this code in Parrot to finish signing in:"
            : disabling ? "Enter this code in Parrot to turn off two-factor authentication:"
            : "Enter this code in Parrot to turn on two-factor authentication:";
        string warning = signingIn
            ? "If you didn't just sign in, someone has your password: change it now."
            : "If you didn't ask for this, someone may be signed in to your account: sign out your other devices in Settings › Security.";
        string heading = newDevice ? "Verify this device" : signingIn ? "Finish signing in" : disabling ? "Turn off two-factor authentication" : "Turn on two-factor authentication";
        string body = $"""
            <h2>{heading}</h2>
            <p>{lead}</p>
            <p style="font-size:28px;font-weight:700;letter-spacing:6px;font-family:monospace">{code}</p>
            <p>It expires in 10 minutes.</p>
            <p>{warning}</p>
            """;

        try
        {
            await email.SendEmailAsync(user.Email!, subject, body);
            return true;
        }
        catch (Exception ex)
        {
            // The challenge still stands: the person can ask for the code again.
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogError(ex, "Could not send the two-factor code to {Email}", user.Email);
            }

            return false;
        }
    }

    // A change to how the account is protected is told to its owner, so one they didn't make doesn't go unseen.
    private async Task NotifyAsync(ApplicationUser user, bool on)
    {
        if (env.IsDevelopment() && !emailSettings.Value.SendInDevelopment)
        {
            return;
        }

        string subject = on ? "Two-factor authentication is on" : "Two-factor authentication is off";
        string body = on
            ? "<h2>Two-factor authentication is on</h2><p>From now on, signing in to Parrot asks for a code we email to this address.</p><p>If you didn't turn it on, change your password now.</p>"
            : "<h2>Two-factor authentication is off</h2><p>Signing in to Parrot no longer asks for an emailed code.</p><p>If you didn't turn it off, change your password now and turn it back on in Settings › Security.</p>";

        try
        {
            await email.SendEmailAsync(user.Email!, subject, body);
        }
        catch (Exception ex)
        {
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogError(ex, "Could not send the two-factor change notice to {Email}", user.Email);
            }
        }
    }

    private static TwoFactorChallengeResponse Challenge(string id, ApplicationUser user, DateTime expires, string reason = TwoFactorReason) =>
        new(id, EmailMethod, user.Email!, expires, CanUseRecoveryCode: false, [EmailMethod], reason);

    private static string Purpose(string purpose, string nonce) => $"TwoFactor:{purpose}:{nonce}";

    // People type "222 222" as readily as "222222"; only the digits matter.
    private static string? Digits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string digits = new([.. raw.Where(char.IsAsciiDigit)]);
        return digits.Length == 6 ? digits : null;
    }

    // As for email verification: both the environment and the setting have to agree.
    private string? DevelopmentCode() =>
        env.IsDevelopment() && !string.IsNullOrEmpty(authSettings.Value.DevelopmentVerificationCode)
            ? authSettings.Value.DevelopmentVerificationCode
            : null;

    private bool IsDevelopmentCode(string code) =>
        DevelopmentCode() is { } fixedCode && string.Equals(code, fixedCode, StringComparison.Ordinal);
}
