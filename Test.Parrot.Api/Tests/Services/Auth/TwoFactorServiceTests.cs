using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Application.Auth;
using Parrot.Application.DTOs.Auth;
using Parrot.Application.Email;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Domain.Exceptions;
using Xunit;

namespace Test.Parrot.Api.Tests.Services.Auth;

internal static class TwoFactorFixture
{
    public static TwoFactorService Service(UserManager<ApplicationUser> users, IEmailService email, IWebHostEnvironment env,
        IDataProtectionProvider? protection = null, TimeProvider? clock = null, global::Parrot.Application.Audit.IAuditTrail? audit = null) =>
        new(users, protection ?? new EphemeralDataProtectionProvider(), email,
            Options.Create(new EmailSettings
            {
                SmtpHost = "localhost",
                SmtpPort = 587,
                SmtpUser = "user",
                SmtpPassword = "pass",
                FromAddress = "from@test.com",
                FromName = "Test",
                BaseUrl = "http://localhost:3000",
            }),
            Options.Create(new AuthSettings { CheckBreachedPasswords = false }),
            env,
            clock ?? TimeProvider.System,
            Mock.Of<IAppLogger<TwoFactorService>>(),
            audit);
}

/// <summary>A clock the test moves on by hand. It starts at the real time, so the data protector's own check agrees.</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

// Email two-factor: a code only finishes the sign-in or setup it was sent for, wrong codes count toward the lockout,
// and turning it on or off takes the password.
public class TwoFactorServiceTests
{
    private const string Code = "482913";
    private const string Password = "Correct-horse-1";

    private readonly Mock<UserManager<ApplicationUser>> _users;
    private readonly Mock<IEmailService> _email = new();
    private readonly TwoFactorService _sut;
    private readonly ManualClock _clock = new();
    private readonly EphemeralDataProtectionProvider _protection = new();
    private readonly Test.Parrot.Api.Tests.Audit.RecordingAuditTrail _audit = new();
    private readonly ApplicationUser _user = new() { Id = "user-1", Email = "ada@shop.ng", UserName = "ada@shop.ng", TwoFactorEnabled = true };
    private readonly List<string> _purposesSent = [];
    private bool _lockedOut;

    public TwoFactorServiceTests()
    {
        _users = new Mock<UserManager<ApplicationUser>>(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        _users.Setup(u => u.FindByIdAsync(_user.Id)).ReturnsAsync(_user);
        _users.Setup(u => u.IsLockedOutAsync(_user)).ReturnsAsync(() => _lockedOut);
        _users.Setup(u => u.HasPasswordAsync(_user)).ReturnsAsync(true);
        _users.Setup(u => u.CheckPasswordAsync(_user, It.IsAny<string>())).ReturnsAsync((ApplicationUser _, string given) => given == Password);
        _users.Setup(u => u.GetLoginsAsync(_user)).ReturnsAsync([]);
        _users.Setup(u => u.AccessFailedAsync(_user)).ReturnsAsync(IdentityResult.Success);
        _users.Setup(u => u.ResetAccessFailedCountAsync(_user)).ReturnsAsync(IdentityResult.Success);
        _users.Setup(u => u.SetTwoFactorEnabledAsync(_user, It.IsAny<bool>()))
            .Callback((ApplicationUser user, bool on) => user.TwoFactorEnabled = on)
            .ReturnsAsync(IdentityResult.Success);
        // Identity's email TOTP, as far as these tests need it: the code works only for the purpose it was made for.
        _users.Setup(u => u.GenerateUserTokenAsync(_user, TokenOptions.DefaultEmailProvider, It.IsAny<string>()))
            .Callback((ApplicationUser _, string _, string purpose) => _purposesSent.Add(purpose))
            .ReturnsAsync(Code);
        _users.Setup(u => u.VerifyUserTokenAsync(_user, TokenOptions.DefaultEmailProvider, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((ApplicationUser _, string _, string purpose, string code) => code == Code && _purposesSent.Contains(purpose));

        Mock<IWebHostEnvironment> env = new();
        env.SetupGet(e => e.EnvironmentName).Returns("Production");
        _sut = TwoFactorFixture.Service(_users.Object, _email.Object, env.Object, _protection, _clock, _audit);
    }

    [Fact]
    public async Task A_sign_in_challenge_emails_a_code_and_the_code_finishes_it()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);

        Assert.Equal(("email", "ada@shop.ng", false), (challenge.Method, challenge.Email, challenge.CanUseRecoveryCode));
        Assert.Equal(["email"], challenge.Methods);
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", It.IsAny<string>(), It.Is<string>(body => body.Contains(Code))), Times.Once);

        ApplicationUser signedIn = await _sut.VerifySignInAsync(challenge.Id, "482 913");

        Assert.Same(_user, signedIn);
        _users.Verify(u => u.ResetAccessFailedCountAsync(_user), Times.Once);
    }

    [Fact]
    public async Task A_wrong_code_counts_toward_the_lockout_and_can_be_tried_again()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);

        TwoFactorException wrong = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, "000000"));

        Assert.Equal((TwoFactorException.WrongCodeError, HttpStatusCode.BadRequest), (wrong.ErrorCode, wrong.StatusCode));
        _users.Verify(u => u.AccessFailedAsync(_user), Times.Once);
        Assert.Same(_user, await _sut.VerifySignInAsync(challenge.Id, Code));
    }

    [Fact]
    public async Task The_wrong_code_that_locks_the_account_ends_the_sign_in()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _users.Setup(u => u.AccessFailedAsync(_user)).Callback(() => _lockedOut = true).ReturnsAsync(IdentityResult.Success);

        TwoFactorException locked = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, "000000"));
        Assert.Equal(TwoFactorException.LockedError, locked.ErrorCode);

        // Not even the right code gets in while it's locked.
        TwoFactorException still = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, Code));
        Assert.Equal(TwoFactorException.LockedError, still.ErrorCode);
    }

    [Fact]
    public async Task A_code_works_only_for_the_challenge_it_was_sent_for()
    {
        TwoFactorChallengeResponse first = await _sut.StartSignInAsync(_user);
        TwoFactorChallengeResponse second = await _sut.StartSignInAsync(_user);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, _purposesSent.Distinct().Count());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-challenge")]
    public async Task An_unknown_or_tampered_challenge_has_expired(string? id)
    {
        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(id, Code));

        Assert.Equal((TwoFactorException.ExpiredError, HttpStatusCode.Unauthorized), (expired.ErrorCode, expired.StatusCode));
    }

    [Fact]
    public async Task A_setup_code_cant_finish_a_sign_in()
    {
        _user.TwoFactorEnabled = false;
        TwoFactorSetupResponse setup = await _sut.BeginSetupAsync(_user.Id, Password);
        _user.TwoFactorEnabled = true;

        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(setup.Id, Code));
        Assert.Equal(TwoFactorException.ExpiredError, expired.ErrorCode);
    }

    [Fact]
    public async Task A_sign_in_started_before_two_factor_was_turned_off_elsewhere_has_expired()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _user.TwoFactorEnabled = false;

        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, Code));
        Assert.Equal(TwoFactorException.ExpiredError, expired.ErrorCode);
    }

    [Fact]
    public async Task Resending_gives_the_sign_in_ten_more_minutes_and_earlier_codes_still_work()
    {
        DateTimeOffset started = _clock.Now;
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        Assert.Equal(started.AddMinutes(10).UtcDateTime, challenge.ExpiresAt, TimeSpan.FromSeconds(1));

        // The first email is slow; the resend goes through eight minutes in.
        _clock.Advance(TimeSpan.FromMinutes(8));
        TwoFactorChallengeResponse again = await _sut.ResendSignInAsync(challenge.Id);

        Assert.NotEqual(challenge.Id, again.Id);
        Assert.Equal(_clock.Now.AddMinutes(10).UtcDateTime, again.ExpiresAt, TimeSpan.FromSeconds(1));
        // The same codes: whichever email arrives first works.
        Assert.Single(_purposesSent.Distinct());
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));

        // Past the first challenge's ten minutes: it has run out, the one the resend gave hasn't.
        _clock.Advance(TimeSpan.FromMinutes(4));
        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, Code));
        Assert.Equal(TwoFactorException.ExpiredError, expired.ErrorCode);
        Assert.Same(_user, await _sut.VerifySignInAsync(again.Id, Code));
    }

    [Fact]
    public async Task A_challenge_runs_out_after_ten_minutes_without_a_resend()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, Code));
        Assert.Equal((TwoFactorException.ExpiredError, HttpStatusCode.Unauthorized), (expired.ErrorCode, expired.StatusCode));
        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ResendSignInAsync(challenge.Id));
    }

    [Fact]
    public async Task A_resend_straight_after_a_code_is_asked_to_wait_and_the_sign_in_goes_on()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _clock.Advance(TimeSpan.FromSeconds(5));

        TwoFactorException wait = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ResendSignInAsync(challenge.Id));

        Assert.Equal((TwoFactorException.ResendWaitError, HttpStatusCode.BadRequest), (wait.ErrorCode, wait.StatusCode));
        _email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        Assert.Same(_user, await _sut.VerifySignInAsync(challenge.Id, Code));
    }

    [Fact]
    public async Task After_five_resends_the_sign_in_has_to_start_again()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        for (int i = 0; i < TwoFactorService.MaxResends; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            challenge = await _sut.ResendSignInAsync(challenge.Id);
        }

        _clock.Advance(TimeSpan.FromSeconds(30));
        TwoFactorException ended = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ResendSignInAsync(challenge.Id));

        Assert.Equal((TwoFactorException.ExpiredError, HttpStatusCode.Unauthorized), (ended.ErrorCode, ended.StatusCode));
        Assert.Contains("too many times", ended.Message);
        // The codes already sent still finish it.
        Assert.Same(_user, await _sut.VerifySignInAsync(challenge.Id, Code));
    }

    [Fact]
    public async Task Resends_cant_keep_a_sign_in_going_past_thirty_minutes()
    {
        DateTimeOffset started = _clock.Now;
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _clock.Advance(TimeSpan.FromMinutes(8));
        challenge = await _sut.ResendSignInAsync(challenge.Id);
        _clock.Advance(TimeSpan.FromMinutes(9));
        challenge = await _sut.ResendSignInAsync(challenge.Id);
        _clock.Advance(TimeSpan.FromMinutes(9));
        challenge = await _sut.ResendSignInAsync(challenge.Id);

        // 26 minutes in: this one is good only to the 30-minute mark, not for another ten.
        Assert.Equal(started.AddMinutes(30).UtcDateTime, challenge.ExpiresAt, TimeSpan.FromSeconds(1));

        _clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(1));
        TwoFactorException expired = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.VerifySignInAsync(challenge.Id, Code));
        Assert.Equal(TwoFactorException.ExpiredError, expired.ErrorCode);
    }

    [Fact]
    public async Task A_resend_whose_email_cant_be_sent_says_so()
    {
        TwoFactorChallengeResponse challenge = await _sut.StartSignInAsync(_user);
        _email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));
        _clock.Advance(TimeSpan.FromSeconds(30));

        TwoFactorException notSent = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ResendSignInAsync(challenge.Id));

        Assert.Equal((TwoFactorException.NotSentError, HttpStatusCode.ServiceUnavailable), (notSent.ErrorCode, notSent.StatusCode));
        // Not the end of the sign-in: once the email is back, asking again works.
        _email.Reset();
        _clock.Advance(TimeSpan.FromSeconds(30));
        await _sut.ResendSignInAsync(challenge.Id);
    }

    [Fact]
    public async Task The_email_gives_the_time_the_code_really_has()
    {
        await _sut.StartSignInAsync(_user);

        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", It.IsAny<string>(), It.Is<string>(body => body.Contains("expires in 10 minutes"))), Times.Once);
    }

    [Fact]
    public async Task A_challenge_issued_before_this_change_still_works_and_can_be_resent()
    {
        // As the service wrote them before: purpose, account and nonce only.
        ITimeLimitedDataProtector protector = _protection.CreateProtector("Parrot.Auth.TwoFactor.v1").ToTimeLimitedDataProtector();
        string old = protector.Protect($"signin\n{_user.Id}\nABC123", _clock.Now.AddMinutes(10));
        _purposesSent.Add("TwoFactor:signin:ABC123");

        Assert.Same(_user, await _sut.VerifySignInAsync(old, Code));
        TwoFactorChallengeResponse again = await _sut.ResendSignInAsync(old);
        Assert.Same(_user, await _sut.VerifySignInAsync(again.Id, Code));
    }

    [Fact]
    public async Task Turning_it_on_takes_the_password_then_the_emailed_code_and_tells_the_owner()
    {
        _user.TwoFactorEnabled = false;

        TwoFactorSetupResponse setup = await _sut.BeginSetupAsync(_user.Id, Password);
        Assert.False(_user.TwoFactorEnabled);

        AccountSecurityResponse security = await _sut.ConfirmSetupAsync(_user.Id, setup.Id, Code);

        Assert.True(security.TwoFactorEnabled);
        Assert.Equal(["email"], security.Methods);
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", "Two-factor authentication is on", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task A_wrong_password_turns_nothing_on_and_sends_no_code()
    {
        _user.TwoFactorEnabled = false;

        ValidationException wrong = await Assert.ThrowsAsync<ValidationException>(() => _sut.BeginSetupAsync(_user.Id, "guess"));

        Assert.Equal("Current password is incorrect.", wrong.Message);
        _email.Verify(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Problems_while_signed_in_are_never_a_401_which_the_apps_take_as_signed_out()
    {
        _user.TwoFactorEnabled = false;
        TwoFactorSetupResponse setup = await _sut.BeginSetupAsync(_user.Id, Password);

        // Someone else's setup, and one that never was.
        TwoFactorException other = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ConfirmSetupAsync("user-2", setup.Id, Code));
        TwoFactorException unknown = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ConfirmSetupAsync(_user.Id, "nope", Code));
        _users.Setup(u => u.AccessFailedAsync(_user)).Callback(() => _lockedOut = true).ReturnsAsync(IdentityResult.Success);
        TwoFactorException locked = await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ConfirmSetupAsync(_user.Id, setup.Id, "000000"));

        Assert.All([other, unknown, locked], problem => Assert.Equal(HttpStatusCode.BadRequest, problem.StatusCode));
        Assert.False(_user.TwoFactorEnabled);
    }

    [Fact]
    public async Task Turning_it_on_and_off_is_logged_for_the_person_and_a_failed_attempt_is_not()
    {
        _user.TwoFactorEnabled = false;
        TwoFactorSetupResponse setup = await _sut.BeginSetupAsync(_user.Id, Password);
        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.ConfirmSetupAsync(_user.Id, setup.Id, "000000"));
        Assert.Empty(_audit.Entries);

        await _sut.ConfirmSetupAsync(_user.Id, setup.Id, Code);
        await Assert.ThrowsAsync<ValidationException>(() => _sut.DisableAsync(_user.Id, "guess"));
        await _sut.DisableAsync(_user.Id, Password);

        Assert.Equal(
            [global::Parrot.Application.Audit.AuditActions.TwoFactorOn, global::Parrot.Application.Audit.AuditActions.TwoFactorOff],
            _audit.Entries.Select(e => e.Action));
        Assert.All(_audit.Entries, e => Assert.Equal(("person", _user.Id), (e.Kind, e.Actor)));
    }

    [Fact]
    public async Task Turning_it_off_takes_the_password_and_tells_the_owner()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _sut.DisableAsync(_user.Id, "guess"));
        Assert.True(_user.TwoFactorEnabled);

        AccountSecurityResponse security = await _sut.DisableAsync(_user.Id, Password);

        Assert.False(security.TwoFactorEnabled);
        Assert.Empty(security.Methods);
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", "Two-factor authentication is off", It.IsAny<string>()), Times.Once);
    }

    // Accounts made with Google or Facebook have no password: the emailed code alone proves it's them.

    [Fact]
    public async Task An_account_without_a_password_turns_it_on_with_the_emailed_code_alone()
    {
        _user.TwoFactorEnabled = false;
        _users.Setup(u => u.HasPasswordAsync(_user)).ReturnsAsync(false);

        TwoFactorSetupResponse setup = await _sut.BeginSetupAsync(_user.Id, currentPassword: null);
        AccountSecurityResponse security = await _sut.ConfirmSetupAsync(_user.Id, setup.Id, Code);

        Assert.True(security.TwoFactorEnabled);
        _users.Verify(u => u.CheckPasswordAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task An_account_without_a_password_turns_it_off_with_an_emailed_code()
    {
        _users.Setup(u => u.HasPasswordAsync(_user)).ReturnsAsync(false);

        TwoFactorSetupResponse disable = await _sut.BeginDisableAsync(_user.Id);
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", "Your Parrot code to turn off two-factor authentication", It.IsAny<string>()), Times.Once);
        AccountSecurityResponse security = await _sut.DisableAsync(_user.Id, null, disable.Id, Code);

        Assert.False(security.TwoFactorEnabled);
        _email.Verify(e => e.SendEmailAsync("ada@shop.ng", "Two-factor authentication is off", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Without_a_password_a_wrong_or_missing_code_leaves_it_on()
    {
        _users.Setup(u => u.HasPasswordAsync(_user)).ReturnsAsync(false);
        TwoFactorSetupResponse disable = await _sut.BeginDisableAsync(_user.Id);

        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.DisableAsync(_user.Id, null, disable.Id, "000000"));
        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.DisableAsync(_user.Id, null, null, Code));

        Assert.True(_user.TwoFactorEnabled);
    }

    [Fact]
    public async Task A_sign_in_or_setup_code_cant_turn_it_off()
    {
        _users.Setup(u => u.HasPasswordAsync(_user)).ReturnsAsync(false);
        TwoFactorChallengeResponse signIn = await _sut.StartSignInAsync(_user);

        await Assert.ThrowsAsync<TwoFactorException>(() => _sut.DisableAsync(_user.Id, null, signIn.Id, Code));
        Assert.True(_user.TwoFactorEnabled);
    }

    [Fact]
    public async Task An_account_with_a_password_cant_turn_it_off_by_email_code()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _sut.BeginDisableAsync(_user.Id));
        await Assert.ThrowsAsync<ValidationException>(() => _sut.DisableAsync(_user.Id, null, "anything", Code));
        Assert.True(_user.TwoFactorEnabled);
    }

    [Fact]
    public async Task An_account_with_a_password_still_needs_it_to_turn_it_on()
    {
        _user.TwoFactorEnabled = false;
        await Assert.ThrowsAsync<ValidationException>(() => _sut.BeginSetupAsync(_user.Id, currentPassword: null));
    }
}
