using System.Security.Cryptography;
using System.Text;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Connecting a workspace's tools. Each tool's own part (its sign-in page, reading its grant, the owner's choices) is
/// its IToolConnector; the rest is here, the same for every tool. Nothing is kept between starting and the provider's
/// answer: the sign-in's state is sealed (connection, workspace, the person who started it and a PKCE verifier when
/// the tool uses one) and travels through the provider, so any API instance can finish it. A sign-in finished by
/// anyone else, in any other workspace, is refused before the provider's code is used. Tokens are encrypted before
/// they're stored.
/// </summary>
public sealed class ToolSetupService(
    IToolConnectionRepository connections,
    IToolCredentialProtector protector,
    IEnumerable<IToolConnector> connectors,
    TimeProvider clock,
    IAppLogger<ToolSetupService> logger,
    Parrot.Application.Audit.IAuditTrail? audit = null)
{
    public const string NotAvailable = "Connecting this tool isn't available yet.";
    public const string ChooseService = "Choose at least one service your agent can book.";

    public const string Allowed = "allowed";
    public const string Refused = "refused";
    public const string Expired = "expired";

    public static readonly TimeSpan SignInLifetime = TimeSpan.FromMinutes(15);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<ToolSetupResponse> BeginAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        if (Find(request.ToolId) is not { } connector)
        {
            throw new ValidationException(NotAvailable);
        }

        if (connector.Missing() is { } missing)
        {
            logger.LogInformation("Tool sign-in not started: it can't be connected on this server. WorkspaceId={WorkspaceId} ToolId={ToolId} Reason={Reason}",
                workspaceId, request.ToolId, missing);
            throw new ValidationException(NotAvailable);
        }

        ToolConnection connection = await connections.GetOrAddAsync(workspaceId, connector.ToolId, Now, ct);
        if (request.ConnectionId is { } asked && asked != connection.Id)
        {
            throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);
        }

        if (!request.SignInAgain && connection.Status == ToolConnectionStatus.Connected && connection.RefreshTokenEncrypted is not null)
        {
            return ToSetup(connection, null);
        }

        string verifier = connector.UsesPkce ? Base64Url(RandomNumberGenerator.GetBytes(32)) : string.Empty;
        string state = protector.ProtectState(string.Join('|', connector.ToolId, connection.Id.ToString("N"), workspaceId, userId ?? string.Empty, verifier), SignInLifetime);
        string? challenge = connector.UsesPkce ? Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) : null;

        logger.LogInformation("Tool sign-in started. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId}", workspaceId, connection.Id, connector.ToolId);
        return ToSetup(connection, connector.AuthorizeUrl(state, challenge));
    }

    public async Task<ToolSignInResponse> CompleteAsync(string workspaceId, string? userId, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (!TryOpenState(request.State, out SignIn signIn))
        {
            return new ToolSignInResponse(Guid.Empty, Expired);
        }

        if (Find(signIn.ToolId) is not { } connector)
        {
            return new ToolSignInResponse(signIn.ConnectionId, Refused);
        }

        if (signIn.WorkspaceId != workspaceId || signIn.UserId != (userId ?? string.Empty))
        {
            logger.LogWarning("Tool sign-in finished by someone other than who started it; refused. WorkspaceId={WorkspaceId} StartedInWorkspaceId={StartedInWorkspaceId} ToolId={ToolId}",
                workspaceId, signIn.WorkspaceId, connector.ToolId);
            return new ToolSignInResponse(Guid.Empty, Refused);
        }

        Guid connectionId = signIn.ConnectionId;
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrEmpty(request.Code))
        {
            logger.LogInformation("Tool sign-in declined. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId} Error={Error}",
                workspaceId, connectionId, connector.ToolId, request.Error?.Length > 64 ? request.Error[..64] : request.Error);
            return new ToolSignInResponse(connectionId, Refused);
        }

        string? verifier = connector.UsesPkce ? signIn.Verifier : null;
        if (await connector.ExchangeAsync(workspaceId, connectionId, request.Code, verifier, ct) is not { } grant)
        {
            return new ToolSignInResponse(connectionId, Refused);
        }

        ToolConnection? connection = await connections.FindAsync(workspaceId, connectionId, ct);
        if (connection is null
            || !await connections.TrySaveGrantAsync(workspaceId, connectionId, grant.AccountName, grant.Actions, protector.Protect(grant.RefreshToken), grant.SettingsJson, Now, ct))
        {
            return new ToolSignInResponse(connectionId, Expired);
        }

        return new ToolSignInResponse(connectionId, Allowed);
    }

    public async Task<ToolSetupResponse> GetAsync(string workspaceId, Guid setupId, CancellationToken ct) =>
        ToSetup(await FindAsync(workspaceId, setupId, ct), null);

    public async Task<ToolConnectionResponse> ConfigureAsync(string workspaceId, string? userId, Guid setupId, ConfigureToolRequest request, CancellationToken ct)
    {
        ToolConnection connection = await FindAsync(workspaceId, setupId, ct);
        if (Find(connection.ToolId)?.Confirm(connection, request.SelectedServiceUris) is { } confirmed)
        {
            if (!await connections.TrySaveSettingsAsync(workspaceId, setupId, confirmed, request.ExpectedRevision, Now, ct))
            {
                throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
            }

            // Saving bumped the revision; connecting expects the new one.
            connection = await FindAsync(workspaceId, setupId, ct);
            request = request with { ExpectedRevision = connection.Revision };
        }

        if (!await connections.TryConnectAsync(workspaceId, setupId, request.ExpectedRevision, userId, Now, ct))
        {
            throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
        }

        logger.LogInformation("Tool connected. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId} UserId={UserId}",
            workspaceId, setupId, connection.ToolId, userId);
        ToolConnection connected = await FindAsync(workspaceId, setupId, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, Parrot.Application.Audit.AuditActions.ToolConnected,
                ToolCatalog.DisplayName(connected.ToolId, connected.AccountName), ct: ct);
        }

        return WorkspaceToolsService.ToResponse(connected);
    }

    /// <summary>A provider's page with its query: base?key=value&amp;… with each value escaped.</summary>
    internal static string Url(string baseUrl, IEnumerable<(string Key, string Value)> query) =>
        baseUrl + "?" + string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<ToolConnection> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct) =>
        await connections.FindAsync(workspaceId, connectionId, ct) ?? throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);

    private IToolConnector? Find(string? toolId) => connectors.FirstOrDefault(connector => connector.ToolId == toolId);

    private ToolSetupResponse ToSetup(ToolConnection connection, string? authorizationUrl)
    {
        (IReadOnlyList<ToolResourceResponse> resources, bool booksInChat) = Find(connection.ToolId)?.Describe(connection) ?? ([], false);
        return new ToolSetupResponse(connection.Id, connection.Id, connection.ToolId, authorizationUrl, connection.AccountName,
            connection.RefreshTokenEncrypted is not null, connection.GrantedActions, resources, Now.Add(SignInLifetime), connection.Revision, booksInChat);
    }

    private bool TryOpenState(string? state, out SignIn signIn)
    {
        signIn = new SignIn(string.Empty, Guid.Empty, string.Empty, string.Empty, string.Empty);
        if (string.IsNullOrEmpty(state)) return false;
        try
        {
            string[] parts = protector.UnprotectState(state).Split('|');
            // Format: toolId|connectionId|workspaceId|userId|verifier (verifier empty when the tool uses no PKCE)
            if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "N", out Guid connectionId)) return false;
            signIn = new SignIn(parts[0], connectionId, parts[2], parts[3], parts[4]);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private sealed record SignIn(string ToolId, Guid ConnectionId, string WorkspaceId, string UserId, string Verifier);
}
