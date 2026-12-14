using System.ComponentModel;

namespace Parrot.Application.DTOs.Auth;

/// <summary>A sign-in whose password (or Google or Facebook) checked out, waiting for the code emailed to the account.</summary>
[Description("Sent instead of a session when the account has two-factor authentication on. A 6-digit code has been emailed; POST it with id to /api/auth/two-factor/verify.")]
public sealed record TwoFactorChallengeResponse(
    [property: Description("The sign-in waiting for its code. Works for 10 minutes; a resend answers with a new one to use instead.")]
    string Id,
    [property: Description("How the code came: always \"email\".")]
    string Method,
    [property: Description("Where the code went: the account's address.")]
    string Email,
    [property: Description("When this sign-in stops accepting a code; sign in again after that.")]
    DateTime ExpiresAt,
    [property: Description("Always false: there are no recovery codes.")]
    bool CanUseRecoveryCode,
    [property: Description("Every way a code can come: [\"email\"].")]
    IReadOnlyList<string> Methods,
    [property: Description("Why a code is needed: \"two_factor\" (the account has it on) or \"new_device\" (a password log-in in the app from a phone that hasn't set up fingerprint log-in). A new device's resend sends a new code, and the earlier one stops working.")]
    string Reason = "two_factor");

/// <summary>The 200 a sign-in answers with instead of a session when two-factor is on.</summary>
public sealed record TwoFactorRequiredResponse(TwoFactorChallengeResponse TwoFactor);

public sealed record TwoFactorVerifyRequest(string? ChallengeId, string? Code);

public sealed record TwoFactorResendRequest(string? ChallengeId);

/// <summary>Turning two-factor on: a code is on its way to the account's address, and nothing is on until it's entered.</summary>
public sealed record TwoFactorSetupResponse(
    [property: Description("The setup waiting for its code. Works for 10 minutes.")]
    string Id,
    [property: Description("Where the code went: the account's address.")]
    string Email,
    DateTime ExpiresAt);

public sealed record TwoFactorSetupRequest(string? CurrentPassword);

public sealed record TwoFactorSetupResendRequest(string? SetupId);

public sealed record TwoFactorSetupConfirmRequest(string? SetupId, string? Code);

/// <summary>The password; or, for an account without one, the disableId and code from POST two-factor/disable/start.</summary>
public sealed record TwoFactorDisableRequest(string? CurrentPassword, string? DisableId = null, string? Code = null);

/// <summary>How the signed-in account is protected.</summary>
public sealed record AccountSecurityResponse(
    [property: Description("False for an account made with Google or Facebook that never set a password; two-factor needs one to turn on or off.")]
    bool HasPassword,
    [property: Description("Google and Facebook, when linked.")]
    IReadOnlyList<string> SignInProviders,
    [property: Description("True when every sign-in asks for a code emailed to the account.")]
    bool TwoFactorEnabled,
    [property: Description("The ways codes come while two-factor is on: [\"email\"], or none when it's off.")]
    IReadOnlyList<string> Methods);
