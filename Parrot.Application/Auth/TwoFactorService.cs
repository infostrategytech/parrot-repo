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
/// the challenge it was sent for, and a password change (a new security stamp) voids every code out. A resend sends
/// the code again for the same challenge. Wrong codes count toward the same lockout as wrong passwords.
/// </summary>
public sealed class TwoFactorService(
    UserManager<ApplicationUser> users,
    IDataProtectionProvider protection,
    IEmailService email,
    IOptions<EmailSettings> emailSettings,
    IOptions<AuthSettings> authSettings,
    IWebHostEnvironment env,
    TimeProvider clock,
    IAppLogger<TwoFactorService> logger)
{
    public const string EmailMethod = "email";
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(10);

    private const string SignInPurpose = "signin";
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

    /// <summary>The same code again, for the same challenge.</summary>
    public async Task<TwoFactorChallengeResponse> ResendSignInAsync(string? challengeId)
    {
        (ApplicationUser user, string nonce, DateTime expires) = await OpenAsync(challengeId, SignInPurpose);
        await RefuseIfLockedAsync(user, signingIn: true);
        await SendCodeAsync(user, SignInPurpose, nonce);
        return Challenge(challengeId!, user, expires);
    }

    /// <summary>The account whose sign-in the code finishes; the caller issues the session.</summary>
    public async Task<ApplicationUser> VerifySignInAsync(string? challengeId, string? code)
    {
        (ApplicationUser user, string nonce, _) = await OpenAsync(challengeId, SignInPurpose);
        await CheckCodeAsync(user, SignInPurpose, nonce, code);
        using (logger.BeginEntityScope("User", user.Id))
        {
            logger.LogInformation("Two-factor sign-in completed. Email: {Email}", user.Email);
        }

        return user;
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
        await SendCodeAsync(user, SetupPurpose, nonce);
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
        }

        return await ReadAsync(userId);
    }

    // ------------------------------------------------------------------ Pieces

    private async Task<(string Id, DateTime ExpiresAt)> IssueAsync(ApplicationUser user, string purpose)
    {
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        DateTimeOffset expires = clock.GetUtcNow().Add(ChallengeLifetime);
        string id = _protector.Protect($"{purpose}\n{user.Id}\n{nonce}", expires);
        await SendCodeAsync(user, purpose, nonce);
        return (id, expires.UtcDateTime);
    }

    // Who the challenge is for, if it's still good. A setup is only ever the signed-in account's own.
    private async Task<(ApplicationUser User, string Nonce, DateTime ExpiresAt)> OpenAsync(string? id, string purpose, string? ownerId = null)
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

        string[] parts = note.Split('\n');
        if (parts.Length != 3 || parts[0] != purpose || (ownerId is not null && parts[1] != ownerId))
        {
            throw TwoFactorException.Expired(signingIn);
        }

        ApplicationUser user = await users.FindByIdAsync(parts[1]) ?? throw TwoFactorException.Expired(signingIn);
        if (signingIn && !user.TwoFactorEnabled)
        {
            // Turned off since (on another device): this sign-in started under rules that no longer hold.
            throw TwoFactorException.Expired(signingIn);
        }

        return (user, parts[2], expires.UtcDateTime);
    }

    private async Task CheckCodeAsync(ApplicationUser user, string purpose, string nonce, string? raw)
    {
        await RefuseIfLockedAsync(user, purpose == SignInPurpose);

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
                throw TwoFactorException.Locked(purpose == SignInPurpose);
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

    private async Task SendCodeAsync(ApplicationUser user, string purpose, string nonce)
    {
        if (env.IsDevelopment() && !emailSettings.Value.SendInDevelopment)
        {
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogInformation("Two-factor email skipped in Development; use the development code. Email: {Email}", user.Email);
            }

            return;
        }

        string code = DevelopmentCode() ?? await users.GenerateUserTokenAsync(user, TokenOptions.DefaultEmailProvider, Purpose(purpose, nonce));
        bool signingIn = purpose == SignInPurpose;
        bool disabling = purpose == DisablePurpose;
        string subject = signingIn ? "Your Parrot sign-in code"
            : disabling ? "Your Parrot code to turn off two-factor authentication"
            : "Your Parrot code to turn on two-factor authentication";
        string lead = signingIn ? "Enter this code in Parrot to finish signing in:"
            : disabling ? "Enter this code in Parrot to turn off two-factor authentication:"
            : "Enter this code in Parrot to turn on two-factor authentication:";
        string warning = signingIn
            ? "If you didn't just sign in, someone has your password: change it now."
            : "If you didn't ask for this, someone may be signed in to your account: sign out your other devices in Settings › Security.";
        string heading = signingIn ? "Finish signing in" : disabling ? "Turn off two-factor authentication" : "Turn on two-factor authentication";
        string body = $"""
            <h2>{heading}</h2>
            <p>{lead}</p>
            <p style="font-size:28px;font-weight:700;letter-spacing:6px;font-family:monospace">{code}</p>
            <p>It expires in 5 minutes.</p>
            <p>{warning}</p>
            """;

        try
        {
            await email.SendEmailAsync(user.Email!, subject, body);
        }
        catch (Exception ex)
        {
            // The challenge still stands: the person can ask for the code again.
            using (logger.BeginEntityScope("User", user.Id))
            {
                logger.LogError(ex, "Could not send the two-factor code to {Email}", user.Email);
            }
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

    private static TwoFactorChallengeResponse Challenge(string id, ApplicationUser user, DateTime expires) =>
        new(id, EmailMethod, user.Email!, expires, CanUseRecoveryCode: false, [EmailMethod]);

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
