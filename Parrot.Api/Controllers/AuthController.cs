using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Api.Utils;
using Parrot.Application.Auth;
using Parrot.Application.DTOs.Auth;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Monitor(Area = "auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    [Monitor("auth.register", SlowMs = 3000)] // password hashing + breached-password lookup
    [HttpPost("register")]
    [EndpointSummary("Sign up with an email address and a password")]
    [EndpointDescription("Email and password only — no phone number is collected at sign-up. With email verification on, the default, this answers 201 with no session and emails a six-digit code that POST /api/Auth/verify-email turns into one; with verification off it answers 200 already signed in. An address already in use is a 409.")]
    [EnableRateLimiting(RateLimitPolicies.Register)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RegisterAsync([FromBody] RegisterRequest request)
    {
        AuthResponse? response = await _authService.RegisterAsync(request);

        // 200 with a session when verification is switched off; 201 with
        // nothing when a code is on its way.
        return response is null ? StatusCode(StatusCodes.Status201Created) : Ok(response);
    }

    [Monitor("auth.login", SlowMs = 1500)] // password hashing by design
    [HttpPost("login")]
    [EndpointSummary("Sign in with an email address or a phone number")]
    [EndpointDescription("Accepts either credential in the same field. Returns a session token plus the profile as it stands; a token is also what the profile endpoints expect as a Bearer header. When the account has two-factor authentication on, the 200 carries { twoFactor } instead of a session: a code has been emailed, and POST /api/auth/two-factor/verify finishes the sign-in.")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(TwoFactorRequiredResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> LoginAsync([FromBody] LoginRequest request)
    {
        try
        {
            return Ok(await _authService.LoginAsync(request));
        }
        catch (TwoFactorRequiredException required)
        {
            return Ok(new TwoFactorRequiredResponse(required.Challenge));
        }
    }

    [HttpPost("verify-email")]
    [EndpointSummary("Turn the emailed code into a session")]
    [EndpointDescription("The second half of sign-up. Six digits, spaces between groups tolerated. The answer is the same session a sign-in would have given; a wrong, expired or already-used code is a 401.")]
    [EnableRateLimiting(RateLimitPolicies.VerifyEmail)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> VerifyEmailAsync([FromBody] VerifyEmailRequest request)
    {
        AuthResponse response = await _authService.VerifyEmailAsync(request);
        return Ok(response);
    }

    [HttpPost("resend-verification")]
    [EndpointSummary("Ask for another verification code")]
    [EndpointDescription("Sends another code to the address. Answers 204 whether or not the address exists or is already confirmed, so it cannot be used to find out which addresses are registered.")]
    [EnableRateLimiting(RateLimitPolicies.ResendVerification)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResendVerificationEmailAsync([FromBody] ResendVerificationEmailRequest request)
    {
        await _authService.ResendVerificationEmailAsync(request);
        return NoContent();
    }

    [HttpPost("forgot-password")]
    [EndpointSummary("Start a password reset")]
    [EndpointDescription("Emails a link carrying the userId and a reset token. Answers 204 whether or not the address is registered, for the same reason as resend-verification: not answering would be an answer.")]
    [EnableRateLimiting(RateLimitPolicies.ForgotPassword)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ForgotPasswordAsync([FromBody] ForgotPasswordRequest request)
    {
        await _authService.ForgotPasswordAsync(request);
        return NoContent();
    }

    [HttpPost("reset-password")]
    [EndpointSummary("Complete a password reset")]
    [EndpointDescription("Takes the userId and token from the emailed link along with the new password. An unknown userId is a 404, an expired or used token and a password that fails the policy are both 400s. The token cannot be used twice.")]
    [EnableRateLimiting(RateLimitPolicies.ResetPassword)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPasswordAsync([FromBody] ResetPasswordRequest request)
    {
        await _authService.ResetPasswordAsync(request);
        return NoContent();
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("change-password")]
    [EndpointSummary("Change the password of the signed-in account")]
    [EndpointDescription("Needs a session. The current password has to match and the new one has to satisfy the password policy: 8 to 128 characters. A missing session is a 401, an account that has since gone is a 404.")]
    [EnableRateLimiting(RateLimitPolicies.ChangePassword)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangePasswordAsync([FromBody] ChangePasswordRequest request)
    {
        string? userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");

        if (userId is null)
        {
            return Unauthorized();
        }

        await _authService.ChangePasswordAsync(userId, request, User.SessionId());
        return NoContent();
    }

    [Monitor("auth.refresh")]
    [AllowAnonymous]
    [HttpPost("refresh")]
    [EndpointSummary("Trade a refresh token for a new session token")]
    [EndpointDescription("Call it before the session token expires (expiresAt), or when a request comes back 401. Answers with a new token and a new refreshToken: the one sent stops working, so keep the new one at once. Sending a refresh token that was already traded is a 401, and once the brief allowance for two refreshes at the same moment has passed it also signs that device out, as the token must have been copied. A signed-out, expired or unknown refresh token is a 401: sign in again.")]
    [EnableRateLimiting(RateLimitPolicies.Refresh)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> RefreshAsync([FromBody] RefreshRequest request) =>
        Ok(await _authService.RefreshAsync(request.RefreshToken));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("logout")]
    [EndpointSummary("Sign out this device")]
    [EndpointDescription("Ends the session the token belongs to: its refresh token stops working at once, and its session token within a minute. Other devices stay signed in.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> LogoutAsync([FromServices] AuthSessions sessions)
    {
        if (User.SessionId() is { } id && User.UserId() is { } userId)
        {
            await sessions.RevokeAsync(userId, id, "signed_out");
        }

        return NoContent();
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpGet("sessions")]
    [EndpointSummary("The devices and browsers signed in to this account")]
    [EndpointDescription("Every session still signed in, most recently used first. current marks the one making this request.")]
    [ProducesResponseType(typeof(IReadOnlyList<SessionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<SessionResponse>>> SessionsAsync([FromServices] AuthSessions sessions)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        Guid? current = User.SessionId();
        IReadOnlyList<Parrot.Domain.Entities.AuthSession> active = await sessions.ListAsync(userId);
        return Ok(active.Select(s => new SessionResponse(s.Id, s.Client, s.DeviceName, s.IpAddress, s.CreatedAt, s.LastUsedAt, s.ExpiresAt, s.Id == current)).ToList());
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpDelete("sessions/{id:guid}")]
    [EndpointSummary("Sign out one device")]
    [EndpointDescription("Ends one of the account's sessions, this one included. A session that isn't the account's, or has already ended, is a 404.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeSessionAsync(Guid id, [FromServices] AuthSessions sessions, [FromServices] Parrot.Application.Audit.IAuditTrail audit)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        // Which device, for the activity log: read before it ends.
        string? device = (await sessions.ListAsync(userId)).FirstOrDefault(s => s.Id == id)?.DeviceName;
        if (!await sessions.RevokeAsync(userId, id, "revoked"))
        {
            throw new NotFoundException("That session has already ended.");
        }

        // Ending this session is signing out, not a security change.
        if (id != User.SessionId())
        {
            await audit.RecordForPersonAsync(userId, Parrot.Application.Audit.AuditActions.DeviceSignedOut, device);
        }

        return NoContent();
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPut("push-token")]
    [EndpointSummary("Send this phone's notifications to its push token")]
    [EndpointDescription("Keeps the phone's Firebase push token on the session making this request, so its person's notifications reach that phone. Sent again whenever Firebase gives the phone a new token. Signing out, or the session ending, stops it. A token already on another session moves to this one. A token that isn't one Firebase gives is a 400; a session from before sessions had ids, or one that has ended, is a 404.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetPushTokenAsync([FromBody] PushTokenRequest request, [FromServices] AuthSessions sessions)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        if (string.IsNullOrWhiteSpace(request.Token))
        {
            throw new ValidationException("Send the phone's push token.");
        }

        if (User.SessionId() is not { } id || !await sessions.SetPushTokenAsync(userId, id, request.Token.Trim()))
        {
            throw new NotFoundException("This sign-in can't get notifications. Sign in again.");
        }

        return NoContent();
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpDelete("push-token")]
    [EndpointSummary("Stop push to this phone")]
    [EndpointDescription("Takes the push token off the session making this request: push is turned off on that phone. Its notifications still wait in the bell. Already off is fine.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ClearPushTokenAsync([FromServices] AuthSessions sessions)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        if (User.SessionId() is { } id)
        {
            await sessions.SetPushTokenAsync(userId, id, null);
        }

        return NoContent();
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("sessions/sign-out-others")]
    [EndpointSummary("Sign out every other device")]
    [EndpointDescription("Ends every session of the account but the one making this request. Answers with how many were ended.")]
    [ProducesResponseType(typeof(SignedOutResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SignedOutResponse>> SignOutOthersAsync([FromServices] AuthSessions sessions, [FromServices] Parrot.Application.Audit.IAuditTrail audit)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        int ended = await sessions.RevokeAllAsync(userId, User.SessionId(), "others_revoked");
        if (ended > 0)
        {
            await audit.RecordForPersonAsync(userId, Parrot.Application.Audit.AuditActions.DevicesSignedOut, ended == 1 ? "1 device" : $"{ended} devices");
        }

        return Ok(new SignedOutResponse(ended));
    }

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("devices")]
    [Monitor("auth.devices.register")]
    [EndpointSummary("Turn on fingerprint log-in for this phone")]
    [EndpointDescription("Needs a session whose sign-in verified this phone: an emailed code (two-factor, or a new phone's check), Google or Facebook, or fingerprint log-in. A session from a password alone is a 403 (DEVICE_NOT_VERIFIED), logged in the activity log. Answers with a deviceToken the phone keeps behind its own fingerprint check and trades at POST /api/auth/device-login. Setting up the same phone (X-Yara-Device) again ends its earlier token. The token ends when turned off (POST /api/auth/devices/forget), when the password changes or is reset, or after 90 days unused.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorSettings)]
    [ProducesResponseType(typeof(TrustedDeviceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TrustedDeviceResponse>> RegisterDeviceAsync([FromServices] TrustedDevices devices, [FromServices] AuthSessions sessions)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        (Guid id, string token) = await devices.RegisterFromSessionAsync(userId, User.SessionId(), sessions);
        return Ok(new TrustedDeviceResponse(id, token, DateTime.UtcNow + TrustedDevices.IdleLifetime));
    }

    [Monitor("auth.device_login")]
    [AllowAnonymous]
    [HttpPost("device-login")]
    [EndpointSummary("Log in with a trusted phone (fingerprint log-in)")]
    [EndpointDescription("Trades the deviceToken from POST /api/auth/devices for a session: the same answer as POST /api/auth/login, without the password or the two-factor code. An unknown, ended or expired token is a 401 (log in with the password and turn it on again); so is a locked account.")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> DeviceLoginAsync([FromBody] DeviceTokenRequest request) =>
        Ok(await _authService.DeviceLoginAsync(request.DeviceToken));

    [AllowAnonymous]
    [HttpPost("devices/forget")]
    [Monitor("auth.devices.forget")]
    [EndpointSummary("Turn off fingerprint log-in for this phone")]
    [EndpointDescription("Ends the device token sent: it no longer logs in. Needs no session, so \"Not you?\" on a signed-out phone can end it too. Always 204, whether or not the token was good.")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ForgetDeviceAsync([FromBody] DeviceTokenRequest request, [FromServices] TrustedDevices devices)
    {
        await devices.ForgetAsync(request.DeviceToken, "turned_off");
        return NoContent();
    }
}
