using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Api.Utils;
using Parrot.Application.Auth;
using Parrot.Application.DTOs.Auth;
using Parrot.Application.Logging;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

[ApiController]
[Route("api/auth/sso")]
[Monitor(Area = "auth.sso", SlowMs = 3000)] // round trips to Google or Facebook
public class SsoController : ControllerBase
{
    private const string ExternalCookieScheme = "ExternalCookies";

    private readonly IAuthService _authService;
    private readonly FrontendSettings _frontendSettings;
    private readonly IAuthenticationSchemeProvider _schemes;
    private readonly IAppLogger<SsoController> _logger;
    private readonly MobileSsoCodes _mobile;

    public SsoController(
        IAuthService authService,
        IOptions<FrontendSettings> frontendSettings,
        IAuthenticationSchemeProvider schemes,
        IAppLogger<SsoController> logger,
        MobileSsoCodes mobile)
    {
        _authService = authService;
        _frontendSettings = frontendSettings.Value;
        _schemes = schemes;
        _logger = logger;
        _mobile = mobile;
    }

    [HttpGet("google")]
    [EndpointSummary("Start Google sign-in")]
    [EndpointDescription("Challenges the browser over to Google's consent screen. Nobody is signed in yet; the session is made at the callback that follows. The phone app adds code_challenge (PKCE, S256): the sign-in then ends back in the app at yara://auth with a one-time code for POST /api/auth/sso/mobile/redeem, instead of on the web.")]
    public IActionResult InitiateGoogle([FromQuery(Name = "code_challenge")] string? codeChallenge = null)
    {
        if (codeChallenge is not null && !MobileSsoCodes.IsChallenge(codeChallenge))
        {
            return BadRequest(new { message = "code_challenge must be a PKCE S256 challenge." });
        }

        string? callbackUri = Url.Action(nameof(GoogleCallback), "Sso");
        _logger.LogInformation("Google SSO initiated. CallbackUri={CallbackUri} FrontendBaseUrl={FrontendBaseUrl} FromApp={FromApp}", callbackUri, _frontendSettings.BaseUrl, codeChallenge is not null);
        return Challenge(Properties(callbackUri, codeChallenge), GoogleDefaults.AuthenticationScheme);
    }

    [HttpGet("google/callback")]
    [EndpointSummary("Finish Google sign-in")]
    [EndpointDescription("Called by Google. Creates the account on a first sign-in, then redirects to the frontend at /sso-callback with the token, a short-lived refreshToken to trade at POST /api/auth/refresh straight away, and the profile as query parameters — business name and logo are still empty until setup has run. A cancelled exchange or one missing an email address or Google id lands on /login with error=sso_failed or error=sso_missing_claims.")]
    public Task<IActionResult> GoogleCallback() =>
        FinishAsync("Google", failed: "sso_failed", missing: "sso_missing_claims");

    [HttpGet("facebook")]
    [EndpointSummary("Start Facebook sign-in")]
    [EndpointDescription("Sends the browser to Facebook Login, asking for the person's name and email. Nobody is signed in yet; the session is made at the callback that follows. While no Facebook app is configured (FacebookOAuth:AppId and AppSecret), it lands on /login with error=facebook_unavailable.")]
    public async Task<IActionResult> InitiateFacebook([FromQuery(Name = "code_challenge")] string? codeChallenge = null)
    {
        if (codeChallenge is not null && !MobileSsoCodes.IsChallenge(codeChallenge))
        {
            return BadRequest(new { message = "code_challenge must be a PKCE S256 challenge." });
        }

        if (await _schemes.GetSchemeAsync(FacebookDefaults.AuthenticationScheme) is null)
        {
            _logger.LogWarning("Facebook SSO initiated but no Facebook scheme is registered — FacebookOAuth:AppId or AppSecret is missing.");
            return Redirect(codeChallenge is null
                ? $"{_frontendSettings.BaseUrl}/login?error=facebook_unavailable"
                : MobileSsoCodes.ErrorRedirect("facebook_unavailable"));
        }

        string? callbackUri = Url.Action(nameof(FacebookCallback), "Sso");
        _logger.LogInformation("Facebook SSO initiated. CallbackUri={CallbackUri} FrontendBaseUrl={FrontendBaseUrl} FromApp={FromApp}", callbackUri, _frontendSettings.BaseUrl, codeChallenge is not null);
        return Challenge(Properties(callbackUri, codeChallenge), FacebookDefaults.AuthenticationScheme);
    }

    [HttpGet("facebook/callback")]
    [EndpointSummary("Finish Facebook sign-in")]
    [EndpointDescription("Called after Facebook Login. As for Google: creates the account on a first sign-in, then redirects to /sso-callback. A cancelled exchange lands on /login with error=facebook_failed; a Facebook account with no email address (one registered by phone, or with email declined) with error=facebook_no_email.")]
    public Task<IActionResult> FacebookCallback() =>
        FinishAsync("Facebook", failed: "facebook_failed", missing: "facebook_no_email");

    [AllowAnonymous]
    [HttpPost("mobile/redeem")]
    [Monitor("auth.sso.mobile_redeem")]
    [EndpointSummary("Finish Google or Facebook sign-in in the phone app")]
    [EndpointDescription("The app trades the one-time code it was handed at yara://auth, with the code_verifier whose S256 challenge it started the sign-in with, for a session: the same answer as POST /api/auth/login, and the account is made on a first sign-in. The code works once, for a minute. An unknown, expired, used or mismatched code is a 401; so is a locked account.")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> RedeemMobileAsync([FromBody] MobileSsoRedeemRequest request)
    {
        MobileSsoGrant grant = _mobile.Redeem(request.Code, request.CodeVerifier)
            ?? throw new UnauthorizedException("That sign-in has expired. Try again.");

        _logger.LogInformation("{Provider} SSO finished in the app — signing in. Email={Email}", grant.Provider, grant.Email);
        try
        {
            // Made by the app's own request, so the session is recorded as the phone, with its name.
            return Ok(await _authService.ExternalLoginAsync(grant.Email, grant.Provider, grant.ProviderKey));
        }
        catch (TwoFactorRequiredException required)
        {
            // As POST /api/auth/login answers: the app asks for the emailed code next.
            return Ok(new TwoFactorRequiredResponse(required.Challenge));
        }
    }

    private static AuthenticationProperties Properties(string? callbackUri, string? codeChallenge)
    {
        AuthenticationProperties properties = new() { RedirectUri = callbackUri };
        if (codeChallenge is not null)
        {
            properties.Items[MobileSsoCodes.ChallengeItem] = codeChallenge;
        }

        return properties;
    }

    // Both providers end the same way: the external sign-in is read from its short-lived cookie, the account is
    // found or created by email, and the frontend is handed the session.
    private async Task<IActionResult> FinishAsync(string provider, string failed, string missing)
    {
        AuthenticateResult result = await HttpContext.AuthenticateAsync(ExternalCookieScheme);
        // Started by the phone app: it ends back in the app.
        string? challenge = MobileSsoCodes.ChallengeOf(result.Properties);
        string Failed(string error) => challenge is null
            ? $"{_frontendSettings.BaseUrl}/login?error={error}"
            : MobileSsoCodes.ErrorRedirect(error);

        if (!result.Succeeded || result.Principal is null)
        {
            _logger.LogWarning("{Provider} SSO callback — authentication failed or was cancelled. Failure={Failure}", provider, result.Failure?.Message ?? "(no message)");
            return Redirect(Failed(failed));
        }

        string? email = result.Principal.FindFirstValue(ClaimTypes.Email);
        string? providerKey = result.Principal.FindFirstValue(ClaimTypes.NameIdentifier);

        _logger.LogInformation("{Provider} SSO callback — claims received. EmailPresent={EmailPresent} ProviderKeyPresent={ProviderKeyPresent}", provider, email is not null, providerKey is not null);

        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(providerKey))
        {
            await HttpContext.SignOutAsync(ExternalCookieScheme);
            _logger.LogWarning("{Provider} SSO callback — missing required claims; redirecting with error={Error}", provider, missing);
            return Redirect(Failed(missing));
        }

        await HttpContext.SignOutAsync(ExternalCookieScheme);

        if (challenge is not null)
        {
            // No session in this address: a one-time code only the app that started the sign-in can trade.
            _logger.LogInformation("{Provider} SSO callback — handing back to the app. Email={Email}", provider, email);
            return Redirect(_mobile.RedirectFor(new MobileSsoGrant(email, provider, providerKey), challenge));
        }

        _logger.LogInformation("{Provider} SSO callback — calling ExternalLoginAsync. Email={Email}", provider, email);
        // The session goes to the frontend in this redirect's address, so its refresh token is a short-lived one the
        // page trades at once (POST /api/auth/refresh): left in a log or the browser's history, it's soon worthless.
        AuthResponse authResponse;
        try
        {
            authResponse = await _authService.ExternalLoginAsync(email, provider, providerKey, handoff: true);
        }
        catch (TwoFactorRequiredException required)
        {
            // Two-factor is on: no session in this address, only the challenge; /verify-sign-in takes the code.
            TwoFactorChallengeResponse waiting = required.Challenge;
            _logger.LogInformation("{Provider} SSO callback — two-factor code sent; handing the challenge to the frontend. Email={Email}", provider, email);
            return Redirect(string.Format(
                "{0}/sso-callback?twoFactor={1}&email={2}&method={3}&methods={4}",
                _frontendSettings.BaseUrl,
                Uri.EscapeDataString(waiting.Id),
                Uri.EscapeDataString(waiting.Email),
                Uri.EscapeDataString(waiting.Method),
                Uri.EscapeDataString(string.Join(',', waiting.Methods))));
        }

        _logger.LogInformation("{Provider} SSO callback — session issued. UserId={UserId} WorkspaceId={WorkspaceId}", provider, authResponse.UserId, authResponse.WorkspaceId);

        // Business name and logo are filled in by the setup step after sign-in,
        // so both are optional here and the callback must not assume them.
        string redirectUrl = string.Format(
            "{0}/sso-callback?token={1}&expiresAt={2}&userId={3}&email={4}&businessName={5}&logoUrl={6}&phoneNumber={7}&workspaceId={8}&role={9}&permissions={10}&refreshToken={11}",
            _frontendSettings.BaseUrl,
            Uri.EscapeDataString(authResponse.Token),
            Uri.EscapeDataString(authResponse.ExpiresAt.ToString("O")),
            Uri.EscapeDataString(authResponse.UserId),
            Uri.EscapeDataString(authResponse.Email),
            Uri.EscapeDataString(authResponse.BusinessName ?? string.Empty),
            Uri.EscapeDataString(authResponse.LogoUrl ?? string.Empty),
            Uri.EscapeDataString(authResponse.PhoneNumber ?? string.Empty),
            Uri.EscapeDataString(authResponse.WorkspaceId),
            Uri.EscapeDataString(authResponse.Role),
            Uri.EscapeDataString(string.Join(',', authResponse.Permissions)),
            Uri.EscapeDataString(authResponse.RefreshToken ?? string.Empty));

        return Redirect(redirectUrl);
    }
}

/// <param name="Code">The code the app was handed at yara://auth?code=….</param>
/// <param name="CodeVerifier">The PKCE code_verifier the sign-in's code_challenge was made from.</param>
public sealed record MobileSsoRedeemRequest(string? Code, string? CodeVerifier);
