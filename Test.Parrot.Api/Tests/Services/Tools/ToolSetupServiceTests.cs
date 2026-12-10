using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Connecting a workspace's Google Calendar: Google is asked for one permission only, the sign-in can't be altered,
// reused late or finished by anyone else, the token is stored encrypted, and nothing is revoked at Google (that would
// end the account's whole grant, including the token just saved).
public sealed class ToolSetupServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private const string Redirect = "https://app.example.test/dashboard/tools/google-calendar/callback";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeToolCredentialProtector _protector = new();
    private readonly FakeGoogleOAuthClient _google = new();
    private readonly GoogleCalendarSettings _settings = new()
    {
        Enabled = true,
        WebBaseUrl = "https://app.example.test",
        ClientId = "123-abc.apps.googleusercontent.com",
        ClientSecret = "controlled-secret",
    };

    [Fact]
    public async Task BeginAsync_WhenGoogleIsNotSetUp_ThrowsNotAvailableAndMakesNothing()
    {
        _settings.Enabled = false;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().BeginAsync(Mine, "owner", Begin(), default));

        Assert.Equal(ToolSetupService.NotAvailable, error.Message);
        Assert.Empty(_repository.Connections);
    }

    [Fact]
    public async Task BeginAsync_ForAnUnknownTool_ThrowsNotAvailable()
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().BeginAsync(Mine, "owner", new BeginToolSetupRequest("unknown-tool", null, false), default));

        Assert.Equal(ToolSetupService.NotAvailable, error.Message);
    }

    [Fact]
    public async Task BeginAsync_WhenCalendlyIsNotSetUp_ThrowsNotAvailable()
    {
        // CalendlySettings.Enabled is false in the default Service() factory.
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().BeginAsync(Mine, "owner", new BeginToolSetupRequest(ToolCatalog.Calendly, null, false), default));

        Assert.Equal(ToolSetupService.NotAvailable, error.Message);
    }

    [Fact]
    public async Task BeginAsync_FirstTime_MakesAnUnfinishedConnectionAndAsksGoogleOnlyToAddEvents()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(), default);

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
    public async Task BeginAsync_SealsTheToolConnectionWorkspaceAndAVerifierWhoseHashGoesToGoogle()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(), default);

        Dictionary<string, string> query = Query(new Uri(setup.AuthorizationUrl!));
        string[] sealedParts = _protector.UnprotectState(query["state"]).Split('|');
        // Format: toolId|connectionId|workspaceId|userId|verifier
        Assert.Equal((ToolCatalog.GoogleCalendar, setup.ConnectionId.ToString("N"), Mine, "owner"), (sealedParts[0], sealedParts[1], sealedParts[2], sealedParts[3]));
        string expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(sealedParts[4]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, query["code_challenge"]);
    }

    [Fact]
    public async Task BeginAsync_WhenConnectedAndOnlyChanging_SkipsGoogle()
    {
        ToolConnection connection = Connected(Mine);

        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(connection.Id), default);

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

        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(connection.Id, signInAgain), default);

        Assert.NotNull(setup.AuthorizationUrl);
    }

    [Fact]
    public async Task BeginAsync_WithAnotherWorkspacesConnectionId_ThrowsTheSameNotFoundAsARandomId()
    {
        ToolConnection theirs = Connected(Theirs);

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Service().BeginAsync(Mine, "owner", Begin(theirs.Id), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() => Service().BeginAsync(Mine, "owner", Begin(Guid.NewGuid()), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal((3, "enc:refresh-old"), (theirs.Revision, theirs.RefreshTokenEncrypted));
    }

    [Fact]
    public async Task CompleteAsync_WhenAllowed_StoresTheTokenEncryptedWithTheAccountAndSaysAllowed()
    {
        (Guid connectionId, string state) = await StartAsync();

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal((connectionId, "allowed"), (to.SetupId, to.Result));
        ToolConnection connection = Assert.Single(_repository.Connections);
        Assert.Equal(("enc:refresh-new", "owner@business.test"), (connection.RefreshTokenEncrypted, connection.AccountName));
        Assert.Equal(["create-events"], connection.GrantedActions);
        // Not connected until the person saves in the window.
        Assert.Equal(ToolConnectionStatus.SetupIncomplete, connection.Status);
    }

    [Theory]
    [InlineData(Mine, "someone-else")] // another person in the same workspace
    [InlineData(Theirs, "owner")] // the same user id, in another workspace
    public async Task CompleteAsync_FinishedByAnyoneButWhoStartedIt_IsRefusedWithoutUsingGooglesCode(string workspace, string user)
    {
        // Someone starts a sign-in and sends the Google link to another person, who allows it with their own account.
        (_, string state) = await StartAsync();

        ToolSignInResponse to = await Service().CompleteAsync(workspace, user, new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal((Guid.Empty, "refused"), (to.SetupId, to.Result));
        Assert.Empty(_google.Exchanges);
        Assert.All(_repository.Connections, connection => Assert.Null(connection.RefreshTokenEncrypted));
    }

    [Fact]
    public async Task CompleteAsync_GivesGoogleTheSealedVerifierAndTheSameRedirect()
    {
        (_, string state) = await StartAsync();
        string verifier = _protector.UnprotectState(state).Split('|')[4]; // format: toolId|connectionId|workspaceId|userId|verifier

        await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal(("code-1", verifier, Redirect), Assert.Single(_google.Exchanges));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("altered")]
    public async Task CompleteAsync_WhenTheStateIsExpiredOrAltered_SaysExpiredAndAsksGoogleNothing(string which)
    {
        (_, string state) = await StartAsync();
        _protector.StatesExpired = which == "expired";

        string sent = which == "altered" ? state.Replace("sealed:", "forged:") : state;

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", sent, null), default);

        Assert.Equal((Guid.Empty, "expired"), (to.SetupId, to.Result));
        Assert.Empty(_google.Exchanges);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenThePersonDeclines_SaysRefusedAndStoresNothing()
    {
        (_, string state) = await StartAsync();

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest(null, state, "access_denied"), default);

        Assert.Equal("refused", to.Result);
        Assert.Empty(_google.Exchanges);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenAddingEventsWasUnticked_KeepsNothingAndSaysRefused()
    {
        (_, string state) = await StartAsync();
        _google.Grant = new GoogleGrant("refresh-new", ["openid", "email"], "owner@business.test");

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal("refused", to.Result);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenGoogleRefusesTheCode_SaysRefused()
    {
        (_, string state) = await StartAsync();
        _google.Refuses = true;

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal("refused", to.Result);
        Assert.Null(_repository.Connections[0].RefreshTokenEncrypted);
    }

    [Fact]
    public async Task CompleteAsync_WhenReconnecting_KeepsTheNewTokenAndRevokesNothing()
    {
        ToolConnection connection = Connected(Mine);
        connection.Status = ToolConnectionStatus.NeedsAttention;
        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(connection.Id), default);

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", Query(new Uri(setup.AuthorizationUrl!))["state"], null), default);

        Assert.Equal("allowed", to.Result);
        Assert.Equal("enc:refresh-new", _repository.Connections[0].RefreshTokenEncrypted);
        Assert.DoesNotContain(typeof(IGoogleOAuthClient).GetMethods(), method => method.Name.Contains("Revoke", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompleteAsync_WhenDisconnectedMeanwhile_KeepsNothingAndSaysExpired()
    {
        (_, string state) = await StartAsync();
        _repository.Connections.Clear();

        ToolSignInResponse to = await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

        Assert.Equal("expired", to.Result);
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
        await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);
        int revision = (await Service().GetAsync(Mine, connectionId, default)).ConnectionRevision;

        ToolConnectionResponse connected = await Service().ConfigureAsync(Mine, "owner", connectionId, new ConfigureToolRequest(revision), default);

        Assert.Equal((ToolConnectionStatus.Connected, revision + 1, "owner@business.test"), (connected.Status, connected.Revision, connected.AccountName));
        Assert.Equal("owner", _repository.Connections[0].ConnectedBy);
        Test.Parrot.Api.Tests.Audit.RecordingAuditTrail.Entry logged = _audit.Single(global::Parrot.Application.Audit.AuditActions.ToolConnected);
        Assert.Equal((Mine, "owner", "Google Calendar (owner@business.test)"), (logged.WorkspaceId, logged.Actor, logged.Subject));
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
        await Service().CompleteAsync(Mine, "owner", new CompleteToolSignInRequest("code-1", state, null), default);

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

    private readonly FakeCalendlyOAuthClient _calendlyOAuth = new();
    private readonly FakeCalendlyClient _calendlyApi = new();
    private readonly CalendlySettings _calendlySettings = new(); // Enabled = false by default

    private readonly Test.Parrot.Api.Tests.Audit.RecordingAuditTrail _audit = new();

    private ToolSetupService Service() => new(_repository, _protector, _google, _calendlyOAuth, _calendlyApi,
        Options.Create(_settings), Options.Create(_calendlySettings), TimeProvider.System, new NullAppLogger<ToolSetupService>(), _audit);

    private async Task<(Guid ConnectionId, string State)> StartAsync()
    {
        ToolSetupResponse setup = await Service().BeginAsync(Mine, "owner", Begin(), default);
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
