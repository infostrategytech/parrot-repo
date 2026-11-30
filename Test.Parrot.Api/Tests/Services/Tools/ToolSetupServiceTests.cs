using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Auth;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Connecting a workspace's Google Calendar: Google is asked for one permission only, the sign-in can't be altered,
// reused late or finished in another workspace, the token is stored encrypted, and a replaced token is revoked.
public sealed class ToolSetupServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private const string Redirect = "https://api.example.test/api/tools/google-calendar/callback";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeToolCredentialProtector _protector = new();
    private readonly FakeGoogleOAuthClient _google = new();
    private readonly GoogleCalendarSettings _settings = new()
    {
        CallbackBaseUrl = "https://api.example.test",
        ClientId = "123-abc.apps.googleusercontent.com",
        ClientSecret = "controlled-secret",
    };

    [Fact]
    public async Task BeginAsync_WhenGoogleIsNotSetUp_ThrowsNotAvailableAndMakesNothing()
    {
        _settings.CallbackBaseUrl = null;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().BeginAsync(Mine, Begin(), default));

        Assert.Equal(ToolSetupService.NotAvailable, error.Message);
        Assert.Empty(_repository.Connections);
    }

    [Fact]
    public async Task BeginAsync_ForAToolNotBuiltYet_ThrowsNotAvailable()
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().BeginAsync(Mine, new BeginToolSetupRequest("calendly", null, false), default));

        Assert.Equal(ToolSetupService.NotAvailable, error.Message);
    }

    [Fact]
    public async Task BeginAsync_FirstTime_MakesAnUnfinishedConnectionAndAsksGoogleOnlyToAddEvents()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(), default);

        ToolConnection connection = Assert.Single(_repository.Connections);
        Assert.Equal((Mine, ToolConnectionStatus.SetupIncomplete), (connection.WorkspaceId, connection.Status));
        Assert.Equal((connection.Id, false), (setup.ConnectionId, setup.Authorized));
        Uri url = new(setup.AuthorizationUrl!);
        Dictionary<string, string> query = Query(url);
        Assert.Equal("accounts.google.com", url.Host);
        Assert.Equal($"openid email {ToolSetupService.EventsScope}", query["scope"]);
        Assert.Equal((Redirect, "code", "offline", "S256"), (query["redirect_uri"], query["response_type"], query["access_type"], query["code_challenge_method"]));
        Assert.Equal("123-abc.apps.googleusercontent.com", query["client_id"]);
        Assert.Equal(ToolSetupService.SignInLifetime, _protector.LastLifetime);
    }

    [Fact]
    public async Task BeginAsync_SealsTheConnectionWorkspaceAndAVerifierWhoseHashGoesToGoogle()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(), default);

        Dictionary<string, string> query = Query(new Uri(setup.AuthorizationUrl!));
        string[] sealedParts = _protector.UnprotectState(query["state"]).Split('|');
        Assert.Equal((setup.ConnectionId.ToString("N"), Mine), (sealedParts[0], sealedParts[1]));
        string expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(sealedParts[2]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, query["code_challenge"]);
    }

    [Fact]
    public async Task BeginAsync_WhenConnectedAndOnlyChanging_SkipsGoogle()
    {
        ToolConnection connection = Connected(Mine);

        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(connection.Id), default);

        Assert.Null(setup.AuthorizationUrl);
        Assert.True(setup.Authorized);
        Assert.Equal("primary", Assert.Single(setup.Resources).Id);
    }

    [Theory]
    [InlineData(ToolConnectionStatus.NeedsAttention, false)]
    [InlineData(ToolConnectionStatus.Connected, true)]
    public async Task BeginAsync_WhenItNeedsAttentionOrAnotherAccountIsWanted_SendsToGoogleAgain(ToolConnectionStatus status, bool signInAgain)
    {
        ToolConnection connection = Connected(Mine);
        connection.Status = status;

        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(connection.Id, signInAgain), default);

        Assert.NotNull(setup.AuthorizationUrl);
    }

    [Fact]
    public async Task BeginAsync_WithAnotherWorkspacesConnectionId_ThrowsTheSameNotFoundAsARandomId()
    {
        ToolConnection theirs = Connected(Theirs);

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Service().BeginAsync(Mine, Begin(theirs.Id), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() => Service().BeginAsync(Mine, Begin(Guid.NewGuid()), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal((3, "enc:refresh-old"), (theirs.Revision, theirs.RefreshTokenEncrypted));
    }

    [Fact]
    public async Task CompleteAsync_WhenAllowed_StoresTheTokenEncryptedWithTheAccountAndSaysAllowed()
    {
        (Guid connectionId, string state) = await StartAsync();

        string to = await Service().CompleteAsync(state, "code-1", null, default);

        Assert.Equal($"https://app.example.test/dashboard/tools?tool=google-calendar&setup={connectionId}&result=allowed", to);
        ToolConnection connection = Assert.Single(_repository.Connections);
        Assert.Equal(("enc:refresh-new", "owner@business.test"), (connection.RefreshTokenEncrypted, connection.AccountName));
        Assert.Equal(["create-events"], connection.GrantedActions);
        // Not connected until the person saves in the window.
        Assert.Equal(ToolConnectionStatus.SetupIncomplete, connection.Status);
    }

    [Fact]
    public async Task CompleteAsync_GivesGoogleTheSealedVerifierAndTheSameRedirect()
    {
        (_, string state) = await StartAsync();
        string verifier = _protector.UnprotectState(state).Split('|')[2];

        await Service().CompleteAsync(state, "code-1", null, default);

        Assert.Equal(("code-1", verifier, Redirect), Assert.Single(_google.Exchanges));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("altered")]
    public async Task CompleteAsync_WhenTheStateIsExpiredOrAltered_SaysExpiredAndAsksGoogleNothing(string which)
    {
        (_, string state) = await StartAsync();
        _protector.StatesExpired = which == "expired";

        string to = await Service().CompleteAsync(which == "altered" ? state.Replace("sealed:", "forged:") : state, "code-1", null, default);

        Assert.EndsWith($"setup={Guid.Empty}&result=expired", to);
        Assert.Empty(_google.Exchanges);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenThePersonDeclines_SaysRefusedAndStoresNothing()
    {
        (_, string state) = await StartAsync();

        string to = await Service().CompleteAsync(state, null, "access_denied", default);

        Assert.EndsWith("result=refused", to);
        Assert.Empty(_google.Exchanges);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenAddingEventsWasUnticked_GivesTheTokenBackAndSaysRefused()
    {
        (_, string state) = await StartAsync();
        _google.Grant = new GoogleGrant("refresh-new", ["openid", "email"], "owner@business.test");

        string to = await Service().CompleteAsync(state, "code-1", null, default);

        Assert.EndsWith("result=refused", to);
        Assert.Equal(["refresh-new"], _google.Revoked);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenGoogleRefusesTheCode_SaysRefused()
    {
        (_, string state) = await StartAsync();
        _google.Refuses = true;

        string to = await Service().CompleteAsync(state, "code-1", null, default);

        Assert.EndsWith("result=refused", to);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenReconnecting_RevokesTheReplacedToken()
    {
        ToolConnection connection = Connected(Mine);
        connection.Status = ToolConnectionStatus.NeedsAttention;
        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(connection.Id), default);

        await Service().CompleteAsync(Query(new Uri(setup.AuthorizationUrl!))["state"], "code-1", null, default);

        Assert.Equal(["refresh-old"], _google.Revoked);
        Assert.Equal("enc:refresh-new", _repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheReplacedTokenCantBeRevoked_StillKeepsTheNewOne()
    {
        ToolConnection connection = Connected(Mine);
        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(connection.Id, signInAgain: true), default);
        _google.RevokeFails = true;

        string to = await Service().CompleteAsync(Query(new Uri(setup.AuthorizationUrl!))["state"], "code-1", null, default);

        Assert.EndsWith("result=allowed", to);
        Assert.Equal("enc:refresh-new", _repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenDisconnectedMeanwhile_GivesTheNewTokenBackAndSaysExpired()
    {
        (_, string state) = await StartAsync();
        _repository.Connections.Clear();

        string to = await Service().CompleteAsync(state, "code-1", null, default);

        Assert.EndsWith("result=expired", to);
        Assert.Equal(["refresh-new"], _google.Revoked);
        Assert.Empty(_repository.Connections);
    }

    [Fact]
    public async Task GetAsync_ForAnotherWorkspacesSetup_ThrowsTheSameNotFoundAsARandomId()
    {
        ToolConnection theirs = Connected(Theirs);

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Service().GetAsync(Mine, theirs.Id, default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() => Service().GetAsync(Mine, Guid.NewGuid(), default));

        Assert.Equal(random.Message, foreign.Message);
    }

    [Fact]
    public async Task ConfigureAsync_AfterSigningIn_MarksItConnectedByThePerson()
    {
        (Guid connectionId, string state) = await StartAsync();
        await Service().CompleteAsync(state, "code-1", null, default);
        int revision = (await Service().GetAsync(Mine, connectionId, default)).ConnectionRevision;

        ToolConnectionResponse connected = await Service().ConfigureAsync(Mine, "owner", connectionId, new ConfigureToolRequest(revision), default);

        Assert.Equal((ToolConnectionStatus.Connected, revision + 1, "owner@business.test"), (connected.Status, connected.Revision, connected.AccountName));
        Assert.Equal("owner", _repository.Connections[0].ConnectedBy);
    }

    [Fact]
    public async Task ConfigureAsync_BeforeSigningIn_ThrowsValidation()
    {
        (Guid connectionId, _) = await StartAsync();

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().ConfigureAsync(Mine, "owner", connectionId, new ConfigureToolRequest(1), default));

        Assert.Equal(ToolSetupService.SignInFirst, error.Message);
    }

    [Fact]
    public async Task ConfigureAsync_WithAStaleRevision_ThrowsConflictAndLeavesItUnfinished()
    {
        (Guid connectionId, string state) = await StartAsync();
        await Service().CompleteAsync(state, "code-1", null, default);

        await Assert.ThrowsAsync<ConflictException>(() => Service().ConfigureAsync(Mine, "owner", connectionId, new ConfigureToolRequest(1), default));

        Assert.Equal(ToolConnectionStatus.SetupIncomplete, _repository.Connections[0].Status);
    }

    [Fact]
    public async Task ConfigureAsync_ForAnotherWorkspacesSetup_ThrowsTheSameNotFoundAsARandomIdAndChangesNothing()
    {
        ToolConnection theirs = Connected(Theirs);
        theirs.Status = ToolConnectionStatus.SetupIncomplete;

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().ConfigureAsync(Mine, "owner", theirs.Id, new ConfigureToolRequest(theirs.Revision), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().ConfigureAsync(Mine, "owner", Guid.NewGuid(), new ConfigureToolRequest(1), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(ToolConnectionStatus.SetupIncomplete, theirs.Status);
    }

    private static BeginToolSetupRequest Begin(Guid? connectionId = null, bool signInAgain = false) =>
        new(ToolCatalog.GoogleCalendar, connectionId, signInAgain);

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));

    private ToolSetupService Service() => new(_repository, _protector, _google, Options.Create(_settings),
        Options.Create(new FrontendSettings { BaseUrl = "https://app.example.test" }), TimeProvider.System, new NullAppLogger<ToolSetupService>());

    private async Task<(Guid ConnectionId, string State)> StartAsync()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, Begin(), default);
        return (setup.ConnectionId, Query(new Uri(setup.AuthorizationUrl!))["state"]);
    }

    private ToolConnection Connected(string workspace)
    {
        ToolConnection connection = new()
        {
            WorkspaceId = workspace,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "calendar@example.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-old",
            ConnectedAt = DateTime.UtcNow,
            Revision = 3,
        };
        _repository.Connections.Add(connection);
        return connection;
    }
}
