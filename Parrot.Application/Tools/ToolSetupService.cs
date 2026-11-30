using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Connecting a workspace's Google Calendar. Nothing is kept between starting and Google's answer: the sign-in's
/// state is sealed (connection, workspace, the person who started it and a PKCE verifier) and travels through Google,
/// so any API instance can finish it. Google returns the person to the web app, which finishes it with their own
/// session: a sign-in finished by anyone else, in any other workspace, is refused before Google's code is used, so a
/// link can't be used to attach someone's calendar to another workspace. The token is encrypted before it's stored,
/// and the one it replaces is revoked.
/// </summary>
public sealed class ToolSetupService(
    IToolConnectionRepository connections,
    IToolCredentialProtector protector,
    IGoogleOAuthClient google,
    IOptions<GoogleCalendarSettings> settings,
    TimeProvider clock,
    IAppLogger<ToolSetupService> logger)
{
    public const string EventsScope = "https://www.googleapis.com/auth/calendar.events.owned";
    public const string NotAvailable = "Connecting this tool isn't available yet.";
    public const string SignInFirst = "Sign in with Google first, then save.";

    public const string Allowed = "allowed";
    public const string Refused = "refused";
    public const string Expired = "expired";

    // How long the person has on Google's screens.
    public static readonly TimeSpan SignInLifetime = TimeSpan.FromMinutes(15);

    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";

    // Events go to the account's main calendar, which Google calls "primary".
    private static readonly ToolResourceResponse MainCalendar = new("primary", "Main calendar", true);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<ToolSetupResponse> BeginAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        if (request.ToolId != ToolCatalog.GoogleCalendar || !settings.Value.IsConfigured)
        {
            throw new ValidationException(NotAvailable);
        }

        ToolConnection connection = await connections.GetOrAddAsync(workspaceId, ToolCatalog.GoogleCalendar, Now, ct);
        if (request.ConnectionId is { } asked && asked != connection.Id)
        {
            throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);
        }

        // Connected and only changing its settings: no need to sign in again.
        if (!request.SignInAgain && connection.Status == ToolConnectionStatus.Connected && connection.RefreshTokenEncrypted is not null)
        {
            return ToSetup(connection, null);
        }

        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string state = protector.ProtectState(string.Join('|', connection.Id.ToString("N"), workspaceId, userId ?? string.Empty, verifier), SignInLifetime);
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        GoogleCalendarSettings google = settings.Value;
        string url = AuthorizeUrl + "?" + string.Join('&', new (string Key, string Value)[]
        {
            ("client_id", google.ClientId!),
            ("redirect_uri", google.RedirectUri),
            ("response_type", "code"),
            ("scope", $"openid email {EventsScope}"),
            // A refresh token every time, and the person picks which Google account is the business's.
            ("access_type", "offline"),
            ("prompt", "select_account consent"),
            ("state", state),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
        }.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

        logger.LogInformation("Google Calendar sign-in started. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        return ToSetup(connection, url);
    }

    /// <summary>
    /// Google's answer, passed on by the web app from the person's own session. Says which setup it was and how it
    /// went: allowed, refused (declined, not allowed to add events, or finished by someone other than who started it)
    /// or expired (too slow, altered, or disconnected meanwhile).
    /// </summary>
    public async Task<ToolSignInResponse> CompleteAsync(string workspaceId, string? userId, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (!TryOpenState(request.State, out SignIn signIn))
        {
            return new ToolSignInResponse(Guid.Empty, Expired);
        }

        if (signIn.WorkspaceId != workspaceId || signIn.UserId != (userId ?? string.Empty))
        {
            // Someone else's sign-in link. Google's code is never used, so nothing of theirs is attached here or there.
            logger.LogWarning("Google Calendar sign-in finished by someone other than who started it; refused. WorkspaceId={WorkspaceId} StartedInWorkspaceId={StartedInWorkspaceId}",
                workspaceId, signIn.WorkspaceId);
            return new ToolSignInResponse(Guid.Empty, Refused);
        }

        Guid connectionId = signIn.ConnectionId;
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrEmpty(request.Code))
        {
            logger.LogInformation("Google Calendar sign-in declined. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Error={Error}", workspaceId, connectionId, request.Error);
            return new ToolSignInResponse(connectionId, Refused);
        }

        GoogleGrant grant;
        try
        {
            grant = await google.ExchangeCodeAsync(request.Code, signIn.Verifier, settings.Value.RedirectUri, ct);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Google Calendar sign-in not completed: Google refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        if (grant.RefreshToken is null || !grant.Scopes.Contains(EventsScope))
        {
            // Unticked on Google's screen: nothing Parrot can use, so give back what was given.
            logger.LogInformation("Google Calendar sign-in without permission to add events. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            await RevokeQuietlyAsync(grant.RefreshToken, workspaceId, connectionId, ct);
            return new ToolSignInResponse(connectionId, Refused);
        }

        ToolConnection? connection = await connections.FindAsync(workspaceId, connectionId, ct);
        if (connection is null
            || !await connections.TrySaveGrantAsync(workspaceId, connectionId, grant.Email, ["create-events"], protector.Protect(grant.RefreshToken), Now, ct))
        {
            // Disconnected while the person was on Google's screens.
            await RevokeQuietlyAsync(grant.RefreshToken, workspaceId, connectionId, ct);
            return new ToolSignInResponse(connectionId, Expired);
        }

        if (connection.RefreshTokenEncrypted is { } replaced)
        {
            await RevokeQuietlyAsync(Unprotect(replaced, workspaceId, connectionId), workspaceId, connectionId, ct);
        }

        logger.LogInformation("Google Calendar signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
        return new ToolSignInResponse(connectionId, Allowed);
    }

    public async Task<ToolSetupResponse> GetAsync(string workspaceId, Guid setupId, CancellationToken ct) =>
        ToSetup(await FindAsync(workspaceId, setupId, ct), null);

    public async Task<ToolConnectionResponse> ConfigureAsync(string workspaceId, string? userId, Guid setupId, ConfigureToolRequest request, CancellationToken ct)
    {
        ToolConnection connection = await FindAsync(workspaceId, setupId, ct);
        if (connection.RefreshTokenEncrypted is null)
        {
            throw new ValidationException(SignInFirst);
        }

        if (!await connections.TryConnectAsync(workspaceId, setupId, request.ExpectedRevision, userId, Now, ct))
        {
            throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
        }

        logger.LogInformation("Tool connected. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId} UserId={UserId}",
            workspaceId, setupId, connection.ToolId, userId);
        return WorkspaceToolsService.ToResponse(await FindAsync(workspaceId, setupId, ct));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<ToolConnection> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct) =>
        await connections.FindAsync(workspaceId, connectionId, ct) ?? throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);

    private ToolSetupResponse ToSetup(ToolConnection connection, string? authorizationUrl)
    {
        bool authorized = connection.RefreshTokenEncrypted is not null;
        return new ToolSetupResponse(connection.Id, connection.Id, connection.ToolId, authorizationUrl, connection.AccountName, authorized,
            connection.GrantedActions, authorized ? [MainCalendar] : [], Now.Add(SignInLifetime), connection.Revision);
    }

    private bool TryOpenState(string? state, out SignIn signIn)
    {
        signIn = new SignIn(Guid.Empty, string.Empty, string.Empty, string.Empty);
        if (string.IsNullOrEmpty(state))
        {
            return false;
        }

        try
        {
            string[] parts = protector.UnprotectState(state).Split('|');
            if (parts.Length != 4 || !Guid.TryParseExact(parts[0], "N", out Guid connectionId))
            {
                return false;
            }

            signIn = new SignIn(connectionId, parts[1], parts[2], parts[3]);
            return true;
        }
        catch (CryptographicException)
        {
            // Altered, or older than the sign-in lifetime.
            return false;
        }
    }

    private string? Unprotect(string encrypted, string workspaceId, Guid connectionId)
    {
        try
        {
            return protector.Unprotect(encrypted);
        }
        catch (CryptographicException ex)
        {
            logger.LogWarning(ex, "Replaced Google token couldn't be read to revoke it. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }
    }

    // Best effort: the connection is already right without it, and Google ends an unused token by itself in time.
    private async Task RevokeQuietlyAsync(string? token, string workspaceId, Guid connectionId, CancellationToken ct)
    {
        if (token is null)
        {
            return;
        }

        try
        {
            await google.RevokeAsync(token, ct);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Google token not revoked. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
        }
    }

    private sealed record SignIn(Guid ConnectionId, string WorkspaceId, string UserId, string Verifier);
}
