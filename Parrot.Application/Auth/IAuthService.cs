using Parrot.Application.DTOs.Auth;

namespace Parrot.Application.Auth;

public interface IAuthService
{
    /// <summary>A session when verification is switched off; null when a code is on its way.</summary>
    Task<AuthResponse?> RegisterAsync(RegisterRequest request);

    /// <summary>A session, or <see cref="TwoFactorRequiredException"/> when the account has two-factor on.</summary>
    Task<AuthResponse> LoginAsync(LoginRequest request);

    /// <summary>The emailed code that finishes a sign-in <see cref="LoginAsync"/> or Google/Facebook started.</summary>
    Task<AuthResponse> CompleteTwoFactorSignInAsync(TwoFactorVerifyRequest request);

    Task<AuthResponse> VerifyEmailAsync(VerifyEmailRequest request);

    Task ResendVerificationEmailAsync(ResendVerificationEmailRequest request);

    Task ForgotPasswordAsync(ForgotPasswordRequest request);

    Task ResetPasswordAsync(ResetPasswordRequest request);

    /// <summary>Changes the password and signs out every other session (<paramref name="currentSession"/> stays signed in).</summary>
    Task ChangePasswordAsync(string userId, ChangePasswordRequest request, Guid? currentSession = null);

    /// <summary>
    /// Google or Facebook sign-in. <paramref name="handoff"/>: the session is passed on in a redirect, so its first
    /// refresh token works only briefly (AuthSessions.HandoffLifetime) until the page trades it.
    /// </summary>
    Task<AuthResponse> ExternalLoginAsync(string email, string provider, string providerKey, bool handoff = false);

    /// <summary>
    /// A token working in <paramref name="workspaceId"/>, which the user has to own or belong to. With
    /// <paramref name="sessionId"/> (the caller's own, still active) the same session moves there and no new refresh
    /// token is issued; otherwise a session starts.
    /// </summary>
    Task<AuthResponse> SwitchWorkspaceAsync(string userId, string workspaceId, Guid? sessionId = null);

    /// <summary>Trades a refresh token for a new access token and a new refresh token. 401 when the session has ended.</summary>
    Task<AuthResponse> RefreshAsync(string? refreshToken);

    /// <summary>
    /// Fingerprint log-in: trades a phone's device token (TrustedDevices) for a session, without the password or the
    /// two-factor code. 401 when the phone's fingerprint log-in has ended or the account is locked.
    /// </summary>
    Task<AuthResponse> DeviceLoginAsync(string? deviceToken);
}
