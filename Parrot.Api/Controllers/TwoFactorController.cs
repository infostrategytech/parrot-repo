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

/// <summary>
/// Email two-factor authentication: finishing a sign-in with the emailed code, and turning it on and off from
/// Settings › Security on the web and in the app. A wrong code is a 400 TWO_FACTOR_WRONG_CODE (try again); an
/// expired sign-in or setup a 401 TWO_FACTOR_EXPIRED and too many wrong codes a 401 TWO_FACTOR_LOCKED (start again).
/// </summary>
[ApiController]
[Route("api/auth")]
[Monitor(Area = "auth.two_factor")]
public sealed class TwoFactorController(IAuthService auth, TwoFactorService twoFactor) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("two-factor/verify")]
    [EndpointSummary("Finish a sign-in with the emailed code")]
    [EndpointDescription("For a sign-in that answered { twoFactor }: the challenge id and the 6-digit code from the email. Answers with the session, as POST /api/auth/login does. Wrong codes count toward the account's lockout.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorVerify)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> VerifyAsync([FromBody] TwoFactorVerifyRequest request) =>
        Ok(await auth.CompleteTwoFactorSignInAsync(request));

    [AllowAnonymous]
    [HttpPost("two-factor/resend")]
    [EndpointSummary("Email the sign-in code again")]
    [EndpointDescription("Emails a code again and answers with a new challenge id, good for another 10 minutes (up to 30 minutes from the sign-in): finish with that one. Codes already emailed still work. Up to 5 resends per sign-in, 20 seconds apart: too soon is a 400 TWO_FACTOR_RESEND_WAIT, too many a 401 TWO_FACTOR_EXPIRED (sign in again). An email that couldn't be sent is a 503 TWO_FACTOR_NOT_SENT.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorResend)]
    [ProducesResponseType(typeof(TwoFactorChallengeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TwoFactorChallengeResponse>> ResendAsync([FromBody] TwoFactorResendRequest request) =>
        Ok(await twoFactor.ResendSignInAsync(request.ChallengeId));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpGet("security")]
    [EndpointSummary("How the signed-in account is protected")]
    [EndpointDescription("Whether it has a password, which of Google and Facebook are linked, and whether two-factor is on.")]
    [ProducesResponseType(typeof(AccountSecurityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AccountSecurityResponse>> ReadAsync() =>
        Ok(await twoFactor.ReadAsync(UserId()));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("two-factor/setup")]
    [EndpointSummary("Start turning on two-factor authentication")]
    [EndpointDescription("Checks the current password and emails a 6-digit code to the account's address. Nothing is on until POST /api/auth/two-factor/setup/confirm gets that code. An account without a password (made with Google or Facebook) sends no password: the emailed code proves it. A wrong password is a 400; two-factor already on is a 409.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorSettings)]
    [ProducesResponseType(typeof(TwoFactorSetupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TwoFactorSetupResponse>> BeginSetupAsync([FromBody] TwoFactorSetupRequest request) =>
        Ok(await twoFactor.BeginSetupAsync(UserId(), request.CurrentPassword));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("two-factor/setup/resend")]
    [EndpointSummary("Email the setup code again")]
    [EnableRateLimiting(RateLimitPolicies.ResendVerification)]
    [ProducesResponseType(typeof(TwoFactorSetupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TwoFactorSetupResponse>> ResendSetupAsync([FromBody] TwoFactorSetupResendRequest request) =>
        Ok(await twoFactor.ResendSetupAsync(UserId(), request.SetupId));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("two-factor/setup/confirm")]
    [EndpointSummary("Turn on two-factor authentication with the emailed code")]
    [EndpointDescription("From then on every sign-in, with a password or with Google or Facebook, asks for a code emailed to the account. The account's owner is emailed that it's on.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorSettings)]
    [ProducesResponseType(typeof(AccountSecurityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AccountSecurityResponse>> ConfirmSetupAsync([FromBody] TwoFactorSetupConfirmRequest request) =>
        Ok(await twoFactor.ConfirmSetupAsync(UserId(), request.SetupId, request.Code));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("two-factor/disable/start")]
    [EndpointSummary("Email the code that turns off two-factor (accounts without a password)")]
    [EndpointDescription("For an account made with Google or Facebook, which has no password: emails a 6-digit code, and POST /api/auth/two-factor/disable takes it with the disableId answered here. Call it again for a new code. An account with a password is a 400 (it uses the password); two-factor already off is a 409.")]
    [EnableRateLimiting(RateLimitPolicies.ResendVerification)]
    [ProducesResponseType(typeof(TwoFactorSetupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TwoFactorSetupResponse>> BeginDisableAsync() =>
        Ok(await twoFactor.BeginDisableAsync(UserId()));

    [Authorize]
    [AllowWithoutWorkspace]
    [HttpPost("two-factor/disable")]
    [EndpointSummary("Turn off two-factor authentication")]
    [EndpointDescription("Takes the current password; an account without one sends the disableId and code from POST /api/auth/two-factor/disable/start instead. The account's owner is emailed that it's off.")]
    [EnableRateLimiting(RateLimitPolicies.TwoFactorSettings)]
    [ProducesResponseType(typeof(AccountSecurityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AccountSecurityResponse>> DisableAsync([FromBody] TwoFactorDisableRequest request) =>
        Ok(await twoFactor.DisableAsync(UserId(), request.CurrentPassword, request.DisableId, request.Code));

    private string UserId() => User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
}
