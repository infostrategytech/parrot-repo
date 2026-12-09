using System.Net;
using System.Text;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Auth.TwoFactor;
using Parrot.Web.Features.Settings;
using Xunit;

namespace Test.Parrot.Api.Tests.Web.Settings;

// The web's email two-factor against the API: each errorCode lands where the page can act on it, and a problem while
// signed in never reads as the session having ended.
public class EmailTwoFactorClientTests
{
    [Fact]
    public async Task TheEmailedCodeFinishesTheSignInWithTheSession()
    {
        var api = new Api(HttpStatusCode.OK, """{"token":"t","expiresAt":"2030-01-01T00:00:00Z","userId":"u","email":"ada@shop.ng","workspaceId":"w","role":"Owner","permissions":[]}""");

        var result = await new ApiTwoFactorSignIn(api.Client).VerifyAsync("challenge-1", "482913");

        Assert.Equal(("t", "ada@shop.ng"), (result.Session.Token, result.Session.Email));
        Assert.Null(result.RememberedDevice);
        Assert.Equal("/api/auth/two-factor/verify", api.Path);
        Assert.Contains("\"challengeId\":\"challenge-1\"", api.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "TWO_FACTOR_WRONG_CODE", TwoFactorProblem.WrongCode)]
    [InlineData(HttpStatusCode.Unauthorized, "TWO_FACTOR_LOCKED", TwoFactorProblem.TooManyAttempts)]
    [InlineData(HttpStatusCode.Unauthorized, "TWO_FACTOR_EXPIRED", TwoFactorProblem.SignInExpired)]
    public async Task EachSignInProblemSaysWhetherTryingAgainCanWork(HttpStatusCode status, string code, TwoFactorProblem problem)
    {
        var api = new Api(status, $$"""{"errorCode":"{{code}}","message":"Said by the API."}""");

        var thrown = await Assert.ThrowsAsync<TwoFactorSignInException>(() => new ApiTwoFactorSignIn(api.Client).VerifyAsync("c", "000000"));

        Assert.Equal((problem, "Said by the API."), (thrown.Problem, thrown.Message));
    }

    [Fact]
    public async Task SecurityReadsTwoFactorAndTheSignedInDevices()
    {
        var api = new Api(HttpStatusCode.OK, """{"hasPassword":true,"signInProviders":["Google"],"twoFactorEnabled":true,"methods":["email"]}""");
        api.Next("""[{"id":"6f1c0d4e-0000-0000-0000-000000000001","client":"mobile","deviceName":"Pixel 8","ipAddress":"10.0.0.1","lastUsedAt":"2026-12-07T10:00:00Z","current":false},{"id":"6f1c0d4e-0000-0000-0000-000000000002","client":"web","deviceName":"Web browser","ipAddress":"102.89.1.4","lastUsedAt":"2026-12-07T11:00:00Z","current":true}]""");

        var info = await Security(api).ReadAsync();

        Assert.Equal((true, true, 0), (info.HasPassword, info.TwoFactorEnabled, info.RecoveryCodesRemaining));
        Assert.Equal([TwoFactorMethod.Email], info.Methods);
        Assert.Equal(["Google"], info.SignInProviders);
        Assert.Equal(("yára app", "Pixel 8", true, false), (info.Sessions[0].Browser, info.Sessions[0].Device, info.Sessions[0].Mobile, info.Sessions[0].Current));
        Assert.Equal(("Web browser", "102.89.1.4", true), (info.Sessions[1].Browser, info.Sessions[1].Device, info.Sessions[1].Current));
        Assert.Equal("Bearer signed-in", api.Authorization);
    }

    [Theory]
    [InlineData("VALIDATION_ERROR", SecurityField.Password, false)]
    [InlineData("TWO_FACTOR_WRONG_CODE", SecurityField.Code, false)]
    [InlineData("TWO_FACTOR_EXPIRED", SecurityField.Code, true)]
    [InlineData("TWO_FACTOR_LOCKED", SecurityField.Code, true)]
    public async Task SetupProblemsLandByTheirField(string code, SecurityField field, bool restart)
    {
        var api = new Api(HttpStatusCode.BadRequest, $$"""{"errorCode":"{{code}}","message":"Said by the API."}""");

        var thrown = await Assert.ThrowsAsync<SecurityOperationException>(() => Security(api).ConfirmEmailSetupAsync("setup-1", "000000"));

        Assert.Equal((field, restart, "Said by the API."), (thrown.Field, thrown.RestartSetup, thrown.Message));
    }

    [Fact]
    public async Task TheAuthenticatorAppAndRecoveryCodesAreNeverSent()
    {
        var api = new Api(HttpStatusCode.OK, "{}");

        await Assert.ThrowsAsync<SecurityOperationException>(() => Security(api).BeginSetupAsync("pw"));
        await Assert.ThrowsAsync<SecurityOperationException>(() => Security(api).ReplaceRecoveryCodesAsync("pw", "c"));

        Assert.Null(api.Path);
    }

    private static ApiAccountSecurity Security(Api api)
    {
        var auth = new AuthState();
        auth.SetUser(new AuthResponse { Token = "signed-in", UserId = "u", Email = "ada@shop.ng", WorkspaceId = "w", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        return new ApiAccountSecurity(api.Client, auth);
    }

    private sealed class Api : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _replies = new();

        public Api(HttpStatusCode status, string body)
        {
            _replies.Enqueue((status, body));
            Client = new HttpClient(this) { BaseAddress = new Uri("https://api.test/") };
        }

        public HttpClient Client { get; }
        public string? Path { get; private set; }
        public string? Body { get; private set; }
        public string? Authorization { get; private set; }

        public void Next(string body) => _replies.Enqueue((HttpStatusCode.OK, body));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path ??= request.RequestUri!.AbsolutePath;
            Body ??= request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Authorization ??= request.Headers.Authorization?.ToString();
            var (status, body) = _replies.Count > 1 ? _replies.Dequeue() : _replies.Peek();
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
