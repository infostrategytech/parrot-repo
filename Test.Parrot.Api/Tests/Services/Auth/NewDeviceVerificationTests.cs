using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Audit;
using Parrot.Application.Auth;
using Parrot.Application.DTOs.Auth;
using Parrot.Application.Email;
using Parrot.Application.Models;
using Parrot.Domain.Exceptions;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Audit;
using Xunit;

namespace Test.Parrot.Api.Tests.Services.Auth;

// A password log-in in the app from a phone the account doesn't trust yet: an emailed code first (AC-01), a resend
// replaces it (AC-05), a code finishes one sign-in only and a second try is logged (AC-06), five wrong codes lock the
// account for a while (AC-04), and only a verified session can make the phone trusted (AC-03, AC-07).
public class NewDeviceVerificationTests
{
    private readonly Mock<UserManager<ApplicationUser>> _users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
    private readonly Mock<IEmailService> _email = new();
    private readonly ManualClock _clock = new();
    private readonly RecordingAuditTrail _audit = new();
    private readonly ApplicationUser _user = new() { Id = "user-1", Email = "ada.obi@shop.ng", UserName = "ada.obi@shop.ng" };
    private readonly TwoFactorService _sut;

    // Identity's email codes as these tests need them: each purpose (each challenge's nonce) its own code.
    private readonly Dictionary<string, string> _codes = [];
    private readonly Dictionary<string, string> _tokens = [];
    private int _failed;

    public NewDeviceVerificationTests()
    {
        _users.Setup(u => u.FindByIdAsync(_user.Id)).ReturnsAsync(_user);
        _users.Setup(u => u.IsLockedOutAsync(_user)).ReturnsAsync(() => _failed >= 5);
        _users.Setup(u => u.AccessFailedAsync(_user)).Callback(() => _failed++).ReturnsAsync(IdentityResult.Success);
        _users.Setup(u => u.ResetAccessFailedCountAsync(_user)).Callback(() => _failed = 0).ReturnsAsync(IdentityResult.Success);
        _users.Setup(u => u.GenerateUserTokenAsync(_user, TokenOptions.DefaultEmailProvider, It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string _, string purpose) => _codes.TryGetValue(purpose, out string? code) ? code : _codes[purpose] = $"{100001 + _codes.Count}");
        _users.Setup(u => u.VerifyUserTokenAsync(_user, TokenOptions.DefaultEmailProvider, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string _, string purpose, string code) => _codes.TryGetValue(purpose, out string? sent) && sent == code);
        _users.Setup(u => u.GetAuthenticationTokenAsync(_user, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string provider, string name) => _tokens.GetValueOrDefault($"{provider}/{name}"));
        _users.Setup(u => u.SetAuthenticationTokenAsync(_user, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback((ApplicationUser _, string provider, string name, string? value) => _tokens[$"{provider}/{name}"] = value!)
            .ReturnsAsync(IdentityResult.Success);

        Mock<IWebHostEnvironment> env = new();
        env.SetupGet(e => e.EnvironmentName).Returns("Production");
        _sut = TwoFactorFixture.Service(_users.Object, _email.Object, env.Object, new EphemeralDataProtectionProvider(), _clock, _audit);
    }

    private string LastCode => _codes.Values.Last();

    [Fact]
    public async Task A_new_phone_gets_a_code_by_email_even_without_two_factor_and_the_code_finishes_it()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartNewDeviceAsync(_user);

        Assert.Equal((TwoFactorService.NewDeviceReason, "ada.obi@shop.ng"), (challenge.Reason, challenge.Email));
        _email.Verify(e => e.SendEmailAsync("ada.obi@shop.ng", "Your Parrot code for a new device",
            It.Is<string>(body => body.Contains(LastCode) && body.Contains("Verify this device"))), Times.Once);

        (ApplicationUser user, bool newDevice) = await _sut.VerifyAnySignInAsync(challenge.Id, LastCode);
        Assert.Equal((_user, true), (user, newDevice));
    }

    [Fact]
    public async Task A_resend_after_a_minute_sends_a_new_code_and_the_one_it_replaces_stops_working()
    {
        TwoFactorChallengeResponse first = await _sut.StartNewDeviceAsync(_user);
        string firstCode = LastCode;

        // The app waits a minute; asked sooner, it's refused.
        _clock.Advance(TimeSpan.FromSeconds(30));
        TwoFactorException soon = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ResendSignInAsync(first.Id));
        Assert.Equal(TwoFactorException.ResendWaitError, soon.ErrorCode);

        _clock.Advance(TimeSpan.FromSeconds(30));
        TwoFactorChallengeResponse second = await _sut.ResendSignInAsync(first.Id);
        Assert.Equal(TwoFactorService.NewDeviceReason, second.Reason);
        Assert.NotEqual(firstCode, LastCode);

        // The old code with the new challenge is a wrong code; the old challenge is over.
        TwoFactorException wrong = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(second.Id, firstCode));
        Assert.Equal(TwoFactorException.WrongCodeError, wrong.ErrorCode);
        TwoFactorException replaced = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(first.Id, firstCode));
        Assert.Equal(TwoFactorException.ExpiredError, replaced.ErrorCode);

        Assert.True((await _sut.VerifyAnySignInAsync(second.Id, LastCode)).NewDevice);
    }

    [Fact]
    public async Task A_code_finishes_one_sign_in_and_a_second_try_is_refused_and_logged()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartNewDeviceAsync(_user);
        string code = LastCode;
        await _sut.VerifyAnySignInAsync(challenge.Id, code);

        TwoFactorException again = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, code));

        Assert.Equal((TwoFactorException.ExpiredError, HttpStatusCode.Unauthorized), (again.ErrorCode, again.StatusCode));
        Assert.Equal(("user-1", AuditActions.SignInCodeReused), (_audit.Entries.Single().Actor, _audit.Entries.Single().Action));
    }

    [Fact]
    public async Task A_two_factor_code_also_finishes_only_one_sign_in()
    {
        _user.TwoFactorEnabled = true;
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        Assert.Equal(TwoFactorService.TwoFactorReason, challenge.Reason);
        Assert.False((await _sut.VerifyAnySignInAsync(challenge.Id, LastCode)).NewDevice);

        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, LastCode));
    }

    [Fact]
    public async Task Five_wrong_codes_lock_the_account_and_the_right_one_then_doesnt_work()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartNewDeviceAsync(_user);
        for (int i = 0; i < 4; i++)
        {
            TwoFactorException wrong = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, "000000"));
            Assert.Equal(TwoFactorException.WrongCodeError, wrong.ErrorCode);
        }

        TwoFactorException fifth = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, "000000"));
        Assert.Equal((TwoFactorException.LockedError, HttpStatusCode.Unauthorized), (fifth.ErrorCode, fifth.StatusCode));

        TwoFactorException locked = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, LastCode));
        Assert.Equal(TwoFactorException.LockedError, locked.ErrorCode);
    }

    [Fact]
    public async Task An_expired_code_is_refused()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartNewDeviceAsync(_user);
        _clock.Advance(TwoFactorService.ChallengeLifetime + TimeSpan.FromSeconds(1));

        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifyAnySignInAsync(challenge.Id, LastCode));
        Assert.Equal(TwoFactorException.ExpiredError, expired.ErrorCode);
    }

    // ---------------------------------------------------------------- Making the phone trusted

    [Fact]
    public async Task Only_a_session_that_verified_the_phone_can_turn_on_fingerprint_log_in_and_a_refusal_is_logged()
    {
        FakeAuthSessionRepository repository = new();
        AuthSessions sessions = AuthSessionFixture.Sessions(repository, client: new FixedAuthClient("mobile", "Pixel 8"));
        TrustedDevices devices = new(new FakeTrustedDeviceRepository(), new FixedAuthClient("mobile", "Pixel 8"), TimeProvider.System, _audit);
        (var passwordOnly, _) = await sessions.StartAsync("user-1", "ws-1", deviceVerified: false);
        (var verified, _) = await sessions.StartAsync("user-1", "ws-1");

        await Assert.ThrowsAsync<DeviceNotVerifiedException>(() => devices.RegisterFromSessionAsync("user-1", passwordOnly.Id, sessions));
        await Assert.ThrowsAsync<DeviceNotVerifiedException>(() => devices.RegisterFromSessionAsync("user-1", null, sessions));
        (_, string token) = await devices.RegisterFromSessionAsync("user-1", verified.Id, sessions);

        Assert.True(await devices.IsTrustedForAsync(token, "user-1"));
        Assert.False(await devices.IsTrustedForAsync(token, "someone-else"));
        Assert.Equal([AuditActions.DeviceRegistrationBlocked, AuditActions.DeviceRegistrationBlocked], _audit.Entries.Select(e => e.Action));
        Assert.Equal("Pixel 8", _audit.Entries[0].Subject ?? _audit.Entries[0].Detail);
    }

    [Theory]
    [InlineData("ada.obi@shop.ng", "a*****i@shop.ng")]
    [InlineData("ab@shop.ng", "a*@shop.ng")]
    [InlineData("a@shop.ng", "*@shop.ng")]
    [InlineData("averyveryverylongname@shop.ng", "a******e@shop.ng")]
    [InlineData("not-an-email", "not-an-email")]
    public void The_screen_shows_the_address_masked(string email, string shown) => Assert.Equal(shown, EmailMask.Mask(email));

    [Fact]
    public void The_log_reads_the_new_security_events()
    {
        static string Say(string action, string? detail = null) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "ada", "Ada"), action, null, detail));

        Assert.Equal("Had a sign-in code refused because it had already been used", Say("security.code_reused"));
        Assert.Equal("Was stopped from turning on fingerprint log-in on Pixel 8: the phone wasn't verified", Say("security.device_registration_blocked", "Pixel 8"));
        Assert.Equal("Signed in with a code emailed to a new device", Say("security.signed_in", "a code emailed to a new device"));
    }
}
