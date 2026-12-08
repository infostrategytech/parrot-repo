using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Api.Controllers;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Application.DTOs.Auth;
using Parrot.Application.Logging;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Auth;

// "Continue with Google / Facebook" in the phone app: the same sign-in in the phone's browser, ending back in the app
// with a one-time code only the app that started it can trade for its session.
public class MobileSsoTests
{
    private const string Frontend = "https://app.example.test";
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk-and-some-more";

    private static readonly string Challenge = MobileSsoCodes.ChallengeFor(Verifier);

    private readonly Mock<IAuthService> _auth = new();
    private readonly Mock<IAuthenticationSchemeProvider> _schemes = new();
    private readonly Mock<IAuthenticationService> _authentication = new();
    private readonly MobileSsoCodes _codes = Codes();

    public static MobileSsoCodes Codes() =>
        new(new EphemeralDataProtectionProvider(), new MemoryCache(new MemoryCacheOptions()));

    private SsoController Create(ClaimsPrincipal? external = null, string? challenge = null)
    {
        AuthenticationProperties properties = new();
        if (challenge is not null)
        {
            properties.Items[MobileSsoCodes.ChallengeItem] = challenge;
        }

        _authentication.Setup(a => a.AuthenticateAsync(It.IsAny<HttpContext>(), "ExternalCookies"))
            .ReturnsAsync(external is null
                ? AuthenticateResult.Fail("cancelled", properties)
                : AuthenticateResult.Success(new AuthenticationTicket(external, properties, "ExternalCookies")));
        ServiceProvider services = new ServiceCollection().AddSingleton(_authentication.Object).BuildServiceProvider();
        Mock<IUrlHelper> url = new();
        url.Setup(u => u.Action(It.IsAny<UrlActionContext>())).Returns("/api/auth/sso/google/callback");
        return new SsoController(_auth.Object, Options.Create(new FrontendSettings { BaseUrl = Frontend }), _schemes.Object,
            Mock.Of<IAppLogger<SsoController>>(), _codes)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } },
            Url = url.Object,
        };
    }

    private static ClaimsPrincipal Person(string? email) => new(new ClaimsIdentity(
        new[] { new Claim(ClaimTypes.NameIdentifier, "google-456") }
            .Concat(email is null ? [] : [new Claim(ClaimTypes.Email, email)]), "Google"));

    private static AuthResponse Session() =>
        new("token", DateTime.UtcNow.AddMinutes(15), "user-1", "ada@example.test", null, null, null, "ws-1", "Owner", ["*"]);

    private static string CodeIn(IActionResult result)
    {
        string url = Assert.IsType<RedirectResult>(result).Url;
        Assert.StartsWith($"{MobileSsoCodes.AppCallback}?code=", url);
        return QueryHelpers.ParseQuery(new Uri(url).Query)["code"].ToString();
    }

    [Fact]
    public void TheChallengeIsS256OfTheVerifier()
    {
        // RFC 7636, appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            MobileSsoCodes.ChallengeFor("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void StartedFromTheApp_TheChallengeTravelsThroughGoogle()
    {
        ChallengeResult challenge = Assert.IsType<ChallengeResult>(Create().InitiateGoogle(Challenge));

        Assert.Equal(Challenge, challenge.Properties!.Items[MobileSsoCodes.ChallengeItem]);
    }

    [Fact]
    public void StartedFromTheWeb_NothingChanges()
    {
        ChallengeResult challenge = Assert.IsType<ChallengeResult>(Create().InitiateGoogle());

        Assert.False(challenge.Properties!.Items.ContainsKey(MobileSsoCodes.ChallengeItem));
    }

    [Fact]
    public void AChallengeThatIsNotS256_IsRefused()
    {
        Assert.IsType<BadRequestObjectResult>(Create().InitiateGoogle("plain-text"));
    }

    [Fact]
    public async Task WithoutAFacebookApp_TheAppIsToldItIsNotAvailable()
    {
        IActionResult result = await Create().InitiateFacebook(Challenge);

        Assert.Equal("yara://auth?error=facebook_unavailable", Assert.IsType<RedirectResult>(result).Url);
    }

    [Fact]
    public async Task WithAFacebookApp_TheChallengeTravelsThroughFacebook()
    {
        _schemes.Setup(s => s.GetSchemeAsync(FacebookDefaults.AuthenticationScheme))
            .ReturnsAsync(new AuthenticationScheme(FacebookDefaults.AuthenticationScheme, null, typeof(IAuthenticationHandler)));

        ChallengeResult challenge = Assert.IsType<ChallengeResult>(await Create().InitiateFacebook(Challenge));

        Assert.Equal(Challenge, challenge.Properties!.Items[MobileSsoCodes.ChallengeItem]);
    }

    [Fact]
    public async Task FromTheApp_TheBrowserGoesBackToTheAppWithACode_AndNoSession()
    {
        IActionResult result = await Create(Person("ada@example.test"), Challenge).GoogleCallback();

        string url = Assert.IsType<RedirectResult>(result).Url;
        Assert.StartsWith("yara://auth?code=", url);
        Assert.DoesNotContain("token=", url);
        // Nobody is signed in until the app trades the code.
        _auth.Verify(a => a.ExternalLoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task FromTheApp_ProblemsGoBackToTheApp()
    {
        Assert.Equal("yara://auth?error=sso_missing_claims",
            Assert.IsType<RedirectResult>(await Create(Person(email: null), Challenge).GoogleCallback()).Url);
        Assert.Equal("yara://auth?error=facebook_failed",
            Assert.IsType<RedirectResult>(await Create(external: null, Challenge).FacebookCallback()).Url);
    }

    [Fact]
    public async Task TheAppTradesTheCode_ForAFullSession()
    {
        _auth.Setup(a => a.ExternalLoginAsync("ada@example.test", "Google", "google-456", false)).ReturnsAsync(Session());
        string code = CodeIn(await Create(Person("ada@example.test"), Challenge).GoogleCallback());

        ActionResult<AuthResponse> result = await Create().RedeemMobileAsync(new MobileSsoRedeemRequest(code, Verifier));

        Assert.Equal("token", Assert.IsType<AuthResponse>(Assert.IsType<OkObjectResult>(result.Result).Value).Token);
        // Not a handoff: the app keeps the refresh token, it isn't in any address.
        _auth.Verify(a => a.ExternalLoginAsync("ada@example.test", "Google", "google-456", false), Times.Once);
    }

    [Fact]
    public async Task ACodeWorksOnce()
    {
        _auth.Setup(a => a.ExternalLoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), false)).ReturnsAsync(Session());
        string code = CodeIn(await Create(Person("ada@example.test"), Challenge).GoogleCallback());
        await Create().RedeemMobileAsync(new MobileSsoRedeemRequest(code, Verifier));

        await Assert.ThrowsAsync<UnauthorizedException>(() => Create().RedeemMobileAsync(new MobileSsoRedeemRequest(code, Verifier)));
    }

    [Fact]
    public async Task ACaughtCode_IsUselessWithoutTheAppsVerifier()
    {
        string code = CodeIn(await Create(Person("ada@example.test"), Challenge).GoogleCallback());

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            Create().RedeemMobileAsync(new MobileSsoRedeemRequest(code, "someone-elses-verifier-that-is-long-enough-to-pass-0123")));
        _auth.Verify(a => a.ExternalLoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-code")]
    public async Task AMadeUpCode_IsRefused(string? code)
    {
        await Assert.ThrowsAsync<UnauthorizedException>(() => Create().RedeemMobileAsync(new MobileSsoRedeemRequest(code, Verifier)));
    }

    [Fact]
    public void ACodeFromAnotherServerKey_IsRefused()
    {
        string code = Codes().Issue(new MobileSsoGrant("ada@example.test", "Google", "google-456"), Challenge);

        Assert.Null(_codes.Redeem(code, Verifier));
    }
}
