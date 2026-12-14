using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>Connecting Google Calendar: login's Google client, with PKCE, asking to add events. Nothing is revoked at
/// Google on disconnect: revoking ends the account's whole grant to the client (login's too).</summary>
public sealed class GoogleCalendarConnector(IGoogleOAuthClient google, IOptions<GoogleCalendarSettings> options, IAppLogger<GoogleCalendarConnector> logger)
    : IToolConnector
{
    public const string EventsScope = "https://www.googleapis.com/auth/calendar.events";
    public const string SignInFirst = "Sign in with Google first, then save.";

    private const string AuthorizeUrlBase = "https://accounts.google.com/o/oauth2/v2/auth";
    private static readonly ToolResourceResponse MainCalendar = new("primary", "Main calendar", true);

    public string ToolId => ToolCatalog.GoogleCalendar;

    public bool UsesPkce => true;

    public string? Missing() => options.Value.Missing();

    public string AuthorizeUrl(string state, string? codeChallenge) => ToolSetupService.Url(AuthorizeUrlBase,
    [
        ("client_id", options.Value.ClientId!),
        ("redirect_uri", options.Value.RedirectUri),
        ("response_type", "code"),
        ("scope", $"openid email {EventsScope}"),
        ("access_type", "offline"),
        ("prompt", "select_account consent"),
        ("state", state),
        ("code_challenge", codeChallenge!),
        ("code_challenge_method", "S256"),
    ]);

    public async Task<ToolGrant?> ExchangeAsync(string workspaceId, Guid connectionId, string code, string? verifier, CancellationToken ct)
    {
        GoogleGrant grant;
        try
        {
            grant = await google.ExchangeCodeAsync(code, verifier!, options.Value.RedirectUri, ct);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Google Calendar sign-in not completed: Google refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }

        if (grant.RefreshToken is null || !grant.Scopes.Contains(EventsScope))
        {
            logger.LogInformation("Google Calendar sign-in without permission to add events. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }

        logger.LogInformation("Google Calendar signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Scopes={Scopes} CanCheckAvailability={CanCheckAvailability}",
            workspaceId, connectionId, string.Join(' ', grant.Scopes), GoogleCalendarScopes.CanCheckAvailability(grant.Scopes));
        return new ToolGrant(grant.Email, ["create-events"], grant.RefreshToken, null);
    }

    // The main calendar is the only one used, so there's nothing to choose.
    public string? Confirm(ToolConnection connection, IReadOnlyList<string>? selected) =>
        connection.RefreshTokenEncrypted is null ? throw new ValidationException(SignInFirst) : null;

    public (IReadOnlyList<ToolResourceResponse> Resources, bool BooksInChat) Describe(ToolConnection connection) =>
        (connection.RefreshTokenEncrypted is not null ? [MainCalendar] : [], false);
}
